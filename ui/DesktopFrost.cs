using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;
using Vortice.Direct3D11;
using Vortice.DXGI;
using WinRT;
using Rectangle = System.Drawing.Rectangle;

namespace StudioMute;

// All native resources belong to the Settings window's dispatcher thread.
internal sealed class DesktopFrost : IDisposable
{
    [ComImport, Guid("63aad0b8-7c24-40ff-85a8-640d944cc325"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPanelNative { void SetSwapChain(nint swapChain); }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Rect Bounds, Work; public uint Flags; }
    [DllImport("user32")] static extern bool ClientToScreen(nint hwnd, ref System.Drawing.Point point);
    [DllImport("user32")] static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32")] static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32")] static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
    [DllImport("user32")] static extern bool GetWindowDisplayAffinity(nint hwnd, out uint affinity);
    [DllImport("user32")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] static extern bool IsWindowVisible(nint hwnd);
    delegate bool EnumMonitor(nint monitor, nint dc, nint rect, nint data);
    [DllImport("user32")] static extern bool EnumDisplayMonitors(nint dc, ref Rect clip, EnumMonitor callback, nint data);

    sealed class Neighbor : IDisposable
    {
        public Rectangle Bounds;
        public FrostCapture? Capture;
        public long RetryAt;
        public void Dispose() => Capture?.Dispose();
    }
    readonly Dictionary<nint, Neighbor> neighbors = new();
    Rectangle desktop;

    readonly SwapChainPanel panel;
    readonly nint hwnd;
    readonly IPanelNative native;
    FrostGpu? renderer;
    FrostCapture? capture;
    IDXGISwapChain2? chain;
    nint display;
    bool excluded;
    (int width,int height,float scaleX,float scaleY) dimensions;
    (int x,int y,float sigma)? last;
    long frameDeadline;
    long lastDesktopPoll;
    bool retryPresent;

    public DesktopFrost(SwapChainPanel panel, nint hwnd)
    {
        this.panel=panel;
        this.hwnd=hwnd;
        native=panel.As<IPanelNative>();
    }

    void Connect(nint monitor)
    {
        if(!excluded){
            if(!GetWindowDisplayAffinity(hwnd,out var existing) || existing!=0 ||
                !SetWindowDisplayAffinity(hwnd,0x11))
                throw new InvalidOperationException("无法排除设置窗口。");
            excluded=true;
            if(!GetWindowDisplayAffinity(hwnd,out var check) || check!=0x11)
                throw new InvalidOperationException("窗口排除未生效。");
        }
        // Changing HMONITOR may imply a different GPU. Release the swap chain
        // and the shader's device-bound resources before opening a new output.
        ReleaseDisplay();
        capture = new FrostCapture(monitor);
        renderer = new FrostGpu(capture.Device, capture.Context);
        display = monitor;
    }

    void ReleaseDisplay()
    {
        try
        {
            if (chain != null) native.SetSwapChain(0);
        }
        finally
        {
            chain?.Dispose();
            chain = null;
            foreach (var n in neighbors.Values) n.Dispose();
            neighbors.Clear();
            renderer?.Dispose();
            renderer = null;
            capture?.Dispose();
            capture = null;
            display = 0;
            dimensions = default;
            last = null;
        }
    }

    void Resize(int width,int height,float sx,float sy)
    {
        if(dimensions==(width,height,sx,sy))return;
        if(chain==null){
            var device=capture!.Device;
            using var dxgi=device.QueryInterface<IDXGIDevice>();
            using var adapter=dxgi.GetAdapter();
            using var factory=adapter.GetParent<IDXGIFactory2>();
            var desc=new SwapChainDescription1 {
                Width=(uint)width, Height=(uint)height, Format=Format.B8G8R8A8_UNorm,
                SampleDescription=new SampleDescription(1,0), BufferUsage=Usage.RenderTargetOutput,
                BufferCount=2, Scaling=Scaling.Stretch, SwapEffect=SwapEffect.FlipSequential,
                AlphaMode=AlphaMode.Ignore
            };
            using var initial=factory.CreateSwapChainForComposition(device,desc);
            chain=initial.QueryInterface<IDXGISwapChain2>();
            native.SetSwapChain(chain.NativePointer);
        }else{
            chain.ResizeBuffers(2,(uint)width,(uint)height,Format.B8G8R8A8_UNorm,SwapChainFlags.None).CheckError();
        }
        chain.MatrixTransform=Matrix3x2.CreateScale(1f/sx,1f/sy);
        dimensions=(width,height,sx,sy);
        retryPresent = false;
        frameDeadline = Environment.TickCount64 + 3000;
        last=null;
    }

    internal bool Ready => last.HasValue && !Suspended;

    // Called inside the native sizing loop. Do not read XAML layout, resize
    // buffers or switch devices here. The normal draw path handles those cases.
    internal bool TryFollow(int level)
    {
        if (!Ready || capture?.CachedFrame is not { } frame || level <= 0 ||
            IsIconic(hwnd))
            return false;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var origin = new System.Drawing.Point();
        if (!ClientToScreen(hwnd, ref origin) || !GetMonitorInfoW(display, ref info))
            return false;
        int x = origin.X - info.Bounds.Left;
        int y = origin.Y - info.Bounds.Top;
        if (!desktop.IntersectsWith(new Rectangle(origin.X, origin.Y, dimensions.width, dimensions.height)))
            return false;
        if (!GetWindowDisplayAffinity(hwnd, out var affinity) || affinity != 0x11)
            return false;
        // Use the latest desktop texture for position-only updates. Also
        // sample live content while USER32 owns the modal move loop.
        bool moved = retryPresent || last != (x, y, (float)level);
        if (Environment.TickCount64 - lastDesktopPoll >= 33)
            RefreshFrame(x, y, level, moved);
        else if (moved)
            PresentFrame(frame, x, y, level);
        // Let the dispatcher open/close adjacent outputs outside the native hook.
        return !retryPresent && desktop.Contains(new Rectangle(origin.X, origin.Y, dimensions.width, dimensions.height))
            && neighbors.Count == 0;
    }

    internal bool Suspended { get; private set; }
    internal bool Draw(int level)
    {
        Suspended=true;
        if(IsIconic(hwnd)||!IsWindowVisible(hwnd)||panel.XamlRoot==null)return false;
        var origin=new System.Drawing.Point();
        if(!ClientToScreen(hwnd,ref origin))return false;
        float sx=panel.CompositionScaleX,sy=panel.CompositionScaleY;
        int width=(int)Math.Round(panel.ActualWidth*sx),height=(int)Math.Round(panel.ActualHeight*sy);
        if(width<1||height<1)return false;
        var monitor=MonitorFromWindow(hwnd,0);
        var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
        if(monitor==0||!GetMonitorInfoW(monitor,ref info))return false;
        var window = new Rectangle(origin.X, origin.Y, width, height);
        // Keep the existing swap chain when crossing the majority-area threshold.
        // Promote a warm adjacent output only once the old one is out of view.
        if (monitor != display && neighbors.TryGetValue(monitor, out var next) &&
            next.Capture?.CachedFrame != null)
        {
            var old = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfoW(display, ref old) && Rectangle.FromLTRB(old.Bounds.Left,
                old.Bounds.Top, old.Bounds.Right, old.Bounds.Bottom).IntersectsWith(window))
            {
                monitor = display;
                info = old;
            }
            else
            {
                neighbors.Remove(monitor);
                capture!.TransferOwnershipTo(next.Capture);
                capture.Dispose();
                capture = next.Capture;
                display = monitor;
                last = null;
                frameDeadline = Environment.TickCount64 + 3000;
            }
        }
        int x=origin.X-info.Bounds.Left,y=origin.Y-info.Bounds.Top;
        desktop = Rectangle.FromLTRB(info.Bounds.Left, info.Bounds.Top, info.Bounds.Right, info.Bounds.Bottom);
        if (!desktop.IntersectsWith(window)) return false;
        Suspended=false;
        if(display!=monitor)Connect(monitor);
        Resize(width,height,sx,sy);
        float sigma=level;
        bool redraw=retryPresent || last!=(x,y,sigma);
        if(!GetWindowDisplayAffinity(hwnd,out var affinity)||affinity!=0x11)
            throw new InvalidOperationException("窗口捕获排除已失效。");
        redraw |= UpdateNeighbors(window);
        RefreshFrame(x, y, sigma, redraw);
        return last != null;
    }

    bool UpdateNeighbors(Rectangle window)
    {
        if (desktop.Contains(window) && neighbors.Count == 0) return false;
        var visible = new List<nint>();
        if (!desktop.Contains(window))
        {
            var clip = new Rect { Left=window.Left, Top=window.Top, Right=window.Right, Bottom=window.Bottom };
            EnumDisplayMonitors(0, ref clip, (id, _, _, _) => {
                if (id != display) visible.Add(id);
                return true;
            }, 0);
        }
        bool changed = false;
        foreach (var id in neighbors.Keys.ToArray())
        {
            if (visible.Contains(id)) continue;
            neighbors[id].Dispose();
            neighbors.Remove(id);
            changed = true;
        }
        foreach (var id in visible)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(id, ref info)) continue;
            var b = info.Bounds;
            if (!neighbors.TryGetValue(id, out var n)) neighbors[id] = n = new Neighbor();
            var bounds = Rectangle.FromLTRB(b.Left, b.Top, b.Right, b.Bottom);
            changed |= n.Bounds != bounds;
            n.Bounds = bounds;
            if (n.Capture != null || Environment.TickCount64 < n.RetryAt) continue;
            try { n.Capture = new FrostCapture(id, capture!); }
            catch (Exception ex) { Defer(n, ex); }
        }
        return changed;
    }

    static void Defer(Neighbor n, Exception ex)
    {
        n.Dispose();
        n.Capture = null;
        n.RetryAt = Environment.TickCount64 + 30000;
        App.Log(ex, "adjacent display frost");
    }

    void RefreshFrame(int x, int y, float sigma, bool redraw)
    {
        lastDesktopPoll = Environment.TickCount64;
        // Include the blur kernel, prefilter and alignment of the sample grid.
        // Move and resize still force a render from the latest full-size cache.
        int halo = (int)Math.Ceiling(3 * sigma) + 12;
        var interest = new Rectangle(x, y, dimensions.width, dimensions.height);
        interest.Inflate(halo, halo);
        foreach (var n in neighbors.Values)
        {
            if (n.Capture == null) continue;
            var adjacent = interest;
            adjacent.Offset(desktop.Left - n.Bounds.Left, desktop.Top - n.Bounds.Top);
            try { redraw |= n.Capture.Poll(adjacent); }
            catch (Exception ex) { Defer(n, ex); redraw = true; }
        }
        redraw |= capture!.Poll(interest);
        if (redraw && capture.CachedFrame is { } source) PresentFrame(source, x, y, sigma);
        if ((last == null || retryPresent) && Environment.TickCount64 > frameDeadline)
            throw new TimeoutException("桌面采样超时。");
    }

    void PresentFrame(ID3D11Texture2D source, int x, int y, float sigma)
    {
        using var output = chain!.GetBuffer<ID3D11Texture2D>(0);
        renderer!.Render(source, output, x, y, sigma, cachedInput: capture!.CachedInput);
        // The base pass clamps off-screen pixels. Replace visible slices on
        // adjacent outputs without reading back desktop pixels to the CPU.
        var window = new Rectangle(desktop.Left + x, desktop.Top + y, dimensions.width, dimensions.height);
        foreach (var n in neighbors.Values)
        {
            if (n.Capture?.CachedFrame is not { } frame) continue;
            var area = Rectangle.Intersect(window, n.Bounds);
            if (area.Width <= 0 || area.Height <= 0) continue;
            int u = area.X - n.Bounds.X, v = area.Y - n.Bounds.Y;
            area.Offset(-window.X, -window.Y);
            renderer.Render(frame, output, u, v, sigma, area, n.Capture.CachedInput);
        }
        var result = chain.Present(0, PresentFlags.DoNotWait);
        if (result == Vortice.DXGI.ResultCode.WasStillDrawing)
        {
            // Keep the last visible buffer while the compositor is busy.
            // Retry from the cached frame even when the desktop is static.
            if (!retryPresent) frameDeadline = Environment.TickCount64 + 3000;
            retryPresent = true;
            return;
        }
        result.CheckError();
        last = (x, y, sigma);
        retryPresent = false;
    }

    public void Dispose()
    {
        try
        {
            ReleaseDisplay();
        }
        finally
        {
            if (excluded && GetWindowDisplayAffinity(hwnd, out var current) && current == 0x11)
                SetWindowDisplayAffinity(hwnd, 0);
            excluded = false;
        }
    }
}
