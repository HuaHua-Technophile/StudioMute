using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Input;
using Microsoft.UI;
using Windows.System;
using Windows.UI.Core;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;

namespace StudioMute;

public partial class App : Application
{
    SettingsWindow? window;
    internal static void TraceEvent(string action, string result)
    {
        // Keep command diagnostics local. Never log the SSH target, shortcuts or payload.
        try {
            var path=Path.Combine(Path.GetTempPath(),"StudioMute-ui.log");
            var message=$"{DateTimeOffset.Now:O} pid={Environment.ProcessId} {action} {result}{Environment.NewLine}";
            if(new FileInfo(path) is {Exists:true, Length:>1048576})File.WriteAllText(path,message);
            else File.AppendAllText(path,message);
        } catch (Exception) { /* diagnostics must never interrupt the UI */ }
    }
    static void Log(Exception ex)=>TraceEvent("unhandled",ex.GetType().Name+" "+ex.HResult);
    [DllImport("shell32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string id);
    public App() {
        var portable = File.Exists(Path.Combine(AppContext.BaseDirectory,"portable.flag"));
        var hr = SetCurrentProcessExplicitAppUserModelID(portable ? "StudioMute.Portable.Settings" : "StudioMute.Desktop.Settings");
        if(hr<0) TraceEvent("AppUserModelID", $"HRESULT={hr:X8}");
        UnhandledException+=(_,e)=>Log(e.Exception);
        try { InitializeComponent(); } catch(Exception ex){Log(ex);throw;}
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try { window = new SettingsWindow(); } catch(Exception ex){Log(ex);throw;}
        window.Activate(); TraceEvent("UI","ready"); window.Closed+=(_,_)=>TraceEvent("UI","closed");
    }
}

sealed record Preferences(
    string host, int track, string label, string toggleKey, string muteKey, string liveKey,
    string screen, string position, string mode, string color, int opacity, int size, int x, int y)
{
    public static Preferences Initial => new("local",2,"AI 人声","Ctrl+Alt+F8","","","","top-left","muted","#B62942",90,22,20,20);
}

sealed class SettingsWindow : Window
{
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    static readonly string Config = File.Exists(Path.Combine(AppContext.BaseDirectory,"portable.flag")) ? Path.Combine(AppContext.BaseDirectory,"data","config.json") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"StudioMute","config.json");
    static readonly string[] Modes = ["muted","always","brief","off"];
    static readonly string[] Positions = ["top-left","top-center","top-right","center-left","center","center-right","bottom-left","bottom-center","bottom-right"];
    readonly ComboBox host = new(){Header="目标电脑 · 本机或 SSH 别名",IsEditable=true,MinWidth=228};
    readonly ComboBox screen = new(){Header="显示器",MinWidth=210};
    readonly ComboBox mode = new(){Header="显示时机",MinWidth=175,ItemsSource=new[]{"静音时常驻","始终显示","操作后短暂显示","关闭浮窗"}};
    readonly ComboBox position = new(){Header="屏幕位置",MinWidth=120,ItemsSource=new[]{"左上","顶部居中","右上","左侧居中","正中","右侧居中","左下","底部居中","右下"}};
    readonly ComboBox track = new(){Header="远程控制组内通道",MinWidth=145,ItemsSource=Enumerable.Range(1,8).Select(i=>$"通道 {i:00}").ToArray()};
    readonly TextBox label = new(){Header="浮窗名称",MaxLength=48,MinWidth=200};
    readonly TextBox color = new(){Header="静音背景色",MaxLength=7,Width=140};
    readonly NumberBox x = Number("水平边距",0,4096), y = Number("垂直边距",0,4096);
    readonly Slider size = new(){Header="字号",Minimum=12,Maximum=64,StepFrequency=1,Width=175};
    readonly Slider opacity = new(){Header="不透明度",Minimum=20,Maximum=100,StepFrequency=1,Width=175};
    readonly TextBox[] keys = [new(),new(),new()];
    readonly TextBlock result = Text("正在读取设备列表…",14);
    StackPanel footer=null!;
    readonly StackPanel shell = new(){Spacing=16,MaxWidth=920,Padding=new Thickness(28,24,28,20),HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly StackPanel area = new(){Spacing=12};
    readonly TextBlock target = Text("",13);
    readonly TextBlock state = Text("未检查",15,true);
    
    readonly NavigationView nav = new(){IsBackButtonVisible=NavigationViewBackButtonVisible.Collapsed,IsSettingsVisible=false,PaneDisplayMode=NavigationViewPaneDisplayMode.Auto,ExpandedModeThresholdWidth=820,OpenPaneLength=206,IsPaneToggleButtonVisible=true,AlwaysShowHeader=false};
    readonly List<FrameworkElement> pages = [];
    bool busy;
    string? loadError;
    static readonly JsonSerializerOptions json = new(){PropertyNameCaseInsensitive=true};
    static NumberBox Number(string title,int min,int max)=>new(){Header=title,Minimum=min,Maximum=max,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline,Width=142};
    static TextBlock Text(string t,int size=14,bool bold=false)=>new(){Text=t,FontSize=size,FontWeight=bold?Microsoft.UI.Text.FontWeights.SemiBold:Microsoft.UI.Text.FontWeights.Normal,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    static TextBlock Note(string t){var n=Text(t,13);n.Opacity=.75;return n;}
    static StackPanel Stack(bool horizontal,params UIElement[] items)
    {
        var panel=new StackPanel{Spacing=12,Orientation=horizontal?Orientation.Horizontal:Orientation.Vertical};
        foreach(var i in items)panel.Children.Add(i);
        return panel;
    }
    static StackPanel Row(params UIElement[] items)=>Stack(true,items);
    static StackPanel Col(params UIElement[] items)=>Stack(false,items);
    static Grid Split(UIElement left,FrameworkElement right)
    {
        var g=new Grid{ColumnSpacing=14};
        g.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        g.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        Grid.SetColumn(right,1);g.Children.Add(left);g.Children.Add(right);
        return g;
    }
    static Button Btn(string title,Action action,bool accent=false)
    {
        var b=new Button{Content=title,VerticalAlignment=VerticalAlignment.Bottom,CornerRadius=new CornerRadius(6)};
        if(accent)b.Style=(Style)Application.Current.Resources["AccentButtonStyle"];
        b.Click+=(_,_)=>action();return b;
    }
    static Border Card(string t,string glyph,params UIElement[] items)
    {
        var box=Col(Row(new FontIcon{Glyph=glyph,FontSize=17},Text(t,16,true)));
        foreach(var item in items)box.Children.Add(item);
        return new Border{Background=new SolidColorBrush(Windows.UI.Color.FromArgb(30,170,180,193)),BorderBrush=new SolidColorBrush(Windows.UI.Color.FromArgb(52,145,152,160)),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Padding=new Thickness(20,17,20,18),Child=box};
    }
    Button Command(string title,string cmd,bool accent=false)=>Btn(title,()=>_=Run(cmd),accent);
    void Page(string title,string glyph,FrameworkElement page)
    {
        nav.MenuItems.Add(new NavigationViewItem{Content=title,Icon=new FontIcon{Glyph=glyph},Tag=pages.Count});
        pages.Add(page);
    }
    public SettingsWindow()
    {
        Title="StudioMute"; AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory,"StudioMute.ico"));
        SystemBackdrop=new MicaBackdrop();
        var scale=GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))/96.0;
        var bounds=Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id,Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
        if(AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter op)op.PreferredMinimumWidth=(int)Math.Min(bounds.Width,740*scale);
        AppWindow.Resize(new((int)Math.Min(1080*scale,bounds.Width),(int)Math.Min(835*scale,bounds.Height)));
        nav.PaneHeader=Row(new Image{Width=25,Height=25,Source=new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory,"StudioMute.png")))},Text("StudioMute",18,true));
        Page("设备与音轨","\uE7F4",Col(
            Card("连接 Studio One","\uE968",
                 Row(host,Command("探测设备","probe",true),Btn("刷新列表",()=>_=Discover())),
                 Note("选择 local 控制本机，或输入已配置的 SSH 别名连接安装了 StudioMute 的电脑。")),
            Card("音轨绑定","\uE9D9",Row(track,label),
                 Note("请按混音器远程分组顺序选择通道，先保存并启用，再使用静音和恢复。名称仅用于显示。重排或切换工程后请重新核对。"),
                 Row(Command("切换静音","toggle",true),Command("静音","mute"),Command("恢复声音","live"))),
            Card("原生 MIDI 端口","\uE95E",Note("仅在机架电脑配置。管理员授权后会保存持久端口，并将 Windows MIDI 服务设为自动。退出或卸载本软件后仍保留。配置成功后，在 Studio One 添加 KORG nanoKONTROL 2，收发均选 StudioMute B。"),
                 Row(Command("配置持久端口","provision",true),Command("检查端口","setup")))));
        Page("全局快捷键","\uE765",Col(
            Card("键盘映射","\uE765",Note("点选输入框后按下组合键，清空即停用。重新录入已生效的按键前请先停止后台，以免触发切换。"),
                KeyRow(0,"切换静音"),KeyRow(1,"强制静音"),KeyRow(2,"恢复声音")),
            Card("按键说明","\uE946",Note("支持 Ctrl、Alt、Shift、Win 修饰键与字母、数字、小键盘数字、功能键等组合。F12 由系统保留。"),
                Note("保存后全局生效。单独绑定字母或数字会影响其他应用输入。强制静音和恢复需要机架返回可靠状态。"))));
        Page("状态浮窗","\uE8B9",Col(
            Card("显示策略","\uE7F4",Row(screen,mode),Row(position,x,y)),
            Card("浮窗外观","\uE790",Row(color,opacity,size),
                Note("使用 #RRGGBB 格式，例如 #B62942。预览不会改变音轨状态。"),Command("在所选屏幕预览","preview",true))));
        startupMode.SelectionChanged+=(_,_)=>StartupHint();
        StartupHint();
        Page("开机自启动","\uE7E8",Col(
            Card("本机启动设置","\uE770",startupStatus,Row(startupMode,startupRole),startupHint,
                Row(Btn("应用启动设置",()=>_=StartupSettings(true),true),Btn("重新读取",()=>_=StartupSettings(false)))),
            Card("双电脑配置","\uE977",Note("控制电脑选择「快捷键与浮窗」，需先在设备与音轨页保存配置。机架电脑无需启动本软件即可使用已配置的端口。"),
                 Note("默认关闭。此处只管理当前电脑，请在另一台电脑上单独设置。关闭自启不会停用 Windows MIDI 系统服务。"))));

        var heading=Text("设备与音轨",28,true);
        nav.SelectionChanged+=(sender,e)=>{
            if(e.SelectedItem is NavigationViewItem { Tag:int idx } item){
                if(idx==3)_=StartupSettings(false);if(footer!=null)footer.Visibility=idx==3?Visibility.Collapsed:Visibility.Visible;heading.Text=item.Content.ToString();area.Children.Clear();area.Children.Add(pages[idx]);}
        };
        nav.SelectedItem=nav.MenuItems[0];
        shell.MinWidth=580;
        shell.Children.Add(Split(heading,Row(state,Command("检查状态","status"))));
        shell.Children.Add(area);
        result.IsTextSelectionEnabled=true;
        footer=Col(target,new ScrollViewer{MaxHeight=95,Content=result},Split(Command("停止后台","stop"),Command("保存并启用","save",true)));
        footer.Padding=new Thickness(28,14,28,20);
        var grid=new Grid();
        grid.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
        grid.Children.Add(new ScrollViewer{Content=shell,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        Grid.SetRow(footer,1);grid.Children.Add(footer);
        nav.Content=grid;
        Content=nav;
        var cfg=Preferences.Initial;
        try{if(File.Exists(Config))cfg=JsonSerializer.Deserialize<Preferences>(File.ReadAllText(Config),json)??throw new FormatException();}
        catch(Exception ex){loadError="配置读取失败，请先备份并修复配置。"+ex.Message;}
        Apply(cfg);
        host.SelectionChanged+=(_,_)=>ResetStatus();
        host.TextSubmitted+=(_,e)=>{ e.Handled=true;host.Text=e.Text;ResetStatus(); };
        track.SelectionChanged+=(_,_)=>ResetStatus();
        nav.Loaded+=async (_,_)=>await Discover();
    }

    readonly ComboBox startupMode=new(){Header="启动方式",MinWidth=180,ItemsSource=new[]{"无","注册表","计划任务","服务"},SelectedIndex=0};
    readonly ComboBox startupRole=new(){Header="登录后执行",MinWidth=220,ItemsSource=new[]{"快捷键与浮窗","仅检查 MIDI 端口"},SelectedIndex=0};
    readonly TextBlock startupStatus=Text("正在读取本机启动设置…");
    readonly TextBlock startupHint=Note("");
    bool startupBusy;
    static readonly string[] StartupIds=["none","registry","task","service"];
    static async Task<int> StartupCall(string args){
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"StudioMute.Startup.exe"),args){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true};
        using var p=Process.Start(info)??throw new IOException("无法打开启动设置工具。");
        await p.WaitForExitAsync();
        if(p.ExitCode>15||p.ExitCode<0){
            var detail=await p.StandardError.ReadToEndAsync();
            throw new IOException("启动设置未完成，请检查权限后刷新。"+detail.Trim());
        }
        return p.ExitCode;
    }
    void StartupHint(){
        startupRole.IsEnabled=startupMode.SelectedIndex>0;
        startupHint.Text=startupMode.SelectedIndex switch {
            1=>"仅当前用户登录时启动，写入 Windows 注册表 Run 项。",
            2=>"在任务计划程序中创建当前用户的登录任务。",
            3=>"需要当前账户的管理员权限。服务在开机时加载，登录后在你的桌面会话中启动所选功能。",
            _=>"不自动启动。选择「无」并应用可移除本软件的启动项，当前会话继续运行。"};
    }
    async Task StartupSettings(bool apply){
        if(startupBusy)return;
        startupBusy=true;
        try{
            var mode=startupMode.SelectedIndex;
            var role=startupRole.SelectedIndex==1?"setup":"serve";
            if(apply){
                startupStatus.Text="正在应用本机启动设置…";
                await StartupCall($"set {StartupIds[mode]} {role}");
            }
            var actual=await StartupCall("get");
            var index=Array.IndexOf(new[]{0,1,2,4},actual&7);
            startupMode.SelectedIndex=Math.Max(0,index);
            startupRole.SelectedIndex=(actual&8)!=0||index==0&&!File.Exists(Config)&&File.Exists(Path.Combine(AppContext.BaseDirectory,"agent-only.flag"))?1:0;
            StartupHint();
            startupStatus.Text=index<0?"发现多个启动项，请选择一种方式并重新应用。":
                $"本机 {Environment.MachineName}  ·  当前启动方式  {startupMode.SelectedItem}"+(index==0?"":$"  ·  {startupRole.SelectedItem}");
        }catch(Exception ex){startupStatus.Text=ex.Message;}
        finally{startupBusy=false;}
    }

    void ResetStatus(){if(busy)return;state.Text="未检查";target.Text="当前编辑的设置尚未验证";result.Text="请重新检查目标通道。";}
    FrameworkElement KeyRow(int i,string name)
    {
        var field=keys[i];field.PlaceholderText="未设置";field.IsReadOnly=true;
        field.MinWidth=175;field.HorizontalAlignment=HorizontalAlignment.Stretch;
        field.PreviewKeyDown+=(_,e)=>{
            if(e.Key==VirtualKey.Tab)return;
            e.Handled=true;
            if(e.Key==VirtualKey.Escape){nav.Focus(FocusState.Programmatic);return;}
            int k=(int)e.Key;
            string? main=k switch{
                >=48 and <=57 or >=65 and <=90 => ((char)k).ToString(),
                >=96 and <=105 => "NumPad"+(k-96),
                >=112 and <=135 when k!=123 => "F"+(k-111),
                32=>"Space",19=>"Pause",45=>"Insert",36=>"Home",35=>"End",33=>"PageUp",34=>"PageDown",145=>"ScrollLock",_=>null};
            if(main==null){if(k==123)result.Text="F12 由系统保留。";return;}
            var combo=new List<string>();
            foreach(var (vk,s) in new[]{(VirtualKey.Control,"Ctrl"),(VirtualKey.Menu,"Alt"),(VirtualKey.Shift,"Shift"),(VirtualKey.LeftWindows,"Win"),(VirtualKey.RightWindows,"Win")})
                if(InputKeyboardSource.GetKeyStateForCurrentThread(vk).HasFlag(CoreVirtualKeyStates.Down)&&!combo.Contains(s))combo.Add(s);
            combo.Add(main);
            field.Text=string.Join("+",combo);
        };
        return Split(Text(name,14,true),Row(field,Btn("清空",()=>field.Text="")));
    }
    void Apply(Preferences c)
    {
        host.ItemsSource=new[]{c.host};host.SelectedIndex=0;host.Text=c.host;
        track.SelectedIndex=Math.Clamp(c.track-1,0,7);
        label.Text=c.label??"";
        keys[0].Text=c.toggleKey??"";keys[1].Text=c.muteKey??"";keys[2].Text=c.liveKey??"";
        screen.ItemsSource=new[]{string.IsNullOrEmpty(c.screen)?"主屏幕":c.screen};screen.SelectedIndex=0;
        position.SelectedIndex=Math.Max(0,Array.IndexOf(Positions,c.position));
        mode.SelectedIndex=Math.Max(0,Array.IndexOf(Modes,c.mode));
        color.Text=c.color??"#B62942";opacity.Value=c.opacity;size.Value=c.size;x.Value=c.x;y.Value=c.y;
    }
    Preferences Read()
    {
        string display=(string?)screen.SelectedItem??"主屏幕";
        return new(host.Text.Trim().Equals("local",StringComparison.OrdinalIgnoreCase)?"local":host.Text.Trim(),track.SelectedIndex+1,label.Text.Trim(),
          keys[0].Text,keys[1].Text,keys[2].Text,display=="主屏幕"?"":display,Positions[position.SelectedIndex],
          Modes[mode.SelectedIndex],color.Text.Trim(),(int)opacity.Value,(int)size.Value,(int)x.Value,(int)y.Value);
    }
    static async Task<JsonElement> Call(string cmd,Preferences cfg)
    {
        var exe=Path.Combine(AppContext.BaseDirectory,"studiomute-core.exe");
        if(!File.Exists(exe))throw new FileNotFoundException("设置目录中找不到 studiomute-core.exe。");
        var utf8=new UTF8Encoding(false);
        var info=new ProcessStartInfo(exe,cmd){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=AppContext.BaseDirectory,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardInputEncoding=utf8,StandardOutputEncoding=utf8,StandardErrorEncoding=utf8};
        App.TraceEvent(cmd,"start");var elapsed=Stopwatch.StartNew();
        using var p=Process.Start(info)??throw new InvalidOperationException("无法启动控制程序。");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=timeout.Token;
        var output=p.StandardOutput.ReadLineAsync(token);
        var stderr=p.StandardError.ReadToEndAsync(token);
        try{
            if(cmd is not ("hosts" or "screens" or "stop" or "setup"))await p.StandardInput.WriteLineAsync(JsonSerializer.Serialize(cfg));p.StandardInput.Close();
            await p.WaitForExitAsync(token);
            var stdout=(await output)?.Trim()??"";
            if(stdout.Length==0)throw new Exception((await stderr).Trim() is {Length:>0} msg?msg:"未收到控制程序反馈。");
            using var doc=JsonDocument.Parse(stdout);
            var root=doc.RootElement;
            if(!root.GetProperty("ok").GetBoolean())throw new Exception(root.TryGetProperty("error",out var er)?er.ToString():root.GetProperty("result").ToString());
            App.TraceEvent(cmd,$"ok elapsed_ms={elapsed.ElapsedMilliseconds}");
            return root.GetProperty("result").Clone();
        }catch(OperationCanceledException){
            App.TraceEvent(cmd,"timeout"); if(!p.HasExited)p.Kill(true);
            throw new TimeoutException("响应超时。请在机架上核对状态后再操作。");
        }catch(Exception ex){App.TraceEvent(cmd,$"failed {ex.GetType().Name} elapsed_ms={elapsed.ElapsedMilliseconds}");throw;
        }
    }
    async Task Discover()
    {
        if(busy)return;
        busy=true;nav.IsEnabled=false;
        try{
            var c=Read();
            state.Text="未检查";
            var hosts=(await Call("hosts",c)).Deserialize<string[]>()??[];
            var screens=(await Call("screens",c)).Deserialize<string[]>()??[];
            host.ItemsSource=hosts.Append("local").Append(c.host).Distinct().ToArray();host.SelectedItem=c.host;host.Text=c.host;
            screen.ItemsSource=new[]{"主屏幕"}.Concat(screens).Append(c.screen).Where(s=>s.Length>0).Distinct().ToArray();
            screen.SelectedItem=c.screen.Length==0?"主屏幕":c.screen;
            target.Text="StudioMute   /   "+c.host+"   ·   通道 "+c.track.ToString("00");
            result.Text=loadError??"已读取设备和屏幕。选择目标后点击「探测设备」。";
        }catch(Exception ex){result.Text=ex.Message;}
        finally{busy=false;nav.IsEnabled=true;}
    }
    async Task Run(string cmd)
    {
        if(busy)return;
        busy=true;nav.IsEnabled=false;
        try{
            var c=Read();
            if(cmd is "save" or "preview" && (!System.Text.RegularExpressions.Regex.IsMatch(c.color,@"^#[\da-fA-F]{6}$")||string.IsNullOrWhiteSpace(c.label)||c.x<0||c.y<0))throw new Exception("请检查浮窗名称、边距及背景色。");
            if(cmd=="save"&&loadError!=null)throw new Exception(loadError);
            if((cmd=="setup"||cmd=="provision")&&c.host!="local")throw new Exception("请在机架电脑上选择 local。");
            if(cmd=="provision"){
                var app = Path.Combine(AppContext.BaseDirectory,"studiomute-core.exe");
                using var proc=Process.Start(new ProcessStartInfo(app,"provision"){UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden})??throw new IOException("无法启动端口配置。");
                await proc.WaitForExitAsync();
                state.Text=proc.ExitCode switch{0=>"端口已就绪",10=>"端口已保存",_=>"配置未完成"};
                result.Text=proc.ExitCode switch{0=>"端口已持久化，Windows MIDI 服务已设为自动。",10=>"请重启 Windows 后再打开 Studio One。",_=>"请检查系统 MIDI 服务、同名端口和管理员权限。详情见 %TEMP%\\StudioMute-core.log。"};
                return;
            }
            target.Text="StudioMute   /   "+c.host+"   ·   通道 "+c.track.ToString("00");
            state.Text="正在处理";result.Text="正在等待控制程序反馈…";
            var response=(await Call(cmd,c)).ToString();
            state.Text=response switch{_ when cmd=="save"=>"后台已启动",_ when cmd=="stop"=>"后台已停止",_ when cmd=="preview"=>"正在预览",_ when cmd=="probe"=>"探测完成","MUTED"=>"上次确认 · 已静音","LIVE"=>"上次确认 · 已恢复","UNKNOWN"=>"未确认","READY"=>"端口就绪",_=>"未确认"};
            result.Text=response switch{"MUTED"=>$"{DateTime.Now:HH:mm:ss} 机架已确认通道静音。","LIVE"=>$"{DateTime.Now:HH:mm:ss} 机架已确认通道恢复。","READY"=>"端口已就绪，尚未确认静音状态。","UNKNOWN"=>"未确认当前状态，请核对机架。",_=>response};
        }catch(Exception ex){state.Text="未确认";result.Text=ex.Message;}
        finally{busy=false;nav.IsEnabled=true;}
    }
}








