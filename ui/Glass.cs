using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace StudioMute;

sealed partial class SettingsWindow
{
    readonly SwapChainPanel precisePanel=new(){Opacity=0,IsHitTestVisible=false};
    readonly DispatcherTimer renderTimer=new(){Interval=TimeSpan.FromMilliseconds(33)};
    DesktopFrost? desktopRenderer;
    bool precisionRequested,precisionFailed,preciseVisible;
    bool windowActive;
    void SetCadence(bool suspended){
        var interval=TimeSpan.FromMilliseconds(suspended?250:windowActive?50:125);
        if(renderTimer.Interval!=interval)renderTimer.Interval=interval;
    }

    void StopPrecision(){
        precisePanel.Opacity=0;
        preciseVisible=false;
        var renderer=desktopRenderer;
        desktopRenderer=null;
        try{renderer?.Dispose();}
        catch(Exception ex){App.Log(ex,"frost cleanup");}
    }

    void RenderDesktop(){
        if(closing||!precisionRequested||precisionFailed)return;
        try{
            desktopRenderer??=new DesktopFrost(precisePanel,WinRT.Interop.WindowNative.GetWindowHandle(this));
            var previous=preciseVisible;
            bool visible=desktopRenderer.Draw(personal.blur);
            SetCadence(desktopRenderer.Suspended);
            if(!visible&&desktopRenderer.Suspended)StopPrecision();
            preciseVisible=visible;
            if(visible!=previous)ApplyMaterial();
        }catch(Exception ex){
            App.Log(ex,"precise frost");
            precisionFailed=true;
            renderTimer.Stop();
            StopPrecision();
            ApplyMaterial();
        }
    }

    void ConfigurePrecision(bool enabled){
        if(precisionRequested==enabled)return;
        precisionRequested=enabled;
        precisionFailed=false;
        if(enabled)renderTimer.Start();
        else{
            renderTimer.Stop();
            StopPrecision();
        }
    }
    readonly AccessibilitySettings contrast = new();
    readonly UISettings windowsUi = new();
    readonly Grid surface = new() { IsHitTestVisible=false };
    readonly Border frostLayer = new() { IsHitTestVisible=false };
    readonly Border tintLayer = new() { IsHitTestVisible=false };
    readonly SolidColorBrush paneTint = new();
    readonly SolidColorBrush paneShade = new();
    readonly SolidColorBrush navLine = new();
    readonly LinearGradientBrush cardFace = Ramp(Colors.Transparent, Colors.Transparent, Colors.Transparent);
    readonly LinearGradientBrush cardEdge = Ramp(Colors.Transparent, Colors.Transparent, Colors.Transparent);
    Grid? glassRoot;
    CompositionEffectBrush? frost;
    SpriteVisual? filter;
    (string background,string file,bool dark,bool oled)? current;
    readonly Border GlassStatus=GlassCard(Note(""));
    string glassMessage {
        set {((TextBlock)GlassStatus.Child).Text=value;GlassStatus.Visibility=value.Length==0?Visibility.Collapsed:Visibility.Visible;}
    }
    bool transparencyAvailable,backdropReady,attached,queued,themeDirty,hostEnabled;

    readonly Grid artwork=new(){IsHitTestVisible=false};

    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(nint window,int attribute,ref int value,int size);
    void ScheduleGlass(bool theme=false){
        themeDirty|=theme;
        if(queued||closing)return;
        queued=DispatcherQueue.TryEnqueue(()=>{
            queued=false;
            if(closing||glassRoot==null)return;
            bool refresh=themeDirty;themeDirty=false;
            try{
                if(refresh)ApplyGlass();else ApplyMaterial();
            }catch(Exception e){App.Log(e,"glass update");glassMessage="当前图形效果不可用，请切换纯色背景。";}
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
        var card=new Border {CornerRadius=new CornerRadius(19),Padding=new Thickness(20,17,20,18),
            BorderThickness=new Thickness(1), Child=box};
        card.Loaded+=(_,_)=>{
            if(card.XamlRoot?.Content is Grid root && root.Resources.ContainsKey("GlassFace")){
                card.Background=(Brush)root.Resources["GlassFace"];
                card.BorderBrush=(Brush)root.Resources["GlassEdge"];
            }
        };
        return card;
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

        root.Children.Add(precisePanel);
        Activated+=(_,args)=>windowActive=args.WindowActivationState!=WindowActivationState.Deactivated;
        renderTimer.Tick+=(_,_)=>RenderDesktop();
        root.Children.Add(artwork);
        artwork.Children.Add(surface);
        artwork.Children.Add(frostLayer);
        root.Children.Add(tintLayer);
        root.Children.Add(menu);
        nint hwnd=WinRT.Interop.WindowNative.GetWindowHandle(this);
        root.Loaded+=(_,_)=>{
            attached=EnableClearFrame(hwnd) && SetWindowSubclass(hwnd,BackgroundProc,1,0);
            int enabled=1;
            hostEnabled=attached && DwmSetWindowAttribute(hwnd,17,ref enabled,4)==0;
            transparencyAvailable=attached && backdropReady;
            if(attached){
                var dc=GetDC(hwnd);
                if(dc!=0)try{ClearClient(hwnd,dc);}finally{ReleaseDC(hwnd,dc);}
            }
            ScheduleGlass(true);
            poll.Tick+=(_,_)=>{
                if(!closing&&(wasHigh!=contrast.HighContrast||wasEffects!=windowsUi.AdvancedEffectsEnabled))ScheduleGlass(true);
            };
        };
        root.ActualThemeChanged+=(_,_)=>ScheduleGlass(true);
        Closed+=(_,_)=>{
            renderTimer.Stop();
            StopPrecision();
            if(attached)RemoveWindowSubclass(hwnd,BackgroundProc,1);
            ReleaseFilter();
            ApplyDesktopBlur(0,0);
            surface.Children.Clear();
        };
        try{SystemBackdrop=new ClearBackdrop(ready=>{backdropReady=ready;ScheduleGlass(true);});}
        catch(Exception ex){App.TraceEvent("glass setup",ex.GetType().Name);}
        return root;
    }

    void ReleaseFilter() {
        if(filter!=null)ElementCompositionPreview.SetElementChildVisual(frostLayer,null);
        filter?.Dispose();
        filter=null;
        frost?.Dispose();
        frost=null;
    }

    // An in-app backdrop samples exactly the artwork below it. Never blur
    // any labels, controls or foreign desktop windows.
    void ApplyFilter(float amount) {
        if(amount<=0){ReleaseFilter();return;}
        try{
            if(frost==null){
                var compositor=ElementCompositionPreview.GetElementVisual(frostLayer).Compositor;
                using var effect=new GaussianBlurEffect {
                    Name="Glass", BlurAmount=amount, BorderMode=EffectBorderMode.Hard,
                    Source=new CompositionEffectSourceParameter("art")
                };
                using var factory=compositor.CreateEffectFactory(effect,new[]{"Glass.BlurAmount"});
                frost=factory.CreateBrush();
                frost.SetSourceParameter("art",compositor.CreateBackdropBrush());
                filter=compositor.CreateSpriteVisual();
                filter.RelativeSizeAdjustment=System.Numerics.Vector2.One;
                filter.Brush=frost;
                ElementCompositionPreview.SetElementChildVisual(frostLayer,filter);
            }
            frost.Properties.InsertScalar("Glass.BlurAmount",amount);
        }
        catch(Exception ex){
            ReleaseFilter();
            App.TraceEvent("glass filter",ex.GetType().Name);
            glassMessage="图形设备不支持磨砂，已保留原背景。";
        }
    }

    void ApplyDesktopBlur(float amount,float fade){
        try{if(SystemBackdrop is ClearBackdrop backdrop)backdrop.SetBlur(hostEnabled?amount:0,hostEnabled?fade:0);
            if(!hostEnabled&&amount>0)glassMessage="当前系统不支持桌面磨砂，仅柔化背景图。";}
        catch(Exception ex){App.TraceEvent("desktop blur",ex.GetType().Name+" "+ex.HResult);glassMessage="桌面磨砂不可用。";}
    }
    void ApplyGlass() {
        var theme=personal.theme switch {"dark" or "oled"=>ElementTheme.Dark,"light"=>ElementTheme.Light,_=>ElementTheme.Default};

        if(glassRoot is not Grid root || closing)return;
        if(root.RequestedTheme!=theme){
            root.RequestedTheme=theme;
            ScheduleGlass(true);
            return;
        }
        bool dark=root.ActualTheme==ElementTheme.Dark,oled=personal.theme=="oled";
        bool high=wasHigh=contrast.HighContrast;
        bool effects=wasEffects=windowsUi.AdvancedEffectsEnabled;
        Color paper=high?windowsUi.GetColorValue(UIColorType.Background):Ink(oled?0u:dark?0x101621u:0xF5F8FFu);
        Color text=high?windowsUi.GetColorValue(UIColorType.Foreground):dark?Colors.White:Ink(0x111827);
        if(high){
            Update(cardFace,paper,paper,paper);
            Update(cardEdge,text,text,text);
        }else if(oled){
            Update(cardFace,Ink(0x16181F,228),Ink(0,246),Ink(0x03050A,240));
            Update(cardEdge,Ink(0xCCD7E8,104),Ink(0xB4C2DE,32),Ink(0xD9F4FF,56));
        }else if(dark){
            Update(cardFace,Ink(0x344964,197),Ink(0x131D32,197),Ink(0x192D42,186));
            Update(cardEdge,Ink(0xDCF3FF,185),Ink(0xB0CDFF,37),Ink(0x8FD4F3,96));
        }else{
            Update(cardFace,Ink(0xFFFFFF,218),Ink(0xFAFCFF,177),Ink(0xFFFFFF,204));
            Update(cardEdge,Colors.White,Ink(0xA5BCD2,103),Ink(0xFFFFFF,236));
        }
        navLine.Color=high?text:Ink(dark?0xFFFFFFu:0x556683u,39);
        paneShade.Color=paper;
        paneTint.Color=high||oled?paper:paper with {A=188};
        footer.Background=new SolidColorBrush(high||oled?paper:paper with {A=207});
        var title=AppWindow.TitleBar;
        title.BackgroundColor=title.ButtonBackgroundColor=paper;
        title.ForegroundColor=title.ButtonForegroundColor=text;
        title.InactiveBackgroundColor=title.ButtonInactiveBackgroundColor=paper;
        title.InactiveForegroundColor=title.ButtonInactiveForegroundColor=text;
        ApplyMaterial();
    }
    void ApplyMaterial(){
        if(glassRoot is not Grid root || closing)return;
        transparencyAvailable=attached && backdropReady;
        bool dark=root.ActualTheme==ElementTheme.Dark,oled=personal.theme=="oled",high=wasHigh,effects=wasEffects;
        Color paper=high?windowsUi.GetColorValue(UIColorType.Background):Ink(oled?0u:dark?0x101621u:0xF5F8FFu);
        var mode=personal.background??"aurora";
        var file=mode=="image"?personal.imagePath??"":"";
        bool fallback=high||!effects||!transparencyAvailable;
        if(high)mode="solid";
        var key=(mode,file,dark,oled);
        glassMessage=imageError;
        if(current!=key){
            current=key;
            glassMessage=imageError="";
            surface.Children.Clear();
            if(mode=="image")LoadGlassImage(file,dark);
            else if(mode!="solid")surface.Children.Add(Artwork(mode,dark));
        }
        int alpha=fallback?255:(int)Math.Round(Math.Clamp(personal.opacity,0,100)*2.55);
        ConfigurePrecision(personal.preciseFrost && !fallback && alpha<255 && personal.blur>0);
        precisePanel.Opacity=preciseVisible?1:0;
        artwork.Opacity=alpha/255d;
        root.Background=new SolidColorBrush(paper with {A=(byte)((mode=="solid"&&!preciseVisible)||fallback?alpha:0)});
        tintLayer.Background=new SolidColorBrush(paper with {A=(byte)(alpha*(mode=="solid"?(preciseVisible?255:0):oled?218:mode=="image"?100:24)/255)});
        ApplyFilter(mode=="solid"||alpha==0?0:InAppBlurAmount(personal.blur));
        bool systemBlur=!preciseVisible && !fallback && alpha<255;
        ApplyDesktopBlur(systemBlur?DesktopBlurAmount(personal.blur):0, systemBlur?BlurFade(personal.blur):0);
        if(precisionFailed)glassMessage="精确磨砂不可用，已回退到系统效果。重新勾选可重试。";
        if(fallback)glassMessage=high?"系统高对比度已启用，使用纯色背景。":!effects?"系统透明效果已关闭，保留应用内背景。":"桌面透明效果不可用，背景已切换为不透明。";
    }

    async void LoadGlassImage(string file,bool dark) {
        var image=new Image{Stretch=Stretch.UniformToFill};
        surface.Children.Add(image);
        bool Active()=>!closing&&surface.Children.FirstOrDefault()==image;
        void Fallback(){
            if(!Active())return;
            surface.Children.Clear();
            surface.Children.Add(Artwork("aurora",dark));
            glassMessage=imageError="背景图片不可用，已显示内置背景。";
        }
        try{
            if(!LocalImage(file)){Fallback();return;}
            using var source=File.OpenRead(file);
            using var stream=source.AsRandomAccessStream();
            var decoder=await BitmapDecoder.CreateAsync(stream);
            if(!Active())return;
            uint w=decoder.PixelWidth,h=decoder.PixelHeight;
            if(!ValidDimensions(w,h)){Fallback();return;}
            var bitmap=new BitmapImage();
            if(w>=h&&w>1920)bitmap.DecodePixelWidth=1920;
            if(h>w&&h>1920)bitmap.DecodePixelHeight=1920;
            stream.Seek(0);
            await bitmap.SetSourceAsync(stream);
            if(Active())image.Source=bitmap;
        }catch(Exception){Fallback();}
    }

    static Viewbox Artwork(string mode,bool dark) {
        (uint a,uint b,uint c,uint d)=mode switch {
            "sunset"=>(0xFF8A50u,0xFF5997u,0x894AE5u,0xFFDCA8u),
            "ice"=>(0x469DB3u,0xBCD8FFu,0x546CBFu,0xC2FFFFu),
            _=>(0x7653FFu,0x1782F5u,0x11DAC8u,0x85FCDEu)
        };
        var mesh=new Canvas{Width=1100,Height=820,Background=Ramp(
            Ink(dark?0x0B1628u:0xF6FBFFu),Ink(dark?0x1D234Au:0xDDE8FFu),Ink(dark?0x082337u:0xF5FEFFu))};
        void Orb(double x,double y,double radius,uint color) {
            var fill=new RadialGradientBrush();
            fill.GradientStops.Add(new GradientStop{Color=Ink(color,dark?197:165)});
            fill.GradientStops.Add(new GradientStop{Offset=1,Color=Ink(color,0)});
            var layer=new Ellipse{Width=radius*2,Height=radius*2,Fill=fill};
            Canvas.SetLeft(layer,x-radius); Canvas.SetTop(layer,y-radius);
            mesh.Children.Add(layer);
        }
        Orb(75,75,500,a);
        Orb(789,60,570,b);
        Orb(900,690,571,c);
        Orb(460,845,458,d);
        var arc=new Ellipse{Width=1350,Height=404,StrokeThickness=40,
            Stroke=Ramp(Ink(d,86),Ink(b,135),Ink(c,45)),
            RenderTransform=new RotateTransform{Angle=-31}};
        Canvas.SetLeft(arc,-184);Canvas.SetTop(arc,745);mesh.Children.Add(arc);
        return new Viewbox{Stretch=Stretch.UniformToFill,Child=mesh};
    }

    sealed class ClearBackdrop(Action<bool> connected):SystemBackdrop {
        [DllImport("CoreMessaging.dll")]
        static extern int CreateDispatcherQueueController(Options options,out nint controller);
        [StructLayout(LayoutKind.Sequential)]
        struct Options{public int size,type,apartment;}
        // WinUI uses the Microsoft.UI dispatcher. A Windows.System queue on
        // this STA is also required by the Windows compositor. Keep one for
        // the life of the single UI thread, independent of theme changes.
        static Windows.System.DispatcherQueueController? queue;
        Windows.UI.Composition.Compositor? compositor;
        ICompositionSupportsSystemBackdrop? active;
        Windows.UI.Composition.CompositionColorBrush? clear;
        Windows.UI.Composition.CompositionEffectBrush? blur;
        bool blurVisible;
        public void SetBlur(float amount,float fade){
            if(active==null||compositor==null)return;
            if(amount<=0||fade<=0){if(blurVisible){active.SystemBackdrop=clear;blurVisible=false;}return;}
            if(blur==null){
                using var gaussian=new GaussianBlurEffect{Name="Frost",BlurAmount=amount,BorderMode=EffectBorderMode.Hard,Source=new Windows.UI.Composition.CompositionEffectSourceParameter("desktop")};
                using var fadeEffect=new OpacityEffect{Name="Fade",Opacity=fade,Source=gaussian};
                using var factory=compositor.CreateEffectFactory(fadeEffect,new[]{"Frost.BlurAmount","Fade.Opacity"});
                var brush=factory.CreateBrush();
                brush.SetSourceParameter("desktop",compositor.CreateHostBackdropBrush());
                blur=brush;
            }
            blur.Properties.InsertScalar("Frost.BlurAmount",amount);
            blur.Properties.InsertScalar("Fade.Opacity",fade);
            if(!blurVisible){active.SystemBackdrop=blur;blurVisible=true;}
        }
        protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target,XamlRoot root){
            base.OnTargetConnected(target,root);
            try{
                if(Windows.System.DispatcherQueue.GetForCurrentThread()==null&&queue==null){
                    Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(new Options{size=12,type=2,apartment=2},out var raw));
                    try{queue=Windows.System.DispatcherQueueController.FromAbi(raw);}
                    finally{Marshal.Release(raw);}
                }
                compositor=new Windows.UI.Composition.Compositor();
                active=target;
                target.SystemBackdrop=clear=compositor.CreateColorBrush(Colors.Transparent);
                connected(true);
            }catch(Exception ex){App.TraceEvent("desktop alpha",ex.GetType().Name);}
        }
        protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target){
            active=null;clear=null;blur=null;blurVisible=false;
            connected(false);
            target.SystemBackdrop=null;
            compositor?.Dispose();
            compositor=null;
            base.OnTargetDisconnected(target);
        }
    }
    delegate nint Subclass(nint window,uint message,nint w,nint l,nuint id,nuint data);
    static readonly Subclass BackgroundProc=HandleBackground;
    [DllImport("comctl32.dll")]static extern bool SetWindowSubclass(nint window,Subclass proc,nuint id,nuint data);
    [DllImport("comctl32.dll")]static extern bool RemoveWindowSubclass(nint window,Subclass proc,nuint id);
    [DllImport("comctl32.dll")]static extern nint DefSubclassProc(nint window,uint message,nint w,nint l);
    [DllImport("user32.dll")]static extern nint GetDC(nint window);
    [DllImport("user32.dll")]static extern int ReleaseDC(nint window,nint dc);
    [DllImport("user32.dll")]static extern bool GetClientRect(nint window,out WinRect rect);
    [DllImport("user32.dll")]static extern int FillRect(nint dc,ref WinRect rect,nint brush);
    [DllImport("gdi32.dll")]static extern nint GetStockObject(int index);
    [StructLayout(LayoutKind.Sequential)]
    struct WinRect {public int left,top,right,bottom;}
    static bool ClearClient(nint window,nint dc) =>
        GetClientRect(window,out var rect)&&FillRect(dc,ref rect,GetStockObject(4))!=0;
    // WinUI repaints the client backing store white when the light theme is
    // active. Erase only that GDI backing store, not the composition visuals.
    static nint HandleBackground(nint window,uint message,nint w,nint l,nuint id,nuint data){
        if(message==0x0014&&ClearClient(window,w))return 1; // WM_ERASEBKGND
        if(message==0x031E)EnableClearFrame(window); // WM_DWMCOMPOSITIONCHANGED
        return DefSubclassProc(window,message,w,l);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct BlurRegion {public uint flags;public int enable;public nint region;public int maximized;}
    [DllImport("dwmapi.dll")]static extern int DwmEnableBlurBehindWindow(nint window,ref BlurRegion region);
    [DllImport("gdi32.dll")]static extern nint CreateRectRgn(int left,int top,int right,int bottom);
    [DllImport("gdi32.dll")]static extern bool DeleteObject(nint obj);
    static bool EnableClearFrame(nint hwnd){
        // An empty region opts into DWM alpha composition, with no OS blur applied.
        var region=new BlurRegion {flags=3,enable=1,region=CreateRectRgn(-2,-2,-1,-1)};
        if(region.region==0)return false;
        try{return DwmEnableBlurBehindWindow(hwnd,ref region)==0;}
        finally{DeleteObject(region.region);}
    }
}
