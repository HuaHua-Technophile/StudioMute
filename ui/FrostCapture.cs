using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using DxgiResult = Vortice.DXGI.ResultCode;
using Rectangle = System.Drawing.Rectangle;
using Vortice.Mathematics;
using Vortice;

namespace StudioMute;

/// <summary>
/// One monitor and its owning adapter. Use only on the rendering thread.
/// A private GPU texture retains the last desktop image for static-scene redraws.
/// </summary>
internal sealed class FrostCapture : IDisposable
{
    internal ID3D11Device Device { get; }
    internal ID3D11DeviceContext Context { get; }
    internal string AdapterName { get; }
    internal string DisplayName { get; }
    readonly IDXGIOutputDuplication duplication;
    ID3D11Texture2D? cached;
    uint cachedWidth, cachedHeight;
    // Bound metadata handling on the UI thread. Large or incomplete lists
    // revert to CopyResource, just like the first frame.
    const int MaxRegions = 64;
    readonly RawRect[] dirty = new RawRect[MaxRegions];
    readonly OutduplMoveRect[] moved = new OutduplMoveRect[MaxRegions];
    // Borrowed on the window thread only, valid until the next frame or disposal.
    internal ID3D11Texture2D? CachedFrame => cached;
    internal ID3D11ShaderResourceView? CachedInput { get; private set; }
    bool disposed;

    bool borrowedDevice;
    internal void TransferOwnershipTo(FrostCapture next)
    {
        if (disposed || borrowedDevice || next.disposed || !next.borrowedDevice || next.Device != Device)
            throw new InvalidOperationException("Invalid capture device handoff.");
        borrowedDevice = true;
        next.borrowedDevice = false;
    }
    internal FrostCapture(nint monitor, FrostCapture? owner = null)
    {
        if (monitor == 0) throw new ArgumentException("Missing monitor.", nameof(monitor));

        // HMONITOR values and the output topology can change after hot-plug.
        // A default D3D device may belong to a different GPU on hybrid systems.
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint i = 0; ; ++i)
        {
            var result = factory.EnumAdapters1(i, out var adapter);
            if (result == DxgiResult.NotFound) break;
            result.CheckError();
            using var ownedAdapter = adapter;
            for (uint j = 0; ; ++j)
            {
                result = adapter.EnumOutputs(j, out var output);
                if (result == DxgiResult.NotFound) break;
                result.CheckError();
                using var ownedOutput = output;
                var description = output.Description;
                if (!description.AttachedToDesktop || description.Monitor != monitor) continue;

                // Desktop Duplication supplies an unrotated surface. Never display
                // an incorrect region when the display is rotated.
                if (description.Rotation != ModeRotation.Identity)
                    throw new NotSupportedException("Rotated output requires coordinate conversion.");
                AdapterName = adapter.Description1.Description;
                DisplayName = description.DeviceName;
                using var output1 = output.QueryInterface<IDXGIOutput1>();
                if (owner != null)
                {
                    // DuplicateOutput verifies the device belongs to this adapter.
                    borrowedDevice = true;
                    Device = owner.Device;
                    Context = owner.Context;
                    duplication = output1.DuplicateOutput(Device);
                    return;
                }
                D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport,
                    new[] { FeatureLevel.Level_11_0 }, out ID3D11Device device, out ID3D11DeviceContext context).CheckError();
                Device = device;
                Context = context;
                try
                {
                    using var dxgi = device.QueryInterface<IDXGIDevice1>();
                    dxgi.SetMaximumFrameLatency(1);
                    duplication = output1.DuplicateOutput(device);
                }
                catch
                {
                    Context.Dispose();
                    Device.Dispose();
                    throw;
                }
                return;
            }
        }
        throw new InvalidOperationException("Monitor is no longer attached.");
    }

    // Never wait for a desktop update in the UI thread. Errors such as access
    // lost must propagate so the caller can dispose the entire session and retry.
    internal bool TryFrame(Action<ID3D11Texture2D> consume, bool redraw = false)
    {
        redraw |= Poll(null);
        if (!redraw || cached == null) return false;
        consume(cached);
        return true;
    }

    // Always update the entire cache, even outside this window: the next
    // WM_MOVE may sample different pixels without another desktop present.
    internal bool Poll(Rectangle? interest)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var result = duplication.AcquireNextFrame(0, out var info, out var resource);
        if (result != DxgiResult.WaitTimeout)
        {
            result.CheckError();
            try
            {
                using var ownedResource = resource;
                if (cached == null || info.LastPresentTime != 0)
                {
                    using var frame = resource.QueryInterface<ID3D11Texture2D>();
                    var source = frame.Description;
                    if (cached == null)
                    {
                        cachedWidth = source.Width;
                        cachedHeight = source.Height;
                        cached = Device.CreateTexture2D(new Texture2DDescription(
                            Format.B8G8R8A8_UNorm, source.Width, source.Height, 1, 1, BindFlags.ShaderResource));
                        CachedInput = Device.CreateShaderResourceView(cached);
                    }
                    else if (cachedWidth != source.Width || cachedHeight != source.Height)
                    {
                        throw new InvalidOperationException("Desktop dimensions changed.");
                    }
                    else if (info.TotalMetadataBufferSize != 0 &&
                             UpdateRegions(frame, info.TotalMetadataBufferSize, interest, out bool changed))
                        return changed;
                    Context.CopyResource(cached, frame);
                    return true;
                }
            }
            finally
            {
                duplication.ReleaseFrame().CheckError();
            }
        }
        return false;
    }

    unsafe bool UpdateRegions(ID3D11Texture2D frame, uint bytes, Rectangle? interest, out bool changed)
    {
        changed = false;
        uint rectBytes = (uint)sizeof(RawRect), moveBytes = (uint)sizeof(OutduplMoveRect);
        if (bytes > MaxRegions * moveBytes ||
            duplication.GetFrameMoveRects(MaxRegions * moveBytes, moved, out uint m).Failure ||
            duplication.GetFrameDirtyRects(MaxRegions * rectBytes, dirty, out uint d).Failure ||
            m > MaxRegions * moveBytes || d > MaxRegions * rectBytes ||
            m + d != bytes || m % moveBytes != 0 || d % rectBytes != 0)
            return false;
        int moveCount = (int)(m / moveBytes), count = moveCount + (int)(d / rectBytes);
        if (count == 0 || count > MaxRegions) return false;
        long pixels = 0;
        for (int i = 0; i < count; i++)
        {
            var r = i < moveCount ? moved[i].DestinationRect : dirty[i - moveCount];
            if (r.Left < 0 || r.Top < 0 || r.Right > cachedWidth || r.Bottom > cachedHeight ||
                r.Right <= r.Left || r.Bottom <= r.Top) return false;
            pixels += (long)(r.Right - r.Left) * (r.Bottom - r.Top);
            changed |= interest == null || interest.Value.IntersectsWith(
                Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
        }
        if (pixels * 2 >= (long)cachedWidth * cachedHeight)
        {
            Context.CopyResource(cached!, frame);
            return true;
        }
        // The acquired texture is already the final desktop image, so a
        // moved destination can be copied directly, without an overlap hazard.
        for (int i = 0; i < count; i++)
        {
            var r = i < moveCount ? moved[i].DestinationRect : dirty[i - moveCount];
            Context.CopySubresourceRegion(cached!, 0, (uint)r.Left, (uint)r.Top, 0,
                frame, 0, new Box(r.Left, r.Top, 0, r.Right, r.Bottom, 1));
        }
        return true;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        duplication.Dispose();
        CachedInput?.Dispose();
        cached?.Dispose();
        if (borrowedDevice) return;
        Context.ClearState();
        Context.Dispose();
        Device.Dispose();
    }
}
