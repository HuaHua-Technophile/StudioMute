using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.Imaging;

namespace StudioMute;

sealed partial class SettingsWindow
{
    static readonly string[] ThemeKeys=["default","light","dark","oled"];
    static readonly string[] SceneKeys=["aurora","ice","sunset","solid","image"];
    const int AppearanceVersion=2,FadeSteps=15;
    const double DesktopMinSigma=14.5,DesktopMaxSigma=100;
    // The desktop backdrop effect cannot render below its minimum blur radius. For slider
    // values 1..15 that radius fades in so the transition from 0 is gradual; 15..60 then
    // grows the visible radius geometrically, giving equal visual steps.
    static double VisibleRadius(int blur)=>blur<=0?0:blur<=FadeSteps?DesktopMinSigma*blur/FadeSteps:DesktopMinSigma*Math.Pow(DesktopMaxSigma/DesktopMinSigma,(blur-FadeSteps)/(60.0-FadeSteps));
    static float InAppBlurAmount(int blur)=>(float)VisibleRadius(blur);
    static float BlurFade(int blur)=>blur<=0?0:(float)Math.Min(1,blur/(double)FadeSteps);
    static float DesktopBlurAmount(int blur){
        if(blur<=0)return 0;
        double sigma=blur<=FadeSteps?DesktopMinSigma:VisibleRadius(blur);
        // Measured response of the system backdrop effect: sigma(DIP) ~= 13.27 + 0.1419 * amount^1.21.
        double amount=Math.Pow((sigma-13.27)/0.1419,1/1.21);
        return (float)Math.Clamp(amount,1,200);
    }
    // Version 1 stored the raw effect amount. Convert it so existing installations keep a similar look.
    static int LegacyBlur(int blur){
        if(blur<=0)return 0;
        double sigma=13.27+0.1419*Math.Pow(Math.Clamp(blur,0,60),1.21);
        if(sigma<=DesktopMinSigma)return Math.Clamp((int)Math.Round(FadeSteps*sigma/DesktopMinSigma),1,FadeSteps);
        return Math.Clamp((int)Math.Round(FadeSteps+(60-FadeSteps)*Math.Log(sigma/DesktopMinSigma)/Math.Log(DesktopMaxSigma/DesktopMinSigma)),FadeSteps,60);
    }
    readonly DispatcherTimer appearanceTimer=new(){Interval=TimeSpan.FromMilliseconds(260)};
    StackPanel ruleActions=null!;
    bool appearancePending,choosingFile;
    void GoAppearance()=>Go(Appearance);
    void NormalizeAppearance(){
        if(!ThemeKeys.Contains(personal.theme))personal.theme="default";
        if(personal.background=="clear"){personal.background="solid";personal.opacity=0;personal.blur=0;}
        if(!SceneKeys.Contains(personal.background))personal.background="aurora";
        personal.opacity=Math.Clamp(personal.opacity,0,100);
        personal.blur=Math.Clamp(personal.blur,0,60);
        if(personal.appearanceVersion<AppearanceVersion){
            personal.blur=LegacyBlur(personal.blur);
            personal.appearanceVersion=AppearanceVersion;
        }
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
            App.TraceEvent("appearance",$"theme={personal.theme} scene={personal.background} opacity={personal.opacity} blur={personal.blur}");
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
    void AppearancePage(){
        area.Children.Add(GlassStatus);
        var reset=Btn("恢复默认",()=>{
            personal.theme="default";personal.background="aurora";personal.imagePath="";
            personal.opacity=65;personal.blur=LegacyBlur(28);personal.appearanceVersion=AppearanceVersion;
            UpdateAppearance();Render();
        });
        area.Children.Add(Card("界面主题","\uE790",
            AppearanceOptions(["跟随系统","浅色","深色","OLED 黑"],Array.IndexOf(ThemeKeys,personal.theme),
                i=>{personal.theme=ThemeKeys[i];UpdateAppearance();})));
        var file=Btn("选择图片…",ChooseImage);
        var imageName=Note("");
        var useImage=Btn("使用上次图片",()=>{
            if(LocalImage(personal.imagePath)){
                personal.background="image";UpdateAppearance();Render();
            }else ChooseImage();
        });
        var parameters=Col();
        var notice=Note("");

        var frost=MakeSlider("磨砂度",personal.blur,60,"",v=>personal.blur=v);
        var transparency=MakeSlider("背景透明度",100-personal.opacity,100,"%",v=>{personal.opacity=100-v;Sync();});
        parameters.Children.Add(transparency);parameters.Children.Add(frost);
        void Sync(){
            bool solid=personal.background=="solid";
            frost.Children.OfType<Slider>().Single().IsEnabled=!solid||personal.opacity<100;
            useImage.Visibility=personal.background!="image"&&personal.imagePath.Length>0?Visibility.Visible:Visibility.Collapsed;
            imageName.Text=personal.background=="image"?Path.GetFileName(personal.imagePath):"支持本地 JPG、PNG 和 BMP 图片";
            notice.Text=solid?(personal.opacity>=100?"提高背景透明度后可调节桌面磨砂。":"磨砂度设为 0 时，透出的桌面保持清晰。"):"磨砂柔化背景图和透出的桌面，文字和控件保持清晰。";
        }
        var scenes=AppearanceOptions(["极光","冰川","晚霞","纯色"],Array.IndexOf(SceneKeys,personal.background),
            i=>{personal.background=SceneKeys[i];UpdateAppearance();Sync();},
            [Sample(0x4FDCC3,0x455DC2),Sample(0xD3F6FF,0x7894B9),Sample(0xFFCA85,0xA34C92),Sample(0x444E60,0x444E60)]);
        area.Children.Add(Card("窗口背景","\uE91B",scenes,Split(imageName,Row(useImage,file)),parameters,Split(notice,reset)));

        Sync();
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
