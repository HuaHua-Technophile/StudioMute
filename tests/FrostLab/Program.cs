using StudioMute;
using System.Runtime.InteropServices;
using System.Text.Json;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using static Vortice.Direct3D11.D3D11;

internal static class Program
{
    [DllImport("user32")] static extern nint SetThreadDpiAwarenessContext(nint value);
    [DllImport("user32")] static extern nint MonitorFromRect(ref Rect rect,uint flags);
    [DllImport("user32")] static extern bool GetMonitorInfoW(nint handle,ref MonitorInfo info);
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int l,t,r,b; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int size; public Rect bounds,work; public uint flags; }

    [MTAThread]
    static void Main(string[] args)
    {
        SetThreadDpiAwarenessContext(-4);
        int x=int.Parse(args[0]), y=int.Parse(args[1]), w=int.Parse(args[2]), h=int.Parse(args[3]);
        if(w!=900||h!=600)throw new ArgumentException("Use the 900x600 calibration target.");
        var area=new Rect{l=x,t=y,r=x+w,b=y+h};
        var monitor=MonitorFromRect(ref area,0);
        var info=new MonitorInfo{size=Marshal.SizeOf<MonitorInfo>()};
        if(!GetMonitorInfoW(monitor,ref info))throw new Exception("monitor");
        D3D11CreateDevice(null,DriverType.Hardware,DeviceCreationFlags.BgraSupport,
            new[]{FeatureLevel.Level_11_0},out ID3D11Device device,out ID3D11DeviceContext context).CheckError();
        using var dev=device;
        using var ctx=context;
        using var renderer=new FrostGpu(device,context);
        using var capture=new FrostCapture(device,monitor);
        var desc=new Texture2DDescription(Format.B8G8R8A8_UNorm,(uint)w,(uint)h,1,1,BindFlags.RenderTarget);
        using var output=device.CreateTexture2D(desc);
        desc.Usage=ResourceUsage.Staging;
        desc.BindFlags=BindFlags.None;
        desc.CPUAccessFlags=CpuAccessFlags.Read;
        using var copy=device.CreateTexture2D(desc);
        for(int attempt=0;attempt<300;attempt++){
            if(capture.TryFrame(frame=>{
                bool verified=false;
                foreach(var s in args[4].Split(',')){
                    var sigma=float.Parse(s,System.Globalization.CultureInfo.InvariantCulture);
                    renderer.Render(frame,output,x-info.bounds.l,y-info.bounds.t,sigma);
                    context.CopyResource(copy,output);
                    var mapping=context.Map(copy,0,MapMode.Read,Vortice.Direct3D11.MapFlags.None);
                    var row=new int[w];
                    try{
                        var start=mapping.DataPointer+(int)mapping.RowPitch*(h/2);
                        for(int i=0;i<w;i++)row[i]=Marshal.ReadByte(start,i*4+2);
                    }finally{context.Unmap(copy,0);}
                    if(!verified){
                        bool high=args[4].StartsWith("0,10,",StringComparison.Ordinal);
                        for(int i=0;i<w;i++){
                            bool white=high ? i>=450 : (i>=150 && i<300) || i==450 || (i>=600 && i<792 && (i-600)%16<8);
                            if(sigma!=0 || row[i]!=(white?255:0))
                                throw new InvalidOperationException("Calibration target not visible.");
                        }
                        verified=true;
                    }
                    Console.WriteLine(JsonSerializer.Serialize(new{sigma,row}));
                }
            }))return;
            Thread.Sleep(15);
        }
        throw new TimeoutException("No WGC frame");
    }
}
