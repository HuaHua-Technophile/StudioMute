using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace StudioMute;

/// <summary>Single-threaded, dedicated immediate context. The caller owns the device, context and both frame textures.</summary>
internal sealed class FrostGpu : IDisposable
{
    // Each pair of adjacent weights is evaluated by a single bilinear fetch.
    // The horizontal and vertical passes both operate on this frame only.
    private const string Shader = """
        Texture2D<float4> image : register(t0);
        SamplerState linearClamp : register(s0);
        cbuffer BlurSettings : register(b0)
        {
            float4 mapping; // input origin xy, input pixel step, center weight
            float4 bounds;  // inverse backing texture dimensions, last active pixel center
            float4 kernel;  // unit direction xy, number of pairs
            float4 taps[27];
            float4 inputOrigin; // top-left of the active crop in the desktop cache
        };

        float4 Triangle(uint id : SV_VertexID) : SV_Position
        {
            float2 uv = float2((id << 1) & 2, id & 2);
            return float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
        }

        float3 Fetch(float2 pos)
        {
            float2 xy = clamp(pos, float2(0.5, 0.5), bounds.zw);
            return image.SampleLevel(linearClamp, (xy + inputOrigin.xy) * bounds.xy, 0).rgb;
        }

        float4 FilterPixel(float4 pixel : SV_Position) : SV_Target
        {
            float2 center = pixel.xy * mapping.z + mapping.xy;
            float3 sum = Fetch(center) * mapping.w;
            [loop] for (int i = 0; i < (int)kernel.z; ++i)
            {
                float2 delta = kernel.xy * taps[i].x;
                sum += (Fetch(center - delta) + Fetch(center + delta)) * taps[i].y;
            }
            return float4(sum, 1);
        }
        """;

    // Share immutable bytecode across monitor changes and window restores.
    private static readonly Lazy<byte[]> VertexCode = new(() => Compile("Triangle", "vs_4_0"));
    private static readonly Lazy<byte[]> PixelCode = new(() => Compile("FilterPixel", "ps_4_0"));
    private readonly ID3D11Device device;
    private readonly ID3D11DeviceContext context;
    private readonly Vector4[] parameters = new Vector4[31];
    private readonly Layer?[] pyramid = new Layer?[2];
    private float previousSigma = float.NaN;
    private (int pairs, float center) previousKernel;
    private Layer? scratch;
    private ID3D11VertexShader vertex = null!;
    private ID3D11PixelShader pixel = null!;
    private ID3D11Buffer constants = null!;
    private ID3D11SamplerState sampler = null!;
    private bool disposed;

    public FrostGpu(ID3D11Device device, ID3D11DeviceContext context)
    {
        this.device = device;
        this.context = context;
        try
        {
            vertex = device.CreateVertexShader(VertexCode.Value);
            pixel = device.CreatePixelShader(PixelCode.Value);
            constants = device.CreateBuffer(new BufferDescription((uint)parameters.Length * 16, BindFlags.ConstantBuffer));
            sampler = device.CreateSamplerState(SamplerDescription.LinearClamp);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private readonly record struct InputView(ID3D11ShaderResourceView Input, int Width, int Height,
        int Left = 0, int Top = 0);

    private sealed class Layer : IDisposable
    {
        public readonly ID3D11Texture2D Texture;
        public readonly ID3D11ShaderResourceView Input;
        public readonly ID3D11RenderTargetView Target;
        public readonly int Width;
        public readonly int Height;
        public InputView View => new(Input, Width, Height);

        public Layer(ID3D11Device device, int width, int height)
        {
            Width = width;
            Height = height;
            Texture = device.CreateTexture2D(new Texture2DDescription(
                Format.B8G8R8A8_UNorm, (uint)width, (uint)height, 1, 1,
                BindFlags.ShaderResource | BindFlags.RenderTarget));
            try
            {
                Input = device.CreateShaderResourceView(Texture);
                Target = device.CreateRenderTargetView(Texture);
            }
            catch
            {
                Input?.Dispose();
                Texture.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            Target.Dispose();
            Input.Dispose();
            Texture.Dispose();
        }
    }

    private Layer Reserve(ref Layer? layer, int width, int height)
    {
        if (layer != null && layer.Width >= width && layer.Height >= height)
            return layer;
        // Bucket dimensions to avoid creating textures on every resize tick.
        width = Math.Max(width, layer?.Width ?? 0);
        height = Math.Max(height, layer?.Height ?? 0);
        var next = new Layer(device, (width + 63) & ~63, (height + 63) & ~63);
        layer?.Dispose();
        return layer = next;
    }

    private (int pairs, float center) PrepareKernel(float sigma)
    {
        // Only the first three constants and the final origin are changed by
        // each pass; taps remain valid while dragging at the same setting.
        if (previousSigma == sigma) return previousKernel;
        int radius = (int)Math.Ceiling(3 * sigma);
        int count = (radius + 1) / 2;
        double factor = -0.5 / (sigma * (double)sigma);
        double total = 1;
        for (int i = 0; i < count; i++)
        {
            int a = 2 * i + 1;
            int b = a + 1;
            double left = Math.Exp(factor * a * a);
            double right = b <= radius ? Math.Exp(factor * b * b) : 0;
            double weight = left + right;
            if (weight == 0) { count = i; break; }
            parameters[i + 3] = new Vector4((float)(a + right / weight), (float)weight, 0, 0);
            total += 2 * weight;
        }
        for (int i = 0; i < count; i++)
            parameters[i + 3].Y /= (float)total;
        previousSigma = sigma;
        return previousKernel = (count, (float)(1 / total));
    }

    private void Pass(InputView source, int width, int height, ID3D11RenderTargetView target,
        int targetWidth, int targetHeight, float step, float x = 0, float y = 0,
        float dx = 0, float dy = 0, int count = 0, float center = 1, int vx = 0, int vy = 0)
    {
        // SV_Position includes the viewport offset. Only the final pass is offset.
        parameters[0] = new Vector4(x - vx * step, y - vy * step, step, center);
        parameters[1] = new Vector4(1f / source.Width, 1f / source.Height, width - .5f, height - .5f);
        parameters[2] = new Vector4(dx, dy, count, 0);
        parameters[30] = new Vector4(source.Left, source.Top, 0, 0);
        context.UpdateSubresource<Vector4>(parameters, constants);
        context.OMSetRenderTargets(target);
        context.RSSetViewport(vx, vy, targetWidth, targetHeight);
        context.PSSetShaderResource(0, source.Input);
        context.Draw(3, 0);
        context.PSUnsetShaderResource(0);
    }

    public void Render(ID3D11Texture2D source, ID3D11Texture2D output, int x, int y, float sigma,
        System.Drawing.Rectangle? region = null, ID3D11ShaderResourceView? cachedInput = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!float.IsFinite(sigma) || sigma < 0 || sigma > 60)
            throw new ArgumentOutOfRangeException(nameof(sigma));
        var src = source.Description;
        var dst = output.Description;
        int sw = (int)src.Width, sh = (int)src.Height;
        var area = region ?? new System.Drawing.Rectangle(0, 0, (int)dst.Width, (int)dst.Height);
        int ow = area.Width, oh = area.Height;
        if (area.X < 0 || area.Y < 0 || ow < 1 || oh < 1 ||
            area.X + (long)ow > dst.Width || area.Y + (long)oh > dst.Height)
            throw new ArgumentOutOfRangeException(nameof(region));
        if (src.Format != Format.B8G8R8A8_UNorm || dst.Format != Format.B8G8R8A8_UNorm ||
            src.SampleDescription.Count != 1 || dst.SampleDescription.Count != 1)
            throw new ArgumentException("Expected single-sample BGRA8 UNorm textures.");

        // The entire low range uses native pixels. For large radii, halve
        // successively with a box prefilter, anchoring the grid to the monitor.
        int scale = sigma <= 18 ? 1 : sigma <= 36 ? 2 : 4;
        int halo = sigma == 0 ? 0 : (int)Math.Ceiling(3 * sigma) + 2 * scale;
        int left = Math.Clamp(x - halo, 0, sw - 1) / scale * scale;
        int top = Math.Clamp(y - halo, 0, sh - 1) / scale * scale;
        int right = Math.Clamp(x + ow + halo, left + 1, sw);
        int bottom = Math.Clamp(y + oh + halo, top + 1, sh);
        var bounds = new Box(left, top, 0, right, bottom, 1);
        if (sigma == 0 && x == left && y == top && right - left == ow && bottom - top == oh)
        {
            context.CopySubresourceRegion(output, 0, (uint)area.X, (uint)area.Y, 0, source, 0, bounds);
            return;
        }
        int width = right - left, height = bottom - top;
        // Clamp in crop coordinates, then address the cached desktop directly.
        // The lab supplies only a texture; the production path reuses its SRV.
        using var temporary = cachedInput == null ? device.CreateShaderResourceView(source) : null;
        var current = new InputView(cachedInput ?? temporary!, sw, sh, left, top);
        Layer? reduced = null;
        using var target = device.CreateRenderTargetView(output);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.VSSetShader(vertex);
        context.PSSetShader(pixel);
        context.PSSetSampler(0, sampler);
        context.PSSetConstantBuffer(0, constants);
        try
        {
            if (sigma == 0)
            {
                Pass(current, width, height, target, ow, oh, 1, x - left, y - top, vx: area.X, vy: area.Y);
                return;
            }

            for (int level = 1; (1 << level) <= scale; level++)
            {
                int reducedWidth = (width + 1) / 2, reducedHeight = (height + 1) / 2;
                reduced = Reserve(ref pyramid[level - 1], reducedWidth, reducedHeight);
                Pass(current, width, height, reduced.Target, reducedWidth, reducedHeight, 2);
                current = reduced.View;
                width = reducedWidth;
                height = reducedHeight;
            }

            // Account for the variance of the box prefilter plus bilinear reconstruction.
            float workingSigma = MathF.Sqrt(sigma * sigma - (scale * scale - 1) / 4f) / scale;
            var (count, center) = PrepareKernel(workingSigma);
            var horizontal = Reserve(ref scratch, width, height);
            Pass(current, width, height, horizontal.Target, width, height, 1, 0, 0, 1, 0, count, center);
            if (scale == 1)
                Pass(horizontal.View, width, height, target, ow, oh, 1, x - left, y - top, 0, 1, count, center, area.X, area.Y);
            else
            {
                Pass(horizontal.View, width, height, reduced!.Target, width, height, 1, 0, 0, 0, 1, count, center);
                Pass(current, width, height, target, ow, oh, 1f / scale, (x - left) / (float)scale, (y - top) / (float)scale,
                    vx: area.X, vy: area.Y);
            }
        }
        finally
        {
            context.PSUnsetShaderResource(0);
            context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var layer in pyramid) layer?.Dispose();
        scratch?.Dispose();
        sampler?.Dispose();
        constants?.Dispose();
        pixel?.Dispose();
        vertex?.Dispose();
    }

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int D3DCompile(byte[] data, nuint length, string? fileName, IntPtr defines, IntPtr includes,
        string entry, string profile, uint flags, uint flags2, out IntPtr result, out IntPtr errors);

    private static unsafe byte[] Compile(string entry, string profile)
    {
        static byte[] ReadBlob(IntPtr ptr)
        {
            var table = *(IntPtr**)ptr;
            var buffer = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)table[3])(ptr);
            var length = ((delegate* unmanaged[Stdcall]<IntPtr, nuint>)table[4])(ptr);
            var data = new byte[checked((int)length)];
            Marshal.Copy(buffer, data, 0, data.Length);
            return data;
        }

        byte[] source = Encoding.UTF8.GetBytes(Shader);
        int hr = D3DCompile(source, (nuint)source.Length, null, IntPtr.Zero, IntPtr.Zero,
            entry, profile, 0, 0, out var result, out var errors);
        try
        {
            if (hr < 0)
                throw new InvalidOperationException(errors == IntPtr.Zero ? $"HLSL error 0x{hr:X8}" : Encoding.UTF8.GetString(ReadBlob(errors)));
            return ReadBlob(result);
        }
        finally
        {
            if (result != IntPtr.Zero) Marshal.Release(result);
            if (errors != IntPtr.Zero) Marshal.Release(errors);
        }
    }
}
