using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.Imaging;

namespace StudioMute;

sealed partial class SettingsWindow
{
    static readonly string[] ThemeKeys=["default","light","dark","oled"];
    static readonly string[] MaterialKeys=["acrylic","mica","solid","transparent"];
    static readonly string[] SceneKeys=["solid","aurora","ice","sunset","image"];
    const int AppearanceVersion = 4;
    const int MaxFrost = 60;
    const double MinDesktopSigma = 14.5;
    const double MaxSigma = 100;

    // This radius is only for artwork created inside the app.
    static float InAppBlurAmount(int value) => (float)(MaxSigma * Math.Clamp(value, 0, MaxFrost) / MaxFrost);
    static int MigrateFrost(int value, int version)
    {
        if (value <= 0) return 0;
        // v1 saved the raw Gaussian parameter. v2 saved a stepped fade
        // followed by geometric growth. Preserve their rendered strength.
        double sigma = version < 2
            ? 13.27 + 0.1419 * Math.Pow(value, 1.21)
            : value <= 15
                ? MinDesktopSigma * value / 15
                : MinDesktopSigma * Math.Pow(MaxSigma / MinDesktopSigma, (value - 15) / 45.0);
        return Math.Clamp((int)Math.Round(sigma * MaxFrost / MaxSigma), 1, MaxFrost);
    }
    readonly DispatcherTimer appearanceTimer=new(){Interval=TimeSpan.FromMilliseconds(260)};
    StackPanel ruleActions=null!;
    bool appearancePending,choosingFile;
    void NormalizeAppearance(){
        if(!ThemeKeys.Contains(personal.theme))personal.theme="default";
        if(personal.background=="clear"){personal.background="solid";personal.opacity=0;personal.blur=0;}
        if(!SceneKeys.Contains(personal.background))personal.background="aurora";
        personal.opacity=Math.Clamp(personal.opacity,0,100);
        personal.blurLevel=Math.Clamp(personal.blurLevel,0,3);
        personal.blur=Math.Clamp(personal.blur,0,MaxFrost);
        if(personal.appearanceVersion<3)
            personal.blur=MigrateFrost(personal.blur,personal.appearanceVersion);
        if(personal.appearanceVersion<AppearanceVersion){
            // Legacy "solid" meant no artwork, so its opacity adjusted the
            // desktop-facing tint instead. Keep opaque windows opaque.
            if(personal.background=="solid"){
                personal.material=personal.opacity==100?"solid":"acrylic";
                personal.tintOpacity=personal.opacity;
                personal.opacity=65;
            }
            personal.appearanceVersion=AppearanceVersion;
        }
        if(!MaterialKeys.Contains(personal.material))personal.material="acrylic";
        personal.clearOpacity=Math.Clamp(personal.clearOpacity,0,100);
        personal.tintOpacity=Math.Clamp(personal.tintOpacity,0,100);
        personal.tintColor=ColorValid(personal.tintColor)?personal.tintColor.ToUpperInvariant():"";
        personal.imagePath??="";
        if(!LocalImage(personal.imagePath)){
            personal.imagePath="";
            if(personal.background=="image"){
                personal.background="aurora";
                result.Text="背景图片不可用，已切换为极光。";
            }
        }
        appearanceTimer.Tick+=(_,_)=>FlushAppearance();
    }
    static bool ValidDimensions(uint width,uint height)=>width is >0 and <=16384 && height is >0 and <=16384 && (long)width*height<=48000000;
    static bool LocalImage(string path){
        try{
            return Path.IsPathFullyQualified(path)&&path.Length<1024&&path[1]==':'&&
                new DriveInfo(Path.GetPathRoot(path)!).DriveType is DriveType.Fixed or DriveType.Removable &&
                Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" &&
                new FileInfo(path) is {Exists:true,Length:>0 and <=33554432};
        }catch(Exception){return false;}
    }
    void FlushAppearance(){
        appearanceTimer.Stop();
        if(!appearancePending)return;
        if(StoreUi()){
            appearancePending=false;
            App.TraceEvent("appearance",$"theme={personal.theme} material={personal.material} scene={personal.background} opacity={personal.opacity} blur={personal.blur} blurLevel={personal.blurLevel}");
            if(page==Appearance)result.Text=AppearanceHint;
        }
    }
    void UpdateAppearance(bool dragging=false){
        appearancePending=true;
        appearanceTimer.Stop();
        ScheduleGlass(!dragging);
        if(dragging)appearanceTimer.Start();else FlushAppearance();
    }
    async void ChooseImage(){
        if(choosingFile)return;
        choosingFile=true;
        try{
            var picker=new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id);
            foreach(var ext in new[]{".jpg",".jpeg",".png",".bmp"})picker.FileTypeFilter.Add(ext);
            var selectedFile=await picker.PickSingleFileAsync();
            if(closing||selectedFile==null)return;
            var path=selectedFile.Path;
            if(!LocalImage(path))throw new IOException("请选择不超过 32 MB 的本地图片。");
            using var stream=File.OpenRead(path);
            using var random=stream.AsRandomAccessStream();
            var decoder=await BitmapDecoder.CreateAsync(random);
            if(!ValidDimensions(decoder.PixelWidth,decoder.PixelHeight))
                throw new IOException("请选择长边不超过 16384 像素、总像素不超过 4800 万的图片。");
            if(closing)return;
            personal.imagePath=path;
            personal.background="image";
            if(personal.opacity==0)personal.opacity=65;
            UpdateAppearance();
            if(page==Appearance)Render();
        }catch(Exception ex){if(!closing)result.Text="无法载入背景。"+ex.Message;}
        finally{choosingFile=false;}
    }
    static Grid AppearanceOptions(string[] names,int index,Action<int> changed,UIElement[]? samples=null){
        var grid=new Grid{ColumnSpacing=8};
        var buttons=new List<Button>();
        var labels=new List<TextBlock>();
        void Select(int i){
            for(int j=0;j<buttons.Count;j++){
                bool selected=j==i;
                labels[j].Text=selected?"✓ "+names[j]:names[j];
                buttons[j].BorderThickness=new Thickness(selected?2:1);
                buttons[j].Padding=new Thickness(selected?4:5,selected?8:9,selected?4:5,selected?8:9);
                if(selected)buttons[j].BorderBrush=new SolidColorBrush(Windows.UI.Color.FromArgb(255,84,143,192));
                else buttons[j].ClearValue(Control.BorderBrushProperty);
                AutomationProperties.SetHelpText(buttons[j],j==i?"已选中":"切换到"+names[j]);
            }
        }
        for(int i=0;i<names.Length;i++){
            int n=i;
            grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            var b=Btn(names[i],()=>{Select(n);changed(n);});
            b.Padding=new Thickness(5,9,5,9);
            b.HorizontalAlignment=HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            var text=Text(names[i],14,true);labels.Add(text);
            text.HorizontalAlignment=HorizontalAlignment.Center;
            b.Content=samples==null?text:Col(samples[i],text);
            AutomationProperties.SetName(b,names[i]);
            Grid.SetColumn(b,i);grid.Children.Add(b);buttons.Add(b);
        }
        Select(index);return grid;
    }
    static Border Sample(uint left,uint right){
        static Windows.UI.Color Rgb(uint c)=>Windows.UI.Color.FromArgb(255,(byte)(c>>16),(byte)(c>>8),(byte)c);
        var brush=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(1,.8)};
        brush.GradientStops.Add(new(){Color=Rgb(left),Offset=0});
        brush.GradientStops.Add(new(){Color=Rgb(right),Offset=1});
        return new Border{Background=brush,Height=36,CornerRadius=new CornerRadius(5)};
    }
    Action<bool,bool,bool>? refreshMaterialOptions;
    partial void OnMaterialAvailabilityChanged(bool highContrast,bool acrylicSupported,bool micaSupported){
        if(page==Appearance&&!closing)refreshMaterialOptions?.Invoke(highContrast,acrylicSupported,micaSupported);
    }
    Grid TintControls(){
        var swatch=new Border{Width=22,Height=22,CornerRadius=new CornerRadius(5),BorderThickness=new Thickness(1),
            BorderBrush=new SolidColorBrush(Windows.UI.Color.FromArgb(125,140,150,163))};
        var title=Text("背景颜色");
        var automatic=Btn("自动",()=>{personal.tintColor="";UpdateAppearance();});
        var custom=new Button{Content="自定义颜色…"};
        var value=Note("");
        void Refresh(){
            var s=personal.tintColor;
            automatic.IsEnabled=s.Length>0;
            value.Text=s.Length==0?"跟随主题":s;
            swatch.Visibility=s.Length==0?Visibility.Collapsed:Visibility.Visible;
            if(s.Length>0)swatch.Background=new SolidColorBrush(Ink(Convert.ToUInt32(s[1..],16)));
        }
        automatic.Click+=(_,_)=>Refresh();
        custom.Click+=(_,_)=>{
            var picker=new ColorPicker{IsAlphaEnabled=false,IsAlphaSliderVisible=false,
                IsAlphaTextInputVisible=false,IsColorChannelTextInputVisible=false,IsHexInputVisible=true};
            picker.Color=personal.tintColor.Length==0
                ?Ink(personal.theme=="oled"?0u:custom.ActualTheme==ElementTheme.Dark?0x101621u:0xF5F8FFu)
                :Ink(Convert.ToUInt32(personal.tintColor[1..],16));
            var popup=new Flyout();
            var apply=Btn("应用颜色",()=>{
                var c=picker.Color;
                personal.tintColor=$"#{c.R:X2}{c.G:X2}{c.B:X2}";
                Refresh();UpdateAppearance();popup.Hide();
            },true);
            popup.Content=Col(picker,Split(Note("选择颜色或输入色值"),apply));
            popup.ShowAt(custom);
        };
        Refresh();
        return Split(title,Row(swatch,value,automatic,custom));
    }
    void AppearancePage(){
        area.Children.Add(GlassStatus);
        area.Children.Add(Card("界面主题","\uE790",
            AppearanceOptions(["跟随系统","浅色","深色","OLED 黑"],Array.IndexOf(ThemeKeys,personal.theme),
                i=>{personal.theme=ThemeKeys[i];UpdateAppearance();})));
        var file=Btn("选择图片…",ChooseImage);
        var imageName=Note("");
        var useImage=Btn("使用上次图片",()=>{
            if(LocalImage(personal.imagePath)){
                personal.background="image";
                if(personal.opacity==0)personal.opacity=65;
                UpdateAppearance();Render();
            }else ChooseImage();
        });
        var notice=Note("");
        var color=TintControls();
        var clear=MakeSlider("背景透明度",100-personal.clearOpacity,100,"%",v=>{
            personal.clearOpacity=100-v;
            OnMaterialAvailabilityChanged(wasHigh,acrylicAvailable,micaAvailable);
        });
        var tint=MakeSlider("材质透明度",100-personal.tintOpacity,100,"%",v=>personal.tintOpacity=100-v);
        var blur=MakeSlider("图片模糊度",personal.blur,MaxFrost,"",v=>personal.blur=v);
        var opacity=MakeSlider("图片不透明度",personal.opacity,100,"%",v=>{
            personal.opacity=v;
            OnMaterialAvailabilityChanged(wasHigh,acrylicAvailable,micaAvailable);
        });
        var materials=AppearanceOptions(["亚克力","云母","纯色","透明"],Array.IndexOf(MaterialKeys,personal.material),i=>{
            personal.material=MaterialKeys[i];
            UpdateAppearance();
            OnMaterialAvailabilityChanged(wasHigh,acrylicAvailable,micaAvailable);
        });
        var scenes=AppearanceOptions(["无","极光","冰川","晚霞"],Array.IndexOf(SceneKeys,personal.background),
            i=>{
                personal.background=SceneKeys[i];
                if(i!=0&&personal.opacity==0){
                    personal.opacity=65;UpdateAppearance();Render();return;
                }
                UpdateAppearance();
                OnMaterialAvailabilityChanged(wasHigh,acrylicAvailable,micaAvailable);
            },[Sample(0x444E60,0x444E60),Sample(0x4FDCC3,0x455DC2),Sample(0xD3F6FF,0x7894B9),Sample(0xFFCA85,0xA34C92)]);
        var levels=AppearanceOptions(["关闭","轻度","中度","强烈"],personal.blurLevel,i=>{
            personal.blurLevel=i;
            UpdateAppearance();
        });
        var blurCard=Card("背景模糊","\uE81E",levels,Note("先叠加背景图片，再模糊整个背景。切换档位不改变透明度。"));
        var materialCard=Card("窗口材质","\uE7B3",materials,notice,color,tint,clear);
        var pictureCard=Card("背景图片","\uE91B",scenes,Split(imageName,Row(useImage,file)),opacity,blur);
        area.Children.Add(materialCard);
        area.Children.Add(pictureCard);
        area.Children.Add(blurCard);
        static Visibility Show(bool on)=>on?Visibility.Visible:Visibility.Collapsed;
        void Sync(bool high,bool acrylic,bool mica){
            bool art=personal.background!="solid";
            bool covered=art&&personal.background!="image"&&personal.opacity==100;
            bool transparent=personal.material=="transparent";
            bool useAcrylic=personal.material=="acrylic";
            pictureCard.Visibility=Show(!high);
            materials.Visibility=Show(!high);
            tint.Visibility=Show(!high&&!covered&&useAcrylic&&acrylic);
            clear.Visibility=Show(!high&&transparent&&transparentAvailable);
            color.Visibility=Show(!high&&!covered&&(transparent&&transparentAvailable||personal.material=="solid"||useAcrylic&&acrylic));
            opacity.Visibility=Show(art);
            blur.Visibility=Show(!transparent&&art&&personal.opacity>0);
            blurCard.Visibility=Show(!high&&transparent);
            useImage.Visibility=Show(personal.background!="image"&&personal.imagePath.Length>0);
            imageName.Text=personal.background=="image"?"已选图片 · "+Path.GetFileName(personal.imagePath):"本地 JPG、PNG 或 BMP，最大 32 MB";
            notice.Text=high?"高对比度模式使用系统背景色。":
                covered?"图片已盖住窗口底层。调低图片不透明度可露出底层。":
                transparent?(transparentAvailable?(personal.clearOpacity==100?"背景透明度为 0%，调高后可看到窗口后方。":"调高背景透明度可看清窗口后方。下方可叠加图片和模糊效果。"):"透明背景暂不可用，已显示纯色背景。"):
                personal.material=="solid"?"使用纯色背景。":
                useAcrylic?(acrylic?"Windows 提供桌面磨砂，透明度只调整色调浓度。":"亚克力暂不可用，已显示纯色背景。"):
                mica?"云母根据系统主题和桌面壁纸着色。":"云母暂不可用，已显示纯色背景。";
        }
        refreshMaterialOptions=Sync;
        materialCard.Unloaded+=(_,_)=>{
            if(refreshMaterialOptions==Sync)refreshMaterialOptions=null;
        };
        Sync(wasHigh,acrylicAvailable,micaAvailable);
    }
    const string AppearanceHint="外观自动保存，不会启动后台或改变音轨。";
    Grid MakeSlider(string name,int value,int max,string suffix,Action<int> set){
        var label=Text(value+suffix,14,true);label.MinWidth=45;label.TextAlignment=TextAlignment.Right;
        var slider=new Slider{Minimum=0,Maximum=max,Value=value,StepFrequency=1,SmallChange=1,LargeChange=5};
        AutomationProperties.SetName(slider,name);
        slider.ValueChanged+=(_,e)=>{
            int v=(int)Math.Round(e.NewValue);
            label.Text=v+suffix;set(v);UpdateAppearance(true);
        };
        var title=Text(name);title.MinWidth=90;
        var g=new Grid{ColumnSpacing=14};
        g.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        g.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        g.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        Grid.SetColumn(slider,1);Grid.SetColumn(label,2);
        g.Children.Add(title);g.Children.Add(slider);g.Children.Add(label);
        return g;
    }
}
