using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.Imaging;

namespace StudioMute;

sealed partial class SettingsWindow
{
    static readonly string[] ThemeKeys=["default","light","dark"];
    const int AppearanceVersion=5;
    readonly DispatcherTimer appearanceTimer=new(){Interval=TimeSpan.FromMilliseconds(260)};
    StackPanel ruleActions=null!;
    bool appearancePending,choosingFile;
    int pictureRevision;
    void NormalizeAppearance(){
        if(personal.theme=="oled")personal.theme="dark";
        if(!ThemeKeys.Contains(personal.theme))personal.theme="default";
        personal.backgrounds=(personal.backgrounds??new()).Where(p=>ThemeKeys.Contains(p.Key)&&p.Value!=null)
            .ToDictionary(p=>p.Key,p=>p.Value.background is "solid" or "image"
                ?p.Value:p.Value with {background="solid",clearOpacity=UiSettings.DefaultClearOpacity,blurLevel=2});
        if(preferenceVersion!=null&&personal.appearanceVersion<AppearanceVersion){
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
        }
        personal.appearanceVersion=Math.Max(personal.appearanceVersion,AppearanceVersion);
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
            personal.imagePath,personal.opacity,personal.blurLevel,personal.imageBlur);
        personal.theme=next;
        if(personal.backgrounds.Remove(next,out var saved)){
            (personal.clearOpacity,personal.tintColor,personal.background,personal.imagePath,personal.opacity,personal.blurLevel,personal.imageBlur)=saved;
            NormalizeBackground();
        }
        UpdateAppearance();
        Render();
    }
    void NormalizeBackground(){
        if(personal.background is not ("solid" or "image")){
            personal.background="solid";
            personal.clearOpacity=UiSettings.DefaultClearOpacity;
            personal.blurLevel=2;
        }
        personal.opacity=Math.Clamp(personal.opacity,0,100);
        personal.imageBlur=Math.Clamp(personal.imageBlur,0,MaxImageBlur);
        personal.blurLevel=Math.Clamp(personal.blurLevel,0,3);
        personal.clearOpacity=Math.Clamp(personal.clearOpacity,0,100);
        personal.tintColor=ColorValid(personal.tintColor)?personal.tintColor.ToUpperInvariant():"";
        personal.imagePath??="";
        if(!LocalImage(personal.imagePath)){
            personal.imagePath="";
            if(personal.background=="image"){
                personal.background="solid";
                personal.clearOpacity=UiSettings.DefaultClearOpacity;
                personal.blurLevel=2;
                result.Text="背景图片不可用，已恢复桌面透视。";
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
        }catch(Exception ex){App.TraceEvent("picture",ex.GetType().Name);if(!closing&&revision==pictureRevision&&page==Appearance)result.Text="无法载入背景。请选择 32 MB 以内、总像素不超过 4800 万的本地图片。";}
        finally{choosingFile=false;}
    }
    static Grid AppearanceOptions(string[] names,int index,Action<int> changed,int transient=-1,string[]? glyphs=null){
        var grid=new Grid{ColumnSpacing=6};
        var buttons=new List<Button>();
        var indicators=new List<FontIcon>();
        void Select(int i){
            for(int j=0;j<buttons.Count;j++){
                bool selected=j==i;
                indicators[j].Glyph=selected?"\uE73E":glyphs?[j]??"\uEA3A";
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
            b.HorizontalContentAlignment=HorizontalAlignment.Center;
            var indicator=Icon("",14);
            indicator.Width=18;
            indicators.Add(indicator);
            b.Content=Row(indicator,Text(names[i],14,true));
            AutomationProperties.SetName(b,names[i]);
            Grid.SetColumn(b,i);grid.Children.Add(b);buttons.Add(b);
        }
        Select(index);return grid;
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
            swatch.Background=new SolidColorBrush(s.Length==0
                ?Ink(custom.ActualTheme==ElementTheme.Dark?0x101621u:0xF5F8FFu)
                :Ink(Convert.ToUInt32(s[1..],16)));
            AutomationProperties.SetName(swatch,s.Length==0?"当前主题背景颜色":s);
        }
        automatic.Click+=(_,_)=>Refresh();
        custom.ActualThemeChanged+=(_,_)=>Refresh();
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
        return AppearanceLine("背景颜色","\uE7B3",DetailActions(details,Row(automatic,custom),300));
    }
    void AppearancePage(){
        area.Children.Add(GlassStatus);
        var theme=AppearanceLine("界面主题","\uE790",
            AppearanceOptions(["跟随系统","浅色","深色"],Array.IndexOf(ThemeKeys,personal.theme),SwitchTheme,
                glyphs:["\uE770","\uE706","\uE708"]));
        bool imageMode=personal.background=="image";
        var modes=AppearanceOptions(["桌面透视","自定义图片"],imageMode?1:0,i=>{
            if((i==1)==imageMode)return;
            if(i==1&&!LocalImage(personal.imagePath)){ChooseImage();return;}
            pictureRevision++;
            personal.background=i==1?"image":"solid";
            UpdateAppearance();
            Render();
        },transient:1,glyphs:["\uE7F4","\uE91B"]);
        var imageName=Note(Path.GetFileName(personal.imagePath));
        imageName.TextWrapping=TextWrapping.NoWrap;
        imageName.TextTrimming=TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(imageName,imageName.Text);
        var replace=ActionLabel(Btn("更换图片",ChooseImage),"\uE8B5");
        ToolTipService.SetToolTip(replace,"选择本地 JPG、PNG 或 BMP 图片，最大 32 MB。");
        var forget=ActionLabel(Btn("清除图片",()=>{
            pictureRevision++;
            personal.imagePath="";
            personal.background="solid";
            UpdateAppearance();
            Render();
        }),"\uE74D");
        ToolTipService.SetToolTip(forget,"清除当前主题的图片设置，保留原文件。");
        var file=DetailActions(imageName,Row(replace,forget));
        file.Visibility=personal.imagePath.Length>0?Visibility.Visible:Visibility.Collapsed;
        var mode=Col(AppearanceLine("窗口背景","\uE91B",modes),file);
        var clear=MakeSlider("背景透明度",100-personal.clearOpacity,100,"%",v=>personal.clearOpacity=100-v);
        var opacity=MakeSlider("图片透明度",100-personal.opacity,100,"%",v=>personal.opacity=100-v);
        ToolTipService.SetToolTip(opacity,"调高图片透明度可露出背景色，不会透出其他窗口。");
        var levels=AppearanceOptions(["关闭","轻度","中度","强烈"],personal.blurLevel,i=>{
            personal.blurLevel=i;
            UpdateAppearance();
        });
        var blur=AppearanceLine("背景模糊","\uE81E",levels);
        ToolTipService.SetToolTip(blur,"模糊窗口后方的桌面和程序，保持背景透明度不变。");
        var imageBlur=MakeSlider("图片模糊",personal.imageBlur,MaxImageBlur,"",v=>personal.imageBlur=v);
        ToolTipService.SetToolTip(imageBlur,"0 保留原图清晰度。仅模糊图片，不改变图片透明度。");
        var settings=PageBar(TintControls(),clear,blur,opacity,imageBlur);
        area.Children.Add(PageBar(theme,mode));
        area.Children.Add(settings);
        static Visibility Show(bool on)=>on?Visibility.Visible:Visibility.Collapsed;
        void Sync(bool high,bool available){
            mode.Visibility=settings.Visibility=Show(!high);
            clear.Visibility=blur.Visibility=Show(!imageMode&&available);
            opacity.Visibility=imageBlur.Visibility=Show(imageMode);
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
