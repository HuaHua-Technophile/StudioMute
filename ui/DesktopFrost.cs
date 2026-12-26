using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using WinRT;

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

    readonly SwapChainPanel panel;
    readonly nint hwnd;
    readonly IPanelNative native;
    ID3D11Device? device;
    ID3D11DeviceContext? context;
    FrostGpu? renderer;
    FrostCapture? capture;
    IDXGISwapChain2? chain;
    nint display;
    bool excluded;
    (int width,int height,float scaleX,float scaleY) dimensions;
    (int x,int y,float sigma)? last;
    long firstFrameDeadline;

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
        if(device==null){
            D3D11.D3D11CreateDevice(null,DriverType.Hardware,DeviceCreationFlags.BgraSupport,
                new[]{FeatureLevel.Level_11_0},out device,out context).CheckError();
            renderer=new FrostGpu(device,context);
        }
        capture?.Dispose();
        capture=new FrostCapture(device,monitor);
        display=monitor;
        firstFrameDeadline=Environment.TickCount64+3000;
        last=null;
    }

    void Resize(int width,int height,float sx,float sy)
    {
        if(dimensions==(width,height,sx,sy))return;
        if(chain==null){
            using var dxgi=device!.QueryInterface<IDXGIDevice>();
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
        firstFrameDeadline=Environment.TickCount64+3000;
        last=null;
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
        int x=origin.X-info.Bounds.Left,y=origin.Y-info.Bounds.Top;
        if(x<0||y<0||width>info.Bounds.Right-origin.X||height>info.Bounds.Bottom-origin.Y)return false;
        Suspended=false;
        if(display!=monitor)Connect(monitor);
        Resize(width,height,sx,sy);
        float sigma=level;
        bool redraw=last!=(x,y,sigma);
        if(!GetWindowDisplayAffinity(hwnd,out var affinity)||affinity!=0x11)
            throw new InvalidOperationException("窗口捕获排除已失效。");
        var generation=capture!.Generation;
        bool rendered=capture.TryFrame(source=>{
            using var output=chain!.GetBuffer<ID3D11Texture2D>(0);
            renderer!.Render(source,output,x,y,sigma);
            chain.Present(1,PresentFlags.None).CheckError();
            last=(x,y,sigma);
        },redraw);
        if(generation!=capture.Generation){
            last=null;
            firstFrameDeadline=Environment.TickCount64+3000;
        }
        if(!rendered&&last==null&&Environment.TickCount64>firstFrameDeadline)
            throw new TimeoutException("桌面采样超时。");
        return last!=null;
    }

    public void Dispose()
    {
        try{
            try{capture?.Dispose();}
            finally{if(chain!=null)native.SetSwapChain(0);}
        }finally{
            if(excluded && GetWindowDisplayAffinity(hwnd,out var current) && current==0x11)
                SetWindowDisplayAffinity(hwnd,0);
            context?.ClearState();
            chain?.Dispose();
            renderer?.Dispose();
            context?.Dispose();
            device?.Dispose();
        }
    }
}
