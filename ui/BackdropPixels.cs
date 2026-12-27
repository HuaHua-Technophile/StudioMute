using System.Runtime.InteropServices;
using Windows.Graphics.DirectX;
using Windows.Storage.Streams;
using Windows.UI.Composition;

namespace StudioMute;

// The desktop backdrop is Windows.UI.Composition. WinUI's own surfaces belong to
// Microsoft.UI.Composition, so transfer only the static artwork's BGRA pixels.
sealed unsafe class BackdropPixels : IDisposable
{
    [DllImport("d3d11.dll", ExactSpelling=true)]
    static extern int D3D11CreateDevice(nint adapter, uint driver, nint software, uint flags,
        nint featureLevels, uint count, uint sdk, out nint device, out uint level, out nint context);

    static nint Query(nint obj, Guid id)
    {
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(obj, in id, out var ptr));
        return ptr;
    }
    static nint Slot(nint obj, int index) => (*(nint**)obj)[index];

    sealed class NativeDevice : Microsoft.Win32.SafeHandles.SafeHandleZeroOrMinusOneIsInvalid
    {
        public NativeDevice(nint device):base(true) => SetHandle(device);
        protected override bool ReleaseHandle(){ Marshal.Release(handle); return true; }
    }

    readonly CompositionGraphicsDevice graphics;
    readonly NativeDevice native;
    bool closed;

    public BackdropPixels(Compositor compositor)
    {
        nint device=0, context=0, dxgi=0, interop=0, raw=0;
        try {
            // D3D11_CREATE_DEVICE_BGRA_SUPPORT, hardware with WARP fallback.
            if(D3D11CreateDevice(0,1,0,0x20,0,0,7,out device,out _,out context)<0)
                Marshal.ThrowExceptionForHR(D3D11CreateDevice(0,5,0,0x20,0,0,7,out device,out _,out context));
            dxgi=Query(device,new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C"));
            interop=Query(((WinRT.IWinRTObject)compositor).NativeObject.ThisPtr,
                new Guid("25297D5C-3AD4-4C9C-B5CF-E36A38512330"));
            // ICompositorInterop::CreateGraphicsDevice
            var create=(delegate* unmanaged[Stdcall]<nint,nint,nint*,int>)Slot(interop,5);
            Marshal.ThrowExceptionForHR(create(interop,dxgi,&raw));
            graphics=CompositionGraphicsDevice.FromAbi(raw);
            native=new NativeDevice(device);
            device=0;
        } finally {
            if(raw!=0)Marshal.Release(raw);
            if(interop!=0)Marshal.Release(interop);
            if(dxgi!=0)Marshal.Release(dxgi);
            if(context!=0)Marshal.Release(context);
            if(device!=0)Marshal.Release(device);
            GC.KeepAlive(compositor);
        }
    }

    public void Dispose()
    {
        if(closed)return;
        closed=true;
        try { graphics.Dispose(); }
        finally { native.Dispose(); }
    }

    public CompositionDrawingSurface Upload(int w,int h,IBuffer pixels)
    {
        ObjectDisposedException.ThrowIf(closed,this);
        if(w<=0 || h<=0 || w>16384 || h>16384 || pixels.Length<4L*w*h)
            throw new ArgumentException("Expected tightly packed BGRA8 artwork.");
        nint device=native.DangerousGetHandle(),context=0;
        // ID3D11Device::GetDeviceRemovedReason/GetImmediateContext.
        var status=(delegate* unmanaged[Stdcall]<nint,int>)Slot(device,39);
        var getContext=(delegate* unmanaged[Stdcall]<nint,nint*,void>)Slot(device,40);
        try {
            Marshal.ThrowExceptionForHR(status(device));
            getContext(device,&context);
            if(context==0)throw new InvalidOperationException("No D3D11 context.");
            var surface=graphics.CreateDrawingSurface(new Windows.Foundation.Size(w,h),
                DirectXPixelFormat.B8G8R8A8UIntNormalized,DirectXAlphaMode.Premultiplied);
            try {
                Fill(surface,context,w,h,pixels);
                return surface;
            } catch {
                surface.Dispose();
                throw;
            }
        }finally{
            if(context!=0)Marshal.Release(context);
            GC.KeepAlive(native);
        }
    }

    static void Fill(CompositionDrawingSurface surface,nint context,int w,int h,IBuffer pixels)
    {
        var draw=Query(((WinRT.IWinRTObject)surface).NativeObject.ThisPtr,
            new Guid("FD04E6E3-FE0C-4C3C-AB19-A07601A576EE"));
        nint access=0;
        try {
            // IBufferByteAccess::Buffer, valid while pixels remains alive.
            access=Query(((WinRT.IWinRTObject)pixels).NativeObject.ThisPtr,
                new Guid("905A0FEF-BC53-11DF-8C49-001E4FC686DA"));
            byte* bytes=null;
            var buffer=(delegate* unmanaged[Stdcall]<nint,byte**,int>)Slot(access,3);
            Marshal.ThrowExceptionForHR(buffer(access,&bytes));
            if(bytes==null)throw new InvalidOperationException("Empty artwork.");
            var textureId=new Guid("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
            nint texture=0;
            var offset=stackalloc int[2];
            // ICompositionDrawingSurfaceInterop::BeginDraw/EndDraw
            var begin=(delegate* unmanaged[Stdcall]<nint,nint,Guid*,nint*,int*,int>)Slot(draw,3);
            var end=(delegate* unmanaged[Stdcall]<nint,int>)Slot(draw,4);
            Marshal.ThrowExceptionForHR(begin(draw,0,&textureId,&texture,offset));
            try {
                // The surface may occupy only a subrectangle in a larger atlas.
                uint x=checked((uint)offset[0]), y=checked((uint)offset[1]);
                uint* box=stackalloc uint[6]{x,y,0,checked(x+(uint)w),checked(y+(uint)h),1};
                // ID3D11DeviceContext::UpdateSubresource
                var update=(delegate* unmanaged[Stdcall]<nint,nint,uint,uint*,byte*,uint,uint,void>)Slot(context,48);
                update(context,texture,0,box,bytes,(uint)w*4,0);
                // This device never presents a swap chain. Submit the one-off
                // upload so the driver can reclaim its staging copy immediately.
                var flush=(delegate* unmanaged[Stdcall]<nint,void>)Slot(context,111);
                flush(context);
            } finally {
                if(texture!=0)Marshal.Release(texture);
                Marshal.ThrowExceptionForHR(end(draw));
            }
        } finally {
            if(access!=0)Marshal.Release(access);
            Marshal.Release(draw);
            GC.KeepAlive(pixels);
            GC.KeepAlive(surface);
        }
    }
}
