using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.Imaging;

namespace StudioMute;

sealed partial class SettingsWindow
{
    static readonly string[] ThemeKeys=["default","light","dark"];
    static readonly string[] SceneKeys=["solid","aurora","ice","sunset","image"];
    const int AppearanceVersion=5;
    readonly DispatcherTimer appearanceTimer=new(){Interval=TimeSpan.FromMilliseconds(260)};
    StackPanel ruleActions=null!;
    bool appearancePending,choosingFile;
    int pictureRevision;
    void NormalizeAppearance(){
        if(personal.theme=="oled")personal.theme="dark";
        if(!ThemeKeys.Contains(personal.theme))personal.theme="default";
        personal.backgrounds=(personal.backgrounds??new()).Where(p=>ThemeKeys.Contains(p.Key)&&p.Value!=null)
            .ToDictionary(p=>p.Key,p=>p.Value);
        if(personal.appearanceVersion<AppearanceVersion){
            if(personal.background=="clear"){
                personal.background="solid";
                personal.opacity=0;
            }
            if(personal.appearanceVersion<4&&personal.background=="solid"){
                personal.tintOpacity=personal.opacity;
                personal.opacity=65;
            }
            if(personal.material!="transparent"){
                bool opaque=personal.material is "solid" or "mica";
                personal.clearOpacity=opaque?100:personal.tintOpacity??55;
                if(personal.material=="mica")personal.tintColor="";
                int oldBlur=personal.background=="solid"?0:personal.blur??28;
                personal.blurLevel=oldBlur>15?3:oldBlur>6?2:oldBlur>0||!opaque?1:0;
            }
            personal.appearanceVersion=AppearanceVersion;
        }
        personal.material=null;
        personal.tintOpacity=personal.blur=null;
        NormalizeBackground();
        appearanceTimer.Tick+=(_,_)=>FlushAppearance();
    }
    void SwitchTheme(int i){
        string next=ThemeKeys[i];
        if(next==personal.theme)return;
        pictureRevision++;
        personal.backgrounds[personal.theme]=new(personal.clearOpacity,personal.tintColor,personal.background,
            personal.imagePath,personal.opacity,personal.blurLevel);
        personal.theme=next;
        if(personal.backgrounds.Remove(next,out var saved)){
            (personal.clearOpacity,personal.tintColor,personal.background,personal.imagePath,personal.opacity,personal.blurLevel)=saved;
            NormalizeBackground();
        }
        UpdateAppearance();
        Render();
    }
    void NormalizeBackground(){
        if(!SceneKeys.Contains(personal.background))personal.background="aurora";
        personal.opacity=Math.Clamp(personal.opacity,0,100);
        personal.blurLevel=Math.Clamp(personal.blurLevel,0,3);
        personal.clearOpacity=Math.Clamp(personal.clearOpacity,0,100);
        personal.tintColor=ColorValid(personal.tintColor)?personal.tintColor.ToUpperInvariant():"";
        personal.imagePath??="";
        if(!LocalImage(personal.imagePath)){
            personal.imagePath="";
            if(personal.background=="image"){
                personal.background="aurora";
                result.Text="背景图片不可用，已切换为极光。";
            }
        }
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
            App.TraceEvent("appearance",$"theme={personal.theme} clearOpacity={personal.clearOpacity} scene={personal.background} opacity={personal.opacity} blurLevel={personal.blurLevel}");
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
        int revision=++pictureRevision;
        try{
            var picker=new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id);
            foreach(var ext in new[]{".jpg",".jpeg",".png",".bmp"})picker.FileTypeFilter.Add(ext);
            var selectedFile=await picker.PickSingleFileAsync();
            if(closing||revision!=pictureRevision||selectedFile==null)return;
            var path=selectedFile.Path;
            if(!LocalImage(path))throw new IOException("请选择不超过 32 MB 的本地图片。");
            using var stream=File.OpenRead(path);
            using var random=stream.AsRandomAccessStream();
            var decoder=await BitmapDecoder.CreateAsync(random);
            if(!ValidDimensions(decoder.PixelWidth,decoder.PixelHeight))
                throw new IOException("请选择长边不超过 16384 像素、总像素不超过 4800 万的图片。");
            if(closing||revision!=pictureRevision)return;
            personal.imagePath=path;
            personal.background="image";
            // An edited image can be picked again under its previous filename.
            // Selecting it must not change the user's transparency slider.
            current=null;
            UpdateAppearance();
            if(page==Appearance)Render();
        }catch(Exception ex){if(!closing&&revision==pictureRevision&&page==Appearance)result.Text="无法载入背景。"+ex.Message;}
        finally{choosingFile=false;}
    }
    static Grid AppearanceOptions(string[] names,int index,Action<int> changed,UIElement[]? samples=null,int transient=-1){
        var grid=new Grid{ColumnSpacing=6};
        var buttons=new List<Button>();
        var labels=new List<TextBlock>();
        void Select(int i){
            for(int j=0;j<buttons.Count;j++){
                bool selected=j==i;
                labels[j].Text=selected?"✓ "+names[j]:names[j];
                buttons[j].BorderThickness=new Thickness(selected?2:1);
                buttons[j].Padding=new Thickness(selected?4:5,selected?5:6,selected?4:5,selected?5:6);
                if(selected)buttons[j].BorderBrush=new SolidColorBrush(Windows.UI.Color.FromArgb(255,84,143,192));
                else buttons[j].ClearValue(Control.BorderBrushProperty);
                AutomationProperties.SetHelpText(buttons[j],j==i?"已选中":"切换到"+names[j]);
            }
        }
        for(int i=0;i<names.Length;i++){
            int n=i;
            grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            var b=Btn(names[i],()=>{if(n!=transient)Select(n);changed(n);});
            b.HorizontalAlignment=HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            var text=Text(names[i],14,true);labels.Add(text);
            text.HorizontalAlignment=HorizontalAlignment.Center;
            if(samples==null)b.Content=text;
            else{
                var preview=new Grid{Height=30};
                preview.Children.Add(samples[i]);
                var tile=Col(preview,text);
                tile.Spacing=5;
                b.Content=tile;
            }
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
        return new Border{Background=brush,CornerRadius=new CornerRadius(5)};
    }
    // Keep option labels aligned even when switching between different theme profiles.
    static Grid AppearanceLine(string title,string glyph,FrameworkElement content){
        var grid=new Grid{ColumnSpacing=12};
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(116)});
        grid.ColumnDefinitions.Add(new());
        var label=Row(Icon(glyph),Text(title,17,true));
        label.VerticalAlignment=VerticalAlignment.Center;
        grid.Children.Add(label);
        Grid.SetColumn(content,1);
        grid.Children.Add(content);
        return grid;
    }
    Action<bool,bool>? refreshBackground;
    partial void OnBackgroundAvailabilityChanged(bool highContrast,bool available){
        if(page==Appearance&&!closing)refreshBackground?.Invoke(highContrast,available);
    }
    Grid TintControls(){
        var swatch=new Border{Width=22,Height=22,CornerRadius=new CornerRadius(5),BorderThickness=new Thickness(1),
            BorderBrush=new SolidColorBrush(Windows.UI.Color.FromArgb(125,140,150,163))};
        var automatic=Btn("自动",()=>{personal.tintColor="";UpdateAppearance();});
        var custom=new Button{Content="自定义颜色…",CornerRadius=new CornerRadius(6)};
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
                ?Ink(custom.ActualTheme==ElementTheme.Dark?0x101621u:0xF5F8FFu)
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
        var details=Row(swatch,value);
        details.VerticalAlignment=VerticalAlignment.Center;
        return AppearanceLine("背景颜色","\uE7B3",Split(details,Row(automatic,custom)));
    }
    void AppearancePage(){
        area.Children.Add(GlassStatus);
        area.Children.Add(PageBar(AppearanceLine("界面主题","\uE790",
            AppearanceOptions(["跟随系统","浅色","深色"],Array.IndexOf(ThemeKeys,personal.theme),SwitchTheme))));
        var clear=MakeSlider("背景透明度",100-personal.clearOpacity,100,"%",v=>personal.clearOpacity=100-v);
        var settings=PageBar(TintControls(),clear);
        var imageName=Note("");
        imageName.TextWrapping=TextWrapping.NoWrap;
        imageName.TextTrimming=TextTrimming.CharacterEllipsis;
        var useImage=Btn("使用上次图片",()=>{
            if(!LocalImage(personal.imagePath)){ChooseImage();return;}
            pictureRevision++;
            personal.background="image";
            UpdateAppearance();Render();
        });
        var opacity=MakeSlider("图片透明度",100-personal.opacity,100,"%",v=>personal.opacity=100-v);
        var scenes=AppearanceOptions(["无","极光","冰川","晚霞","自定义"],Array.IndexOf(SceneKeys,personal.background),
            i=>{
                if(i==4){ChooseImage();return;}
                pictureRevision++;
                personal.background=SceneKeys[i];
                UpdateAppearance();
                OnBackgroundAvailabilityChanged(wasHigh,transparentAvailable);
            },[Sample(0x444E60,0x444E60),Sample(0x4FDCC3,0x455DC2),Sample(0xD3F6FF,0x7894B9),
               Sample(0xFFCA85,0xA34C92),Icon("\uE710")],transient:4);
        var picture=PageBar(Split(InlineSection("背景图片",imageName,"\uE91B"),useImage),scenes,opacity);
        var levels=AppearanceOptions(["关闭","轻度","中度","强烈"],personal.blurLevel,i=>{
            personal.blurLevel=i;
            UpdateAppearance();
        });
        var blur=PageBar(AppearanceLine("背景模糊","\uE81E",levels));
        ToolTipService.SetToolTip(blur,"同时模糊桌面和图片，透明度不变。");
        area.Children.Add(settings);
        area.Children.Add(picture);
        area.Children.Add(blur);
        static Visibility Show(bool on)=>on?Visibility.Visible:Visibility.Collapsed;
        void Sync(bool high,bool available){
            settings.Visibility=Show(!high);
            picture.Visibility=Show(!high);
            clear.Visibility=Show(available);
            blur.Visibility=Show(!high&&available);
            opacity.Visibility=Show(personal.background!="solid");
            useImage.Visibility=Show(personal.background!="image"&&personal.imagePath.Length>0);
            imageName.Text=personal.background=="image"?"已选图片 · "+Path.GetFileName(personal.imagePath):"本地 JPG、PNG 或 BMP，最大 32 MB";
            ToolTipService.SetToolTip(imageName,imageName.Text);
        }
        refreshBackground=Sync;
        settings.Unloaded+=(_,_)=>{if(refreshBackground==Sync)refreshBackground=null;};
        Sync(wasHigh,transparentAvailable);
    }
    const string AppearanceHint="外观自动保存。";
    Grid MakeSlider(string name,int value,int max,string suffix,Action<int> set){
        var label=Text(value+suffix,14,true);label.MinWidth=45;label.TextAlignment=TextAlignment.Right;
        var slider=new Slider{Minimum=0,Maximum=max,Value=value,StepFrequency=1,SmallChange=1,LargeChange=5};
        AutomationProperties.SetName(slider,name);
        slider.ValueChanged+=(_,e)=>{
            int v=(int)Math.Round(e.NewValue);
            label.Text=v+suffix;set(v);UpdateAppearance(true);
        };
        var title=Text(name);title.MinWidth=116;
        var g=new Grid{ColumnSpacing=12};
        g.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        g.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        g.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        Grid.SetColumn(slider,1);Grid.SetColumn(label,2);
        g.Children.Add(title);g.Children.Add(slider);g.Children.Add(label);
        return g;
    }
}
