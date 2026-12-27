using Wuc=Windows.UI.Composition;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using System.Runtime.InteropServices;
using System.Globalization;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace StudioMute;

sealed partial class SettingsWindow
{
    // One post-composite Gaussian effect for the entire transparent background.
    static float PresetSigma(int level)=>level switch { 1=>4f,2=>14f,3=>32f,_=>0f };
    ClearMaterial? clearMaterial;
    bool glassClosed,queued,themeDirty;
    bool acrylicAvailable=true,micaAvailable=true;
    bool acrylicFailed,micaFailed;
    bool transparentAvailable,transparentFailed,clearFrame;
    string appliedMaterial="solid";
    readonly SolidColorBrush backing=new();
    partial void OnMaterialAvailabilityChanged(bool highContrast, bool acrylicSupported, bool micaSupported);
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
    bool attached;

    readonly Grid artwork=new(){IsHitTestVisible=false};

    void ScheduleGlass(bool theme=false){
        themeDirty|=theme;
        if(queued||closing||glassClosed)return;
        queued=DispatcherQueue.TryEnqueue(()=>{
            queued=false;
            if(closing||glassClosed||glassRoot==null)return;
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

        root.Background=backing;
        root.Children.Add(artwork);
        surface.SizeChanged+=(_,_)=>{
            if(clearMaterial==null||surface.Children.Count==0||surface.Children[0] is Image)return;
            resizePicture.Stop();
            resizePicture.Start();
        };
        resizePicture.Tick+=(_,_)=>{
            resizePicture.Stop();
            if(clearMaterial!=null&&surface.Children.Count>0&&surface.Children[0] is not Image){
                rasterOwner=null;
                ScheduleGlass();
            }
        };
        artwork.Children.Add(surface);
        artwork.Children.Add(frostLayer);
        root.Children.Add(tintLayer);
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
            resizePicture.Stop();
            if(attached)RemoveWindowSubclass(hwnd,backgroundProc,1);
            ReleaseFilter();
            surface.Children.Clear();
        };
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
    static Color TintColor(string? value,Color fallback) =>
        value is {Length:7} && value[0]=='#' &&
        uint.TryParse(value.AsSpan(1),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out var rgb)
            ? Ink(rgb) : fallback;

    // Keep one controller while a tint slider is moving. The base class owns
    // activation, theme and system policy; do not force a permanently active window.
    sealed class AcrylicMaterial(Action failed) : SystemBackdrop {
        DesktopAcrylicController? controller;
        SystemBackdropConfiguration? configuration;
        protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target,XamlRoot root) {
            base.OnTargetConnected(target,root);
            try {
                controller=new DesktopAcrylicController();
                controller.Kind=DesktopAcrylicKind.Thin;
                configuration=GetDefaultSystemBackdropConfiguration(target,root);
                controller.SetSystemBackdropConfiguration(configuration);
                if(!controller.AddSystemBackdropTarget(target))throw new InvalidOperationException("Acrylic target unavailable");
            }catch(Exception ex){
                controller?.Dispose();
                controller=null;
                configuration=null;
                App.TraceEvent("acrylic setup",ex.GetType().Name);
                failed();
            }
        }
        protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target,XamlRoot root) {
            // The controller observes the configuration bound on connect. Re-querying
            // a disconnected target here can throw E_INVALIDARG during a theme change.
        }
        protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target) {
            var previous=controller;
            controller=null;
            configuration=null;
            try { previous?.RemoveSystemBackdropTarget(target); }
            catch(Exception ex){App.TraceEvent("acrylic detach",ex.GetType().Name);}
            finally {
                previous?.Dispose();
                base.OnTargetDisconnected(target);
            }
        }
    }

    // This target lives in Windows.UI.Composition, not WinUI's compositor.
    // Only opt into desktop alpha while the transparent material is selected.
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
        Wuc.CompositionColorBrush? tint;
        Wuc.CompositionSurfaceBrush? picture;
        Wuc.CompositionDrawingSurface? pixels;
        BackdropPixels? uploader;
        public void ReleaseUploader(){
            try{uploader?.Dispose();}
            catch(Exception ex){App.TraceEvent("artwork release",ex.HResult.ToString("X"));}
            uploader=null;
        }
        bool enabled,unavailable;
        const int UseHostBackdropBrush=17;
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(nint window,int attribute,ref int value,int size);

        void ReleaseBlur(){
            blur?.Dispose();
            blur=null;
            tint?.Dispose();
            tint=null;
            picture?.Dispose();
            picture=null;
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

        public bool Connected=>active!=null;
        public void Reset(){
            try{if(active!=null)active.SystemBackdrop=clear;}
            catch(Exception){failed();}
            ReleaseBlur();
        }
        public void ReplacePicture(int width=0,int height=0,Windows.Storage.Streams.IBuffer? data=null){
            var next=data!=null&&compositor!=null
                ?(uploader??=new BackdropPixels(compositor)).Upload(width,height,data):null;
            try{if(picture!=null)picture.Surface=next;}
            catch{next?.Dispose();throw;}
            var old=pixels;
            pixels=next;
            old?.Dispose();
        }

        void CreateGraph(Wuc.Compositor c){
            // Source-over order: the live desktop, an optional solid tint, then
            // one flattened picture. Its single opacity node precedes the filter.
            using var opacity=new OpacityEffect {
                Name="Image",Opacity=1,Source=new Wuc.CompositionEffectSourceParameter("art")
            };
            using var composite=new CompositeEffect {
                Mode=Microsoft.Graphics.Canvas.CanvasComposite.SourceOver,
                Sources={
                    new Wuc.CompositionEffectSourceParameter("desktop"),
                    new Wuc.CompositionEffectSourceParameter("tint"),
                    opacity
                }
            };
            using var effect=new GaussianBlurEffect {
                Name="Frost",BlurAmount=0,BorderMode=EffectBorderMode.Hard,Source=composite
            };
            using var factory=c.CreateEffectFactory(effect,new[]{"Frost.BlurAmount","Image.Opacity"});
            tint=c.CreateColorBrush(Colors.Transparent);
            picture=c.CreateSurfaceBrush();
            picture.Stretch=Wuc.CompositionStretch.UniformToFill;
            picture.HorizontalAlignmentRatio=picture.VerticalAlignmentRatio=0.5f;
            picture.Surface=pixels;
            blur=factory.CreateBrush();
            blur.SetSourceParameter("tint",tint);
            blur.SetSourceParameter("desktop",clear);
            blur.SetSourceParameter("art",pixels==null?clear:picture);
        }

        public bool SetLayers(float amount,Color color,float opacity){
            if(active==null||compositor==null)return true;
            if(amount<=0)unavailable=false;
            try{
                if(amount==0&&pixels==null&&color.A==0){
                    active.SystemBackdrop=clear;
                    ReleaseBlur();
                    return true;
                }
                if(blur==null)CreateGraph(compositor);
                bool useDesktop=amount>0&&color.A<255;
                if(useDesktop&&host==null&&!unavailable){
                    try{
                        int on=1;
                        Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(hwnd,UseHostBackdropBrush,ref on,sizeof(int)));
                        enabled=true;
                        host=compositor.CreateHostBackdropBrush();
                        blur!.SetSourceParameter("desktop",host);
                    }catch(Exception ex){
                        unavailable=true;
                        ReleaseHost();
                        App.TraceEvent("desktop blur",ex.HResult.ToString("X"));
                    }
                }
                if(!useDesktop&&host!=null){
                    blur!.SetSourceParameter("desktop",clear);
                    ReleaseHost();
                }
                tint!.Color=color;
                blur!.SetSourceParameter("art",pixels==null?clear:picture);
                blur.Properties.InsertScalar("Image.Opacity",opacity);
                blur.Properties.InsertScalar("Frost.BlurAmount",useDesktop&&unavailable?0:amount);
                active.SystemBackdrop=blur;
                return !useDesktop||!unavailable;
            }catch(Exception ex){
                App.Log(ex,"composition graph");
                try{active.SystemBackdrop=clear;}catch(Exception){failed();}
                ReleaseBlur();
                throw;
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
                pixels?.Dispose();
                pixels=null;
                ReleaseUploader();
                clear?.Dispose();
                clear=null;
                compositor?.Dispose();
                compositor=null;
                base.OnTargetDisconnected(target);
            }
        }
    }

    static bool Supported(Func<bool> check){
        try{return check();}
        catch(Exception){return false;}
    }

    void ApplyWindowMaterial(Color paper) {
        var chosen=personal.material;
        bool enabled=!wasHigh&&wasEffects;
        acrylicAvailable=enabled&&!acrylicFailed&&Supported(DesktopAcrylicController.IsSupported);
        micaAvailable=enabled&&!micaFailed&&Supported(MicaController.IsSupported);
        transparentAvailable=!wasHigh&&attached&&!transparentFailed;
        var actual=chosen switch {
            "acrylic" when acrylicAvailable => "acrylic",
            "mica" when micaAvailable => "mica",
            "transparent" when transparentAvailable => "transparent",
            _ => "solid"
        };
        var tint=wasHigh || chosen=="mica" ? paper : TintColor(personal.tintColor,paper);
        try{
            if(actual!=appliedMaterial){
                backing.Color=paper;
                SystemBackdrop=null;
                clearMaterial=null;
                if(clearFrame)SetClearFrame(false);
                appliedMaterial="solid";
                if(actual=="acrylic"){
                    var acrylic=new AcrylicMaterial(()=>{
                        acrylicFailed=true;
                        ScheduleGlass();
                    });
                    SystemBackdrop=acrylic;
                }else if(actual=="mica"){
                    SystemBackdrop=new MicaBackdrop();
                }else if(actual=="transparent"){
                    clearMaterial=new ClearMaterial(WinRT.Interop.WindowNative.GetWindowHandle(this),()=>{
                        transparentFailed=true;
                        ScheduleGlass();
                    },()=>{rasterOwner=null;ScheduleGlass();});
                    SystemBackdrop=clearMaterial;
                    SetClearFrame(true);
                }
                appliedMaterial=actual;
            }
            // Some WinAppSDK versions accept controller tint updates but do
            // not repaint the active material. Apply our tint as an ordinary
            // translucent layer above DWM and below the artwork instead.
            backing.Color=actual switch {
                "acrylic"=>tint with {A=(byte)((Math.Clamp(personal.tintOpacity,0,100)*255+50)/100)},
                "transparent"=>tint with {A=(byte)((Math.Clamp(personal.clearOpacity,0,100)*255+50)/100)},
                "mica"=>Colors.Transparent,
                _=>tint
            };
        }catch(Exception ex){
            App.TraceEvent("material setup",ex.GetType().Name);
            if(actual=="acrylic"){acrylicFailed=true;acrylicAvailable=false;}
            if(actual=="mica"){micaFailed=true;micaAvailable=false;}
            if(actual=="transparent"){transparentFailed=true;transparentAvailable=false;}
            backing.Color=tint;
            SystemBackdrop=null;
            clearMaterial=null;
            if(clearFrame)SetClearFrame(false);
            appliedMaterial="solid";
        }
        OnMaterialAvailabilityChanged(wasHigh,acrylicAvailable,micaAvailable);
    }

    long imageGeneration;
    bool imageReady;
    readonly DispatcherTimer resizePicture=new(){Interval=TimeSpan.FromMilliseconds(160)};
    ClearMaterial? rasterOwner;
    UIElement? rasterSource;
    string renderError="";

    // Decode the local file directly. A hidden XAML Image can return an empty
    // RenderTargetBitmap before the first layout or on material changes.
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

    // Render only the artwork subtree. A live monitor, another HWND,
    // the navigation pane and text never participate in this one-off upload.
    async void UpdatePicture(ClearMaterial target){
        if(!target.Connected)return;
        UIElement? source=imageReady?surface.Children.FirstOrDefault():null;
        if(rasterSource==source&&rasterOwner==target)return;
        rasterSource=source;
        rasterOwner=target;
        var generation=++imageGeneration;
        renderError="";
        bool Valid()=>generation==imageGeneration&&target==clearMaterial&&target.Connected&&!closing&&!glassClosed;
        try{
            // Retain the previous GPU image during resizing and asynchronous
            // replacement. Removing the picture is the only explicit clear.
            if(source==null){
                if(imageReady)target.ReplacePicture();
                else rasterOwner=null;
                return;
            }
            for(int attempt=0;attempt<2;attempt++){
                int width=0,height=0;
                Windows.Storage.Streams.IBuffer? data=null;
                try{
                    if(source is Image { Source: WriteableBitmap decoded }){
                        width=decoded.PixelWidth;
                        height=decoded.PixelHeight;
                        data=decoded.PixelBuffer;
                    }else{
                        surface.UpdateLayout();
                        double scale=surface.XamlRoot?.RasterizationScale??1;
                        var w=surface.ActualWidth*scale;
                        var h=surface.ActualHeight*scale;
                        if(w<1||h<1)throw new InvalidOperationException("Artwork not yet arranged.");
                        double factor=Math.Min(1,2560/Math.Max(w,h));
                        var bitmap=new RenderTargetBitmap();
                        await bitmap.RenderAsync(surface,Math.Max(1,(int)(w*factor)),Math.Max(1,(int)(h*factor)));
                        if(!Valid())return;
                        data=await bitmap.GetPixelsAsync();
                        width=bitmap.PixelWidth;
                        height=bitmap.PixelHeight;
                    }
                    if(!Valid())return;
                    if(width<=0||height<=0||data.Length!=4L*width*height)
                        throw new InvalidOperationException("Artwork frame incomplete.");
                    try{target.ReplacePicture(width,height,data);}
                    catch{target.ReleaseUploader();throw;}
                    ScheduleGlass();
                    return;
                }catch(Exception ex){
                    if(!Valid())return;
                    App.TraceEvent("artwork frame",$"attempt={attempt+1} width={width} height={height} bytes={data?.Length} result={ex.HResult:X}");
                    if(attempt!=0)throw;
                    await Task.Delay(120);
                    if(!Valid())return;
                }
            }
        }catch(Exception ex){
            if(!Valid())return;
            App.Log(ex,"artwork upload");
            renderError="背景图片无法合成，已关闭背景模糊。";
            ScheduleGlass();
        }
    }

    void ApplyMaterial(){
        if(glassRoot is not Grid root || closing||glassClosed)return;
        bool dark=root.ActualTheme==ElementTheme.Dark,oled=personal.theme=="oled",high=wasHigh;
        Color paper=high?windowsUi.GetColorValue(UIColorType.Background):Ink(oled?0u:dark?0x101621u:0xF5F8FFu);
        ApplyWindowMaterial(paper);
        // At zero opacity, release the image and the effect instead of retaining
        // an invisible texture. A hidden image can still be changed in Settings.
        var mode=high||personal.opacity<=0?"solid":personal.background??"solid";
        var file=mode=="image"?personal.imagePath??"":"";
        var key=(mode,file,dark,oled);
        if(current!=key){
            current=key;
            imageError="";
            surface.Children.Clear();
            imageReady=mode!="image";
            if(mode=="image")LoadGlassImage(file,dark);
            else if(mode!="solid")surface.Children.Add(Artwork(mode,dark));
        }
        glassMessage=imageError;
        double opacity=mode=="solid"?0:Math.Clamp(personal.opacity,0,100)/100d;
        if(clearMaterial is { } target){
            ReleaseFilter();
            UpdatePicture(target);
            tintLayer.Background=null;
            artwork.Opacity=0;
            var color=backing.Color;
            backing.Color=Colors.Transparent;
            float sigma=PresetSigma(personal.blurLevel);
            try{
                if(renderError!="")throw new InvalidOperationException(renderError);
                if(!target.SetLayers(wasEffects?sigma:0,color,(float)opacity)||(!wasEffects&&sigma>0))
                    glassMessage="当前系统无法模糊桌面，已保留透明背景。";
            }catch(Exception){
                target.Reset();
                artwork.Opacity=opacity;
                backing.Color=color;
                glassMessage=renderError!=""?renderError:"图形设备不支持合成，已保留原背景。";
            }
        }else{
            rasterOwner=null;
            rasterSource=null;
            artwork.Opacity=opacity;
            tintLayer.Background=new SolidColorBrush(paper with {A=(byte)(opacity*(oled?218:mode=="image"?100:24))});
            ApplyFilter(mode=="solid"?0:InAppBlurAmount(personal.blur));
        }
        if(high)glassMessage="高对比度已开启，使用系统配色并暂停背景效果。";
        else if(appliedMaterial!=personal.material)
            glassMessage=!wasEffects&&personal.material!="transparent"?"系统透明效果已关闭，使用纯色底层。":"当前系统不支持所选材质，使用纯色底层。";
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
            imageReady=true;
            ScheduleGlass();
        }
        try{
            var bitmap=await DecodeArtwork(file);
            if(Active()){image.Source=bitmap;imageReady=true;ScheduleGlass();}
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
                acrylicFailed=micaFailed=transparentFailed=false;
                if(clearFrame&&message==0x031E)appliedMaterial="reset";
                ScheduleGlass(true);
            }catch(Exception ex){App.TraceEvent("material notification",ex.GetType().Name);}
        }
        return result;
    }
}
