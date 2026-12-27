using Wuc=Windows.UI.Composition;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices;
using System.Globalization;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace StudioMute;

sealed partial class SettingsWindow
{
    // Desktop blur levels, independent of the XAML tint.
    static float PresetSigma(int level)=>level switch { 1=>1f,2=>32f,3=>64f,_=>0f };
    ClearMaterial? clearMaterial;
    bool glassClosed,queued,themeDirty;
    bool transparentAvailable,transparentFailed,clearFrame,refreshFrame;
    readonly SolidColorBrush backing=new();
    partial void OnBackgroundAvailabilityChanged(bool highContrast,bool available);
    readonly AccessibilitySettings contrast = new();
    readonly UISettings windowsUi = new();
    readonly Grid surface = new() { IsHitTestVisible=false };
    readonly SolidColorBrush paneTint = new();
    readonly SolidColorBrush paneShade = new();
    readonly SolidColorBrush navLine = new();
    readonly LinearGradientBrush cardFace = Ramp(Colors.Transparent, Colors.Transparent, Colors.Transparent);
    readonly LinearGradientBrush cardEdge = Ramp(Colors.Transparent, Colors.Transparent, Colors.Transparent);
    Grid? glassRoot;
    (string background,string file,bool dark)? current;
    readonly Border GlassStatus=GlassCard(Note(""));
    string glassMessage {
        set {((TextBlock)GlassStatus.Child).Text=value;GlassStatus.Visibility=value.Length==0?Visibility.Collapsed:Visibility.Visible;}
    }
    bool attached;

    void ScheduleGlass(bool theme=false){
        themeDirty|=theme;
        if(queued||closing||glassClosed)return;
        queued=DispatcherQueue.TryEnqueue(()=>{
            queued=false;
            if(closing||glassClosed||glassRoot==null)return;
            bool refresh=themeDirty;themeDirty=false;
            try{
                if(refresh)ApplyGlass();else ApplyBackground();
            }catch(Exception e){App.Log(e,"glass update");glassMessage="当前图形效果不可用，请降低背景透明度。";}
        });
    }
    bool wasHigh,wasEffects;
    string imageError="";

    static LinearGradientBrush Ramp(params Color[] colors) {
        var brush=new LinearGradientBrush {StartPoint=new Point(0,0),EndPoint=new Point(1,1)};
        for(int i=0;i<colors.Length;i++)brush.GradientStops.Add(new GradientStop {Offset=(double)i/(colors.Length-1),Color=colors[i]});
        return brush;
    }
    static void Update(LinearGradientBrush brush,Color first,Color middle,Color last) {
        brush.GradientStops[0].Color=first;
        brush.GradientStops[1].Color=middle;
        brush.GradientStops[2].Color=last;
    }
    static Color Ink(uint rgb, int alpha=255) => Color.FromArgb((byte)alpha,(byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb);

    static Border GlassCard(UIElement box) {
        var card=new Border {CornerRadius=new CornerRadius(14),Padding=new Thickness(PageInset,12,PageInset,12),
            BorderThickness=new Thickness(1), Child=box};
        card.Loaded+=(_,_)=>{
            if(card.XamlRoot?.Content is Grid root && root.Resources.ContainsKey("GlassFace")){
                card.Background=(Brush)root.Resources["GlassFace"];
                card.BorderBrush=(Brush)root.Resources["GlassEdge"];
            }
        };
        return card;
    }

    Grid? caption;
    void ConfigureCaption(){
        if(glassRoot==null||!Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported())return;
        try{
            var bar=new Grid{Height=32,VerticalAlignment=VerticalAlignment.Top,
                Background=new SolidColorBrush(Colors.Transparent)};
            var brand=Row(new Image{Width=18,Height=18,Source=new BitmapImage(
                new Uri(System.IO.Path.Combine(AppContext.BaseDirectory,"StudioMute.png")))},Text("StudioMute",14,true));
            brand.Margin=new Thickness(12,0,160,0);
            brand.VerticalAlignment=VerticalAlignment.Center;
            brand.IsHitTestVisible=false;
            bar.Children.Add(brand);
            caption=bar;
            glassRoot.Children.Add(bar);
            nav.IsTitleBarAutoPaddingEnabled=false;
            nav.Margin=new Thickness(0,32,0,0);
            ExtendsContentIntoTitleBar=true;
            SetTitleBar(bar);
        }catch(Exception ex){
            App.Log(ex,"extend caption");
            if(caption!=null)glassRoot.Children.Remove(caption);
            caption=null;
            nav.Margin=new Thickness(0);
            nav.IsTitleBarAutoPaddingEnabled=true;
            ExtendsContentIntoTitleBar=false;
        }
    }
    Grid BuildGlass(NavigationView menu) {
        var root=glassRoot=new Grid();
        // A narrow highlight above the neutral rim keeps cards distinct on busy desktops.
        cardEdge.GradientStops[1].Offset=.23;
        cardEdge.EndPoint=new Point(.25,1);
        root.Resources["GlassFace"]=cardFace;
        root.Resources["GlassEdge"]=cardEdge;
        menu.Resources["NavigationViewContentBackground"]=new SolidColorBrush(Colors.Transparent);
        menu.Resources["NavigationViewContentGridBorderBrush"]=navLine;
        menu.Resources["NavigationViewExpandedPaneBackground"]=paneTint;
        menu.Resources["NavigationViewDefaultPaneBackground"]=paneShade;

        root.Background=backing;
        root.Children.Add(surface);
        root.Children.Add(menu);
        nint hwnd=WinRT.Interop.WindowNative.GetWindowHandle(this);
        backgroundProc=HandleBackground;
        root.Loaded+=(_,_)=>{
            if(!attached)attached=SetWindowSubclass(hwnd,backgroundProc,1,0);
            ScheduleGlass(true);
        };
        Activated+=(_,args)=>{
            if(args.WindowActivationState!=WindowActivationState.Deactivated && !glassClosed && !closing &&
               (wasHigh!=contrast.HighContrast || wasEffects!=windowsUi.AdvancedEffectsEnabled))
                ScheduleGlass(true);
        };
        root.ActualThemeChanged+=(_,_)=>ScheduleGlass(true);
        Closed+=(_,_)=>{
            glassClosed=true;

            if(attached)RemoveWindowSubclass(hwnd,backgroundProc,1);
            surface.Children.Clear();
        };
        return root;
    }
    void ApplyGlass() {
        var theme=personal.theme switch {"dark"=>ElementTheme.Dark,"light"=>ElementTheme.Light,_=>ElementTheme.Default};

        if(glassRoot is not Grid root || closing)return;
        if(root.RequestedTheme!=theme){
            root.RequestedTheme=theme;
            ScheduleGlass(true);
            return;
        }
        bool dark=root.ActualTheme==ElementTheme.Dark;
        bool high=wasHigh=contrast.HighContrast;
        wasEffects=windowsUi.AdvancedEffectsEnabled;
        Color paper=high?windowsUi.GetColorValue(UIColorType.Background):Ink(dark?0x101621u:0xF5F8FFu);
        Color text=high?windowsUi.GetColorValue(UIColorType.Foreground):dark?Colors.White:Ink(0x111827);
        if(high){
            Update(cardFace,paper,paper,paper);
            Update(cardEdge,text,text,text);
        }else if(dark){
            Update(cardFace,Ink(0x344964,197),Ink(0x131D32,197),Ink(0x192D42,186));
            Update(cardEdge,Ink(0xDCF3FF,185),Ink(0xB0CDFF,37),Ink(0x8FD4F3,96));
        }else{
            Update(cardFace,Ink(0xFFFFFF,218),Ink(0xFAFCFF,177),Ink(0xFFFFFF,204));
            Update(cardEdge,Colors.White,Ink(0xA5BCD2,103),Ink(0xFFFFFF,236));
        }
        navLine.Color=high?text:Ink(dark?0xFFFFFFu:0x556683u,39);
        paneShade.Color=paper;
        paneTint.Color=high?paper:paper with {A=188};
        footer.Background=new SolidColorBrush(high?paper:paper with {A=207});
        var title=AppWindow.TitleBar;
        var face=caption!=null&&!high?Colors.Transparent:paper;
        title.BackgroundColor=title.ButtonBackgroundColor=face;
        title.ForegroundColor=title.ButtonForegroundColor=text;
        title.InactiveBackgroundColor=title.ButtonInactiveBackgroundColor=face;
        title.InactiveForegroundColor=title.ButtonInactiveForegroundColor=text;
        ApplyBackground();
    }
    static Color TintColor(string? value,Color fallback) =>
        value is {Length:7} && value[0]=='#' &&
        uint.TryParse(value.AsSpan(1),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out var rgb)
            ? Ink(rgb) : fallback;

    // Desktop-only material for transparent mode.
    sealed class ClearMaterial(nint hwnd,Action failed,Action refresh) : SystemBackdrop {
        [StructLayout(LayoutKind.Sequential)]
        struct Options { public int size,type,apartment; }
        [DllImport("CoreMessaging.dll")]
        static extern int CreateDispatcherQueueController(Options options,out nint controller);
        // One Windows.System queue for the lifetime of the single UI thread.
        static Windows.System.DispatcherQueueController? queue;
        Windows.UI.Composition.Compositor? compositor;
        ICompositionSupportsSystemBackdrop? active;
        Windows.UI.Composition.CompositionColorBrush? clear;
        Wuc.CompositionEffectBrush? blur;
        Wuc.CompositionBackdropBrush? host;
        bool enabled,unavailable;
        const int UseHostBackdropBrush=17;
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(nint window,int attribute,ref int value,int size);

        void ReleaseBlur(){
            blur?.Dispose();
            blur=null;
            ReleaseHost();
        }

        void ReleaseHost(){
            host?.Dispose();
            host=null;
            if(enabled){
                int off=0;
                DwmSetWindowAttribute(hwnd,UseHostBackdropBrush,ref off,sizeof(int));
                enabled=false;
            }
        }

        public void Reset(){
            try{if(active!=null)active.SystemBackdrop=clear;}
            catch(Exception){failed();}
            ReleaseBlur();
        }
        // Only the live desktop goes through the blur brush. The XAML root
        // paints its tint or opaque picture separately, above the backdrop.
        public bool SetBlur(float amount){
            if(active==null||compositor==null)return true;
            if(amount<=0){
                Reset();
                unavailable=false;
                return true;
            }
            if(unavailable)return false;
            try{
                if(blur==null){
                    int on=1;
                    Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(hwnd,UseHostBackdropBrush,ref on,sizeof(int)));
                    enabled=true;
                    host=compositor.CreateHostBackdropBrush();
                    using var effect=new GaussianBlurEffect{
                        Name="Frost",BlurAmount=amount,BorderMode=EffectBorderMode.Hard,
                        Source=new Wuc.CompositionEffectSourceParameter("desktop")
                    };
                    using var factory=compositor.CreateEffectFactory(effect,new[]{"Frost.BlurAmount"});
                    blur=factory.CreateBrush();
                    blur.SetSourceParameter("desktop",host);
                }
                blur.Properties.InsertScalar("Frost.BlurAmount",amount);
                active.SystemBackdrop=blur;
                return true;
            }catch(Exception ex){
                App.Log(ex,"desktop blur");
                unavailable=true;
                Reset();
                return false;
            }
        }
        protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target,XamlRoot root) {
            base.OnTargetConnected(target,root);
            try {
                if(Windows.System.DispatcherQueue.GetForCurrentThread()==null && queue==null){
                    Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(
                        new Options{size=Marshal.SizeOf<Options>(),type=2,apartment=2},out var raw));
                    try{queue=Windows.System.DispatcherQueueController.FromAbi(raw);}
                    finally{Marshal.Release(raw);}
                }
                compositor=new Windows.UI.Composition.Compositor();
                clear=compositor.CreateColorBrush(Colors.Transparent);
                target.SystemBackdrop=clear;
                active=target;
                unavailable=false;
                refresh();
            }catch(Exception ex){
                App.TraceEvent("transparent setup",ex.GetType().Name);
                failed();
            }
        }
        // The brush is theme independent. Calling the default implementation
        // through the managed overrides can throw E_INVALIDARG on theme change.
        protected override void OnDefaultSystemBackdropConfigurationChanged(
            ICompositionSupportsSystemBackdrop target,XamlRoot root) { }
        protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target) {
            active=null;
            try{target.SystemBackdrop=null;}
            catch(Exception ex){App.TraceEvent("transparent detach",ex.GetType().Name);}
            finally{
                ReleaseBlur();
                clear?.Dispose();
                clear=null;
                compositor?.Dispose();
                compositor=null;
                base.OnTargetDisconnected(target);
            }
        }
    }

    void DetachBackground(){
        clearMaterial=null;
        if(SystemBackdrop!=null)SystemBackdrop=null;
        if(clearFrame)SetClearFrame(false);
    }

    void PrepareBackground(Color paper){
        // Keep the same compositor through theme, opacity and blur changes.
        transparentAvailable=!wasHigh&&attached&&!transparentFailed;
        try{
            if(refreshFrame||!transparentAvailable){
                refreshFrame=false;
                DetachBackground();
            }
            if(transparentAvailable&&clearMaterial==null){
                backing.Color=paper;
                clearMaterial=new ClearMaterial(WinRT.Interop.WindowNative.GetWindowHandle(this),()=>{
                    transparentFailed=true;
                    ScheduleGlass();
                },()=>ScheduleGlass());
                SystemBackdrop=clearMaterial;
                SetClearFrame(true);
            }
        }catch(Exception ex){
            App.TraceEvent("background setup",ex.GetType().Name);
            transparentFailed=true;
            transparentAvailable=false;
            backing.Color=paper;
            DetachBackground();
        }
        OnBackgroundAvailabilityChanged(wasHigh,transparentAvailable);
    }

    static async Task<WriteableBitmap> DecodeArtwork(string path){
        if(!LocalImage(path))throw new IOException("Invalid artwork path.");
        using var source=File.OpenRead(path);
        using var stream=source.AsRandomAccessStream();
        var decoder=await BitmapDecoder.CreateAsync(stream);
        uint w=decoder.PixelWidth,h=decoder.PixelHeight;
        if(!ValidDimensions(w,h))throw new IOException("Invalid artwork dimensions.");
        double scale=Math.Min(1,2560.0/Math.Max(w,h));
        var transform=new BitmapTransform{
            ScaledWidth=Math.Max(1u,(uint)Math.Round(w*scale)),
            ScaledHeight=Math.Max(1u,(uint)Math.Round(h*scale))
        };
        using var image=await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,
            transform,ExifOrientationMode.RespectExifOrientation,ColorManagementMode.ColorManageToSRgb);
        var bitmap=new WriteableBitmap(image.PixelWidth,image.PixelHeight);
        image.CopyToBuffer(bitmap.PixelBuffer);
        bitmap.Invalidate();
        return bitmap;
    }

    void ApplyBackground(){
        if(glassRoot is not Grid root||closing||glassClosed)return;
        bool dark=root.ActualTheme==ElementTheme.Dark;
        Color paper=wasHigh?windowsUi.GetColorValue(UIColorType.Background):Ink(dark?0x101621u:0xF5F8FFu);
        var tint=wasHigh?paper:TintColor(personal.tintColor,paper);
        bool picture=!wasHigh&&personal.background=="image";
        var file=picture?personal.imagePath:"";
        var key=(picture?"image":"solid",file,dark);
        if(current!=key){
            current=key;
            imageError="";
            surface.Children.Clear();
            if(picture&&personal.opacity>0)LoadGlassImage(file);
        }
        surface.Opacity=picture?Math.Clamp(personal.opacity,0,100)/100d:0;
        if(picture&&personal.opacity<=0)surface.Children.Clear();
        else if(picture&&surface.Children.Count==0&&imageError.Length==0)LoadGlassImage(file);
        glassMessage=imageError;
        if(picture||wasHigh){
            backing.Color=tint;
            if(clearMaterial!=null)DetachBackground();
            OnBackgroundAvailabilityChanged(wasHigh,!wasHigh&&attached&&!transparentFailed);
            if(wasHigh)glassMessage="高对比度已开启，使用系统配色并暂停背景效果。";
            return;
        }
        PrepareBackground(tint);
        if(clearMaterial is not {} target){
            backing.Color=tint;
            if(transparentFailed)glassMessage="当前系统不支持透明背景，已使用不透明底色。";
            return;
        }
        int alpha=(Math.Clamp(personal.clearOpacity,0,100)*255+50)/100;
        backing.Color=tint with {A=(byte)alpha};
        float sigma=alpha==255?0:PresetSigma(personal.blurLevel);
        if(!target.SetBlur(wasEffects?sigma:0)||(!wasEffects&&sigma>0))
            glassMessage="当前系统无法模糊桌面，已保留透明背景。";
    }

    async void LoadGlassImage(string file){
        var image=new Image{Stretch=Stretch.UniformToFill};
        surface.Children.Add(image);
        bool Active()=>!closing&&!glassClosed&&surface.Children.FirstOrDefault()==image;
        try{
            var bitmap=await DecodeArtwork(file);
            if(Active())image.Source=bitmap;
        }catch(Exception){
            if(!Active())return;
            surface.Children.Clear();
            glassMessage=imageError="图片无法读取，已显示底色。请更换图片或切回桌面透视。";
        }
    }
    // WinUI 3 desktop has no CoreWindow for HighContrastChanged. Observe only
    // system material and accessibility notifications, never move/paint ticks.
    delegate nint Subclass(nint window,uint message,nint w,nint l,nuint id,nuint data);
    Subclass backgroundProc=null!;
    [DllImport("comctl32.dll")]static extern bool SetWindowSubclass(nint window,Subclass proc,nuint id,nuint data);
    [DllImport("comctl32.dll")]static extern bool RemoveWindowSubclass(nint window,Subclass proc,nuint id);
    [DllImport("comctl32.dll")]static extern nint DefSubclassProc(nint window,uint message,nint w,nint l);

    [StructLayout(LayoutKind.Sequential)]
    struct BlurRegion {public uint flags;public int enable;public nint region;public int maximized;}
    [DllImport("dwmapi.dll")]static extern int DwmEnableBlurBehindWindow(nint window,ref BlurRegion region);
    [DllImport("gdi32.dll")]static extern nint CreateRectRgn(int left,int top,int right,int bottom);
    [DllImport("gdi32.dll")]static extern bool DeleteObject(nint obj);
    [DllImport("user32.dll")]static extern nint GetDC(nint window);
    [DllImport("user32.dll")]static extern int ReleaseDC(nint window,nint dc);
    [DllImport("user32.dll")]static extern bool GetClientRect(nint window,out WinRect rect);
    [DllImport("user32.dll")]static extern int FillRect(nint dc,ref WinRect rect,nint brush);
    [DllImport("gdi32.dll")]static extern nint GetStockObject(int index);
    [StructLayout(LayoutKind.Sequential)]
    struct WinRect {public int left,top,right,bottom;}
    // Clear only the GDI backing store. Otherwise WinUI can leave a white
    // client area behind the transparent XAML layer in light mode.
    static bool ClearClient(nint window,nint dc) =>
        dc!=0&&GetClientRect(window,out var rect)&&FillRect(dc,ref rect,GetStockObject(4))!=0;

    void SetClearFrame(bool enable){
        var hwnd=WinRT.Interop.WindowNative.GetWindowHandle(this);
        // DWM_BB_ENABLE | DWM_BB_BLURREGION, entirely outside the client:
        // DWM composites per-pixel alpha without applying any desktop blur.
        var region=new BlurRegion {flags=enable?3u:1u,enable=enable?1:0};
        if(enable && (region.region=CreateRectRgn(-2,-2,-1,-1))==0)
            throw new InvalidOperationException("Cannot create alpha region");
        try{
            int result=DwmEnableBlurBehindWindow(hwnd,ref region);
            if(enable)Marshal.ThrowExceptionForHR(result);
            else if(result<0)App.TraceEvent("transparent reset",result.ToString("X"));
        }finally{if(region.region!=0)DeleteObject(region.region);}
        clearFrame=enable;
        if(!enable)return;
        var dc=GetDC(hwnd);
        try{if(!ClearClient(hwnd,dc))throw new InvalidOperationException("Cannot clear client");}
        finally{if(dc!=0)ReleaseDC(hwnd,dc);}
    }

    nint HandleBackground(nint window,uint message,nint w,nint l,nuint id,nuint data){
        if(clearFrame&&message==0x0014&&ClearClient(window,w))return 1; // WM_ERASEBKGND
        var result=DefSubclassProc(window,message,w,l);
        if(!closing&&!glassClosed&&message is 0x0015 or 0x001A or 0x031A or 0x031E or 0x007E){
            try{
                transparentFailed=false;
                if(clearFrame&&message==0x031E)refreshFrame=true;
                ScheduleGlass(true);
            }catch(Exception ex){App.TraceEvent("material notification",ex.GetType().Name);}
        }
        return result;
    }
}
