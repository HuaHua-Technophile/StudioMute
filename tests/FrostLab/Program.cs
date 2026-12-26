using StudioMute;
using System.Runtime.InteropServices;
using System.Text.Json;
using Vortice.Direct3D11;
using Vortice.DXGI;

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
        using var capture=new FrostCapture(monitor);
        var device=capture.Device;
        var context=capture.Context;
        Console.Error.WriteLine($"DXGI output={capture.DisplayName} adapter={capture.AdapterName}");
        using var renderer=new FrostGpu(device,context);
        var desc=new Texture2DDescription(Format.B8G8R8A8_UNorm,(uint)w,(uint)h,1,1,BindFlags.RenderTarget);
        using var output=device.CreateTexture2D(desc);
        desc.Usage=ResourceUsage.Staging;
        desc.BindFlags=BindFlags.None;
        desc.CPUAccessFlags=CpuAccessFlags.Read;
        using var copy=device.CreateTexture2D(desc);
        int[] ReadRow()
        {
            context.CopyResource(copy,output);
            var mapping=context.Map(copy,0,MapMode.Read,Vortice.Direct3D11.MapFlags.None);
            var row=new int[w];
            try{
                var start=mapping.DataPointer+(int)mapping.RowPitch*(h/2);
                for(int i=0;i<w;i++)row[i]=Marshal.ReadByte(start,i*4+2);
            }finally{context.Unmap(copy,0);}
            return row;
        }
        for(int attempt=0;attempt<300;attempt++){
            if(capture.TryFrame(frame=>{
                bool verified=false;
                foreach(var s in args[4].Split(',')){
                    var sigma=float.Parse(s,System.Globalization.CultureInfo.InvariantCulture);
                    renderer.Render(frame,output,x-info.bounds.l,y-info.bounds.t,sigma);
                    var row=ReadRow();
                    // A monitor slice must sample the correct source and leave
                    // both neighboring regions untouched, even at odd offsets.
                    var tile=new System.Drawing.Rectangle(107,91,367,320);
                    renderer.Render(frame,output,x-info.bounds.l+323,y-info.bounds.t+tile.Y,sigma,tile);
                    var partial=ReadRow();
                    for(int i=0;i<w;i++){
                        int expected=row[i>=tile.Left && i<tile.Right ? i+216 : i];
                        if(Math.Abs(expected-partial[i])>1)
                            throw new InvalidOperationException($"Viewport mismatch at {i}, sigma={sigma}.");
                    }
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
        throw new TimeoutException("No DXGI frame");
    }
}
