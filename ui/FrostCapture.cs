using System;
using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace StudioMute;

// Own all capture objects on the caller's thread. The free-threaded pool queues
// frames independently; only the caller ever touches its D3D immediate context.
internal sealed class FrostCapture : IDisposable
{
    private const int BufferCount = 3;
    private const DirectXPixelFormat PixelFormat = DirectXPixelFormat.B8G8R8A8UIntNormalized;
    private static readonly Guid ItemInteropId = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid ItemId = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid DxgiAccessId = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid TextureId = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    private readonly GraphicsCaptureItem item;
    private readonly IDirect3DDevice captureDevice;
    private readonly Direct3D11CaptureFramePool pool;
    private readonly GraphicsCaptureSession session;
    private SizeInt32 size;
    private Direct3D11CaptureFrame? latest;
    private volatile bool closed;
    private bool disposed;
    internal int Generation { get; private set; }

    internal FrostCapture(ID3D11Device device, nint monitor)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (monitor == 0) throw new ArgumentException("Missing display handle.", nameof(monitor));
        if (!GraphicsCaptureSession.IsSupported())
            throw new PlatformNotSupportedException("Windows Graphics Capture is unavailable.");

        item = CreateItem(monitor);
        size = item.Size;
        if (size.Width <= 0 || size.Height <= 0)
            throw new InvalidOperationException("The display has no active output.");

        captureDevice = WrapDevice(device);
        try
        {
            pool = Direct3D11CaptureFramePool.CreateFreeThreaded(captureDevice, PixelFormat, BufferCount, size);
            session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            item.Closed += OnClosed;
            session.StartCapture();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void OnClosed(GraphicsCaptureItem sender, object args) => closed = true;

    // Keep at most one frame checked out so a stationary desktop can be
    // redrawn after a slider or window move. The other two buffers stay free.
    // The native texture reference is borrowed only for the callback.
    internal bool TryFrame(Action<ID3D11Texture2D> consume, bool redraw = false)
    {
        ArgumentNullException.ThrowIfNull(consume);
        ObjectDisposedException.ThrowIf(disposed, this);
        if (closed) throw new InvalidOperationException("The display was disconnected.");

        // Bound the drain so an active monitor cannot starve the UI thread.
        bool updated = false;
        for (int i = 0; i < BufferCount; ++i)
        {
            var frame = pool.TryGetNextFrame();
            if (frame == null) break;
            var old = latest;
            latest = frame;
            old?.Dispose();
            updated = true;
        }
        if (latest == null || (!updated && !redraw)) return false;

        var content = latest.ContentSize;
        if (content.Width <= 0 || content.Height <= 0)
        {
            ReleaseFrame();
            return false;
        }
        if (content.Width != size.Width || content.Height != size.Height)
        {
            ReleaseFrame();
            pool.Recreate(captureDevice, PixelFormat, BufferCount, content);
            size = content;
            Generation++;
            return false;
        }

        using var texture = UnwrapTexture(latest.Surface);
        consume(texture);
        return true;
    }

    private void ReleaseFrame()
    {
        var frame = latest;
        latest = null;
        frame?.Dispose();
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { item.Closed -= OnClosed; }
        finally
        {
            try { session?.Dispose(); }
            finally
            {
                try { ReleaseFrame(); }
                finally
                {
                    try { pool?.Dispose(); }
                    finally { captureDevice.Dispose(); }
                }
            }
        }
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint device);

    private static IDirect3DDevice WrapDevice(ID3D11Device device)
    {
        using var dxgi = device.QueryInterface<IDXGIDevice>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var ptr));
        try { return MarshalInterface<IDirect3DDevice>.FromAbi(ptr); }
        finally { Marshal.Release(ptr); }
    }

    // Both interop interfaces inherit IUnknown directly. Their first methods
    // follow its three slots (see windows.graphics.capture.interop.h and
    // windows.graphics.directx.direct3d11.interop.h in the Windows SDK).
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateForMonitor(nint self, nint monitor, in Guid iid, out nint result);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetInterface(nint self, in Guid iid, out nint result);

    private static T Method<T>(nint self, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), slot * IntPtr.Size));

    private static GraphicsCaptureItem CreateItem(nint monitor)
    {
        using var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem", ItemInteropId);
        var create = Method<CreateForMonitor>(factory.ThisPtr, 4);
        Marshal.ThrowExceptionForHR(create(factory.ThisPtr, monitor, ItemId, out var ptr));
        try { return GraphicsCaptureItem.FromAbi(ptr); }
        finally { Marshal.Release(ptr); }
    }

    private static ID3D11Texture2D UnwrapTexture(IDirect3DSurface surface)
    {
        using var reference = MarshalInterface<IDirect3DSurface>.CreateMarshaler(surface);
        using var access = reference.As(DxgiAccessId);
        var getInterface = Method<GetInterface>(access.ThisPtr, 3);
        Marshal.ThrowExceptionForHR(getInterface(access.ThisPtr, TextureId, out var ptr));
        // Vortice assumes ownership of the reference returned by GetInterface.
        return new ID3D11Texture2D(ptr);
    }
}
