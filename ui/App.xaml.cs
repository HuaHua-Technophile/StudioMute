using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Input;
using Microsoft.UI;
using Windows.System;
using Windows.UI.Core;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    internal static void Log(Exception ex,string stage="unhandled"){
        if(stage=="unhandled")CaptureCrash(ex);
        // Record code locations without exception messages, file names or user data.
        var frames=new StackTrace(ex,false).GetFrames().Take(12).Select(f=>f.GetMethod())
            .Select(m=>m?.DeclaringType?.Name+"."+m?.Name);
        TraceEvent(stage,ex.GetType().Name+" "+ex.HResult+" "+string.Join(" > ",frames));
    }
    static void CaptureCrash(Exception? error){
        try{ErrorDelivery.Record(SettingsWindow.Folder,ErrorDelivery.Category(error));}
        catch(Exception){/* Startup may already be failing. */}
    }
    [DllImport("shell32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string id);
    public App() {
        var portable = File.Exists(Path.Combine(AppContext.BaseDirectory,"portable.flag"));
        var hr = SetCurrentProcessExplicitAppUserModelID(portable ? "StudioMute.Portable.Settings" : "StudioMute.Desktop.Settings");
        if(hr<0) TraceEvent("AppUserModelID", $"HRESULT={hr:X8}");
        UnhandledException+=(_,e)=>Log(e.Exception);
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>CaptureCrash(e.ExceptionObject as Exception);
        try { InitializeComponent(); } catch(Exception ex){Log(ex);throw;}
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try {
            var gate=SettingsWindow.ClaimEditor(Environment.GetCommandLineArgs().Skip(1).Contains("--feedback"));
            if(gate==null){Exit();return;}
            window=new SettingsWindow();
            window.PublishEditor(gate);
        } catch(Exception ex){Log(ex);throw;}
        window.Activate(); TraceEvent("UI","ready"); window.Closed+=(_,_)=>TraceEvent("UI","closed");
    }
}


sealed record BackgroundSettings(int clearOpacity,string tintColor,string background,string imagePath,int opacity,int blurLevel);

sealed class UiSettings
{
    public string[] hosts {get;set;}=[];
    public string theme {get;set;}="default";
    public Dictionary<string,BackgroundSettings> backgrounds {get;set;}=new();
    // Read legacy properties once. They are not emitted after normalization.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? material {get;set;}
    public int clearOpacity {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? tintOpacity {get;set;}
    public string tintColor {get;set;}="";
    public string background {get;set;}="aurora";
    public string imagePath {get;set;}="";
    public int opacity {get;set;}=65;
    public int blurLevel {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? blur {get;set;}
    // Accept the obsolete 0.7.0 flag during strict deserialization only.
    [System.Text.Json.Serialization.JsonPropertyName("preciseFrost")]
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyFrost { get => null; set { } }
    public int appearanceVersion {get;set;}
}
sealed record Track(int index,string id,string name,string input,string output,bool muted);
sealed record Snapshot(string song,Track[] tracks,string note,bool verified,int bankSize);

sealed partial class SettingsWindow : Window
{
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    static readonly bool Portable=File.Exists(Path.Combine(AppContext.BaseDirectory,"portable.flag"));
    internal static readonly string Folder=Portable?Path.Combine(AppContext.BaseDirectory,"data"):Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"StudioMute");
    static readonly string Config=Path.Combine(Folder,"config.json");
    static readonly string Personal=Path.Combine(Folder,"preferences.json");
    static readonly JsonSerializerOptions json=new(){PropertyNameCaseInsensitive=true};
    const string LocalKey="local";
    static string HostName(string host)=>host.Equals(LocalKey,StringComparison.OrdinalIgnoreCase)?"本机":host;
    static string Canonical(string host)=>host.Trim()=="本机"||host.Trim().Equals(LocalKey,StringComparison.OrdinalIgnoreCase)?LocalKey:host.Trim();
    static string Channels(Rule r)=>"通道 "+string.Join("、",r.tracks.Prepend(r.track).Select(t=>t.ToString("00")));
    // Shared dimensions are in effective pixels. Let WinUI measure the viewport at the current DPI.
    const double PageWidth=1140,PageInset=16,SectionGap=12,ControlGap=8;
    readonly StackPanel shell=new(){Spacing=SectionGap,MaxWidth=PageWidth,Padding=new Thickness(PageInset,14,PageInset,16)};
    readonly StackPanel area=new(){Spacing=SectionGap};
    readonly TextBlock heading=Text("控制面板",24,true);
    readonly ProgressBar progress=new(){IsIndeterminate=true,Visibility=Visibility.Collapsed,Height=3,VerticalAlignment=VerticalAlignment.Top};
    readonly Button revert,save;
    readonly TextBlock summary=Note("");
    readonly TextBlock result=Text("",13);
    readonly TextBlock resident=Text("检测后台…",13,true);
    readonly TextBlock saveState=Note("配置已加载");
    readonly ScrollViewer scroll=new(){HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
        HorizontalScrollMode=ScrollMode.Disabled,HorizontalContentAlignment=HorizontalAlignment.Stretch};
    readonly NavigationView nav=new(){IsBackButtonVisible=NavigationViewBackButtonVisible.Collapsed,IsSettingsVisible=false,PaneDisplayMode=NavigationViewPaneDisplayMode.Auto,ExpandedModeThresholdWidth=850,OpenPaneLength=202,AlwaysShowHeader=false};
    readonly List<Rule> all=[];
    readonly List<Action> refreshers=[];
    readonly Dictionary<string,string> deviceInfo=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,Snapshot> projects=new(StringComparer.OrdinalIgnoreCase);
    readonly DispatcherTimer poll=new(){Interval=TimeSpan.FromSeconds(2)};
    readonly DispatcherTimer recheckEdits=new(){Interval=TimeSpan.FromMilliseconds(350)};
    readonly StateReader stateReader=new();
    bool pollReady;
    [DllImport("user32.dll",EntryPoint="IsIconic")] static extern bool WindowMinimized(nint window);
    string[] screens=[],aliases=[],nearby=[],states=[];
    string? loadError;
    int selected,page,epoch;
    bool dirty,busy,collecting,closing,advertise,started;
    Rule ActiveRule=>all[selected];
    UiSettings personal=new();
    string? configVersion,preferenceVersion,preferenceError;
    const int MaxJsonBytes=256*1024;
    static readonly JsonSerializerOptions fileJson=new(){
        UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false
    };
    // Match the core's byte limit. Permit atomic file replacement by a running overlay.
    static string? ReadJson(string path){
        try{
            using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if(f.Length>MaxJsonBytes)throw new IOException("设置文件超过 256 KB。");
            var bytes=new byte[checked((int)f.Length)];
            f.ReadExactly(bytes);
            var start=bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)?3:0;
            return new UTF8Encoding(false,true).GetString(bytes,start,bytes.Length-start);
        }catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
    }
    static Rule[] ParseRules(string text){
        var root=JsonSerializer.Deserialize<Rule>(text,fileJson)??throw new FormatException("规则为空。");
        if(root.rules==null||root.rules.Length>=32||root.rules.Any(r=>r?.rules?.Length!=0))
            throw new FormatException("规则数超限或配置中出现空值或嵌套规则。");
        var rows=root.rules.Prepend(root).ToArray();
        root.rules=[];
        var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var r in rows){
            if(r.id==null||!ids.Add(r.id)||string.IsNullOrWhiteSpace(r.host)||r.label==null||
               r.track is <1 or >8||r.tracks==null||r.tracks.Any(t=>t is <1 or >8)||
               r.tracks.Prepend(r.track).Distinct().Count()!=r.tracks.Length+1||
               r.Keys().Any(k=>k==null)||r.apps==null||r.song==null||r.trackId==null||r.screen==null||
               !Positions.Contains(r.position)||!Styles.Contains(r.style)||!Modes.Contains(r.mode)||
               r.group is not ("all" or "exclusive")||r.group=="exclusive"&&r.tracks.Length==0||
               (r.trackId.Length==0)!=(r.song.Length==0)||r.trackId.Length>0&&r.tracks.Length>0)
                throw new FormatException("规则字段、通道或标识无效。");
            ValidateVisuals(r);
            r.host=Canonical(r.host);
        }
        return rows;
    }
    // A resident can write updated positions independently while the editor is open.
    // Merge drag-only changes; never silently overwrite an edit from another window.
    void SyncPositions(){
        var current=ReadJson(Config);
        if(current==configVersion)return;
        if(current==null||configVersion==null)throw new IOException("配置已在其他窗口更改，请重新打开设置。");
        var before=ParseRules(configVersion);
        var after=ParseRules(current);
        Rule.MergePositions(before,after,all);
        configVersion=current;
        if(page==Overlay)Render();
    }
    string device=LocalKey;
    StackPanel footer=null!;
    const int Desk=0,Overlay=1,Appearance=2,Logs=3,About=4;
    static readonly (string title,string glyph,string subtitle)[] Pages=[
        ("控制面板","\uE80F","静音状态以机架反馈为准。"),
        ("状态浮窗","\uE8B9","设置样式、位置和显示时机。"),
        ("外观设置","\uE771","主题同步到托盘，背景仅用于设置窗口。"),
        ("反馈与日志","\uE939","发送前可预览报告内容。"),
        ("关于","\uE946","Studio One 混音器快捷控制工具")];

    public SettingsWindow(){
        Title="StudioMute";AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory,"StudioMute.ico"));

        var scale=GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))/96.0;
        var bounds=Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id,Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
        if(AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter op){
            op.PreferredMinimumWidth=(int)Math.Min(bounds.Width,760*scale);
            op.PreferredMinimumHeight=(int)Math.Min(bounds.Height,545*scale);
        }
        AppWindow.Resize(new((int)Math.Min(1120*scale,bounds.Width),(int)Math.Min(836*scale,bounds.Height)));
        ReadSettings();
        NormalizeAppearance();
        InitPreview();
        nav.PaneHeader=Row(new Image{Width=27,Height=27,Source=new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory,"StudioMute.png")))},Text("StudioMute",18,true));
        foreach(var (title,glyph,_) in Pages)nav.MenuItems.Add(new NavigationViewItem{Content=title,Icon=Icon(glyph),Tag=nav.MenuItems.Count});
        startupMode.SelectionChanged+=(_,_)=>StartupHint();
        startupRole.SelectionChanged+=(_,_)=>StartupHint();
        StartupHint();
        var titles=new Grid{ColumnSpacing=SectionGap,RowSpacing=3,VerticalAlignment=VerticalAlignment.Center};
        titles.RowDefinitions.Add(new(){Height=GridLength.Auto});
        titles.RowDefinitions.Add(new(){Height=GridLength.Auto});
        titles.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        titles.ColumnDefinitions.Add(new());
        Grid.SetColumn(summary,1);
        titles.Children.Add(heading);
        titles.Children.Add(summary);
        var badges=Col(resident,saveState);
        badges.Spacing=3;
        badges.VerticalAlignment=VerticalAlignment.Center;
        resident.TextAlignment=saveState.TextAlignment=TextAlignment.Right;
        badges.HorizontalAlignment=HorizontalAlignment.Right;
        var header=GlassCard(Split(titles,badges));
        bool? stacked=null;
        header.SizeChanged+=(_,args)=>{
            bool narrow=args.NewSize.Width<710;
            if(stacked==narrow)return;
            stacked=narrow;
            Grid.SetColumn(summary,narrow?0:1);
            Grid.SetRow(summary,narrow?1:0);
            Grid.SetColumnSpan(summary,narrow?2:1);
        };
        shell.Children.Add(header);
        shell.Children.Add(area);scroll.Content=shell;
        result.IsTextSelectionEnabled=true;
        AutomationProperties.SetLiveSetting(result,Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        save=Btn("保存更改",PrimaryAction,true);
        revert=Btn("撤销更改",RevertRules);
        ToolTipService.SetToolTip(revert,"重新读取已保存的规则，不影响外观和启动设置");
        ruleActions=Row(revert,save);
        var statusLine=Split(new ScrollViewer{MaxHeight=74,Content=result,VerticalAlignment=VerticalAlignment.Center},ruleActions);
        statusLine.MaxWidth=PageWidth;
        statusLine.Padding=new Thickness(PageInset,9,PageInset,9);
        footer=Col(statusLine);
        var grid=new Grid();
        grid.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
        grid.Children.Add(scroll);Grid.SetRow(footer,1);grid.Children.Add(footer);
        grid.Children.Add(progress);
        nav.Content=grid;Content=BuildGlass(nav);
        nav.SelectionChanged+=(_,args)=>{
            if(args.SelectedItem is NavigationViewItem {Tag:int index}){
                if(index is Desk or Overlay)
                    result.Text=loadError??(dirty?"修改尚未生效。按 Ctrl+S 保存全部规则。":
                        needsReload?"规则已更改，请重新读取。":
                        index==Desk?"关闭设置后，后台仍会运行。":
                        configVersion==null?"浮窗可先预览，绑定并启用规则后生效。":
                        "切换规则不会改变机架的静音状态。");
                if(page==Overlay && index!=Overlay)EndPreview();
                page=index;Render();scroll.ChangeView(null,0,null,true);
            }
        };
        nav.KeyDown+=(_,e)=>{
            if(e.Handled||busy||closing||confirming||e.Key!=VirtualKey.S||!dirty||
               page is not (Desk or Overlay))return;
            static bool Down(VirtualKey key)=>(InputKeyboardSource.GetKeyStateForCurrentThread(key)&CoreVirtualKeyStates.Down)!=0;
            if(Down(VirtualKey.Control)&&!Down(VirtualKey.Menu)&&!Down(VirtualKey.Shift)){
                e.Handled=true;
                _=Run("save");
            }
        };
        nav.SelectedItem=nav.MenuItems[Environment.GetCommandLineArgs().Skip(1).Contains("--feedback")?Logs:Desk];
        recheckEdits.Tick+=(_,_)=>{
            recheckEdits.Stop();
            if(!closing&&!busy&&!confirming&&AcceptRestoredEdits())_=RefreshStates(false);
        };
        AppWindow.Closing+=(sender,e)=>{
            if(sendingFeedback){e.Cancel=true;result.Text="正在发送反馈，请稍候。";return;}
            if(savingFeedback){e.Cancel=true;result.Text="请等待反馈文件保存完成。";return;}
            if(closing||allowClose)return;
            ReceiveDrag();
            if(!confirming&&!busy)AcceptRestoredEdits();
            // A debounced slider change may not yet be on disk. Surface a
            // failed save before Closed, while cancellation is still possible.
            if(appearancePending&&!confirming)FlushAppearance();
            if(!appearancePending&&!dirty&&!HasFeedbackDraft)return;
            e.Cancel=true;
            if(!confirming&&!busy) _=ConfirmClose();
        };
        poll.Tick+=async (_,_)=>{
            if(!closing&&stateReader.PollDue&&Visible&&!WindowMinimized(WinRT.Interop.WindowNative.GetWindowHandle(this)))
                await RefreshStates(false);
        };
        VisibilityChanged+=(sender,e)=>{
            if(closing||!pollReady)return;
            UpdatePolling();
            if(e.Visible&&poll.IsEnabled)_=RefreshStates(false);
        };
        Activated+=(_,args)=>{
            // A first-run window has no poller. Another editor may have created
            // the first config in the meantime. Offer to load it, never apply it.
            if(args.WindowActivationState==WindowActivationState.Deactivated||!pollReady||
               closing||busy||dirty||loadError!=null||configVersion!=null)return;
            var exists=File.Exists(Config);
            if(needsReload!=exists){
                needsReload=exists;
                UpdateRuleActions();
                if(page is Desk or Overlay)
                    result.Text=needsReload?"其他窗口已保存规则，可直接重新读取。":"尚未保存规则。";
            }
        };
        var launch=EnsureListener();
        nav.Loaded+=async (_,_)=>{
            if(started)return;started=true;
            await Discover(false);
            await launch;
            if(closing)return;
            await RefreshStates();
            _=InspectLocal();
            pollReady=true;
            UpdatePolling();
            SubmitPendingErrors();
        };
        Closed+=(_,_)=>{closing=true;EndPreview();reportLifetime.Cancel();appearanceTimer.Stop();poll.Stop();recheckEdits.Stop();stateReader.Dispose();};
    }
    void UpdatePolling(){
        bool active=pollReady&&!closing&&Visible&&configVersion!=null&&!dirty&&loadError==null;
        if(active&&!poll.IsEnabled)poll.Start();
        else if(!active&&poll.IsEnabled)poll.Stop();
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern bool SetPropW(nint h,string name,nint value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern nint RemovePropW(nint h,string name);
    const string Recording="StudioMute.Recording.v1";
    async Task EnsureListener(){
        try{
            var status=(await Call("ensure",ActiveRule)).GetString();
            if(closing)return;
            resident.Text=loadError!=null?"未加载规则":status=="RUNNING"?"后台已连接":"后台待命";
            if(loadError==null && !dirty && page==Desk)
                result.Text=status=="IDLE"&&configVersion!=null?"后台待命。检查快捷键后可重新应用规则。":
                    configVersion==null?"输入地址后按 Enter 连接。":"关闭窗口后后台继续运行。完全退出请右键托盘图标。";
        }catch(Exception ex){
            if(!closing){resident.Text="后台未连接";result.Text="后台启动失败。"+ex.Message;}
        }
    }
    async Task InspectLocal(){
        string info;
        try{info=(await Call("probe",new Rule{host=LocalKey})).ToString();}
        catch(Exception ex){info=ex.Message;}
        if(closing||!deviceInfo.TryAdd(LocalKey,info))return;
        if(!busy&&page==Desk&&targetChosen&&device==LocalKey&&draftHost.Length==0&&
           setupDevice?.IsSuggestionListOpen!=true)Render();
    }
    // Reuse the only bound host without opening a new SSH session.
    bool SingleBoundHost()=>configVersion!=null&&loadError==null&&!IsStarter&&
        all.All(r=>r.host.Equals(ActiveRule.host,StringComparison.OrdinalIgnoreCase));
    void ReadSettings(){
        try{
            configVersion=ReadJson(Config);
            Rule[] list=configVersion!=null?ParseRules(configVersion):[new(){enabled=false}];
            advertise=list[0].advertise;list[0].advertise=false;
            all.AddRange(list);
            // Saving discovery alone also writes a disabled placeholder. Its channel was never confirmed.
            foreach(var r in all)
                if(r.enabled && r.trackId.Length==0) confirmedTargets.Add(r);
            if(configVersion==null)saveState.Text="尚无规则";
        }catch(Exception ex){
            all.Clear();all.Add(new(){enabled=false});
            loadError="配置读取失败，请先备份并修复配置。"+ex.Message;
            saveState.Text="配置无效";resident.Text="控制已停用";
        }
        try{
            preferenceVersion=ReadJson(Personal);
            if(preferenceVersion!=null)
                personal=JsonSerializer.Deserialize<UiSettings>(preferenceVersion,fileJson)??throw new FormatException();
        }catch(Exception){
            preferenceError="偏好文件读取失败。请备份并修复 preferences.json 后重新打开设置。";
            personal=new();
        }
        personal.hosts=(personal.hosts??[]).Where(s=>!string.IsNullOrWhiteSpace(s)).Select(Canonical).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        result.Text=loadError??preferenceError??"选择规则后可编辑音轨、快捷键与浮窗。";
        device=ActiveRule.host;targetChosen=SingleBoundHost();
    }

    bool StoreUi(){
        string? tmp=null;
        try{
            if(preferenceError!=null)throw new IOException(preferenceError);
            var text=JsonSerializer.Serialize(personal);
            var bytes=Encoding.UTF8.GetBytes(text);
            if(bytes.Length>MaxJsonBytes)throw new IOException("偏好文件超过 256 KB。");
            Directory.CreateDirectory(Folder);
            var candidate=Path.Combine(Folder,$".preferences-{Guid.NewGuid():N}.tmp");
            using(var f=new FileStream(candidate,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                tmp=candidate;
                f.Write(bytes);
            }
            // A second editor can update devices while the appearance timer is pending.
            var identity=Encoding.UTF8.GetBytes(Path.GetFullPath(Personal).ToUpperInvariant());
            var key=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(identity));
            using var gate=new Mutex(false,@"Global\StudioMute.Preferences."+key);
            try{
                if(!gate.WaitOne(0))throw new IOException("另一个窗口正在保存偏好，请稍后重试。");
            }catch(AbandonedMutexException){/* This thread now owns the mutex. */}
            try{
                if(preferenceVersion!=ReadJson(Personal))
                    throw new IOException("设备或外观已在其他窗口更改，请重新打开设置。");
                File.Move(tmp,Personal,true);
                preferenceVersion=text;
            }finally{gate.ReleaseMutex();}
            return true;
        }catch(Exception ex){App.TraceEvent("preferences",ex.GetType().Name);result.Text="保存偏好失败。"+ex.Message;return false;}
        finally{try{if(tmp!=null)File.Delete(tmp);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    void Mark(){
        if(closing||loadError!=null)return;
        QueuePreviewUpdate();
        ClearRuleGuidance();
        recheckEdits.Stop();
        recheckEdits.Start();
        if(!dirty){
            epoch++;states=[];resident.Text="正在编辑";dirty=true;
            saveState.Text="规则未保存";UpdateRuleActions();
        }
        result.Text=loadError??"修改尚未生效。按 Ctrl+S 保存全部规则。";RefreshBadges();
    }
    // Compare the in-memory edit with the version actually opened, not a
    // newer file written by another window. Never commit or enable on undo.
    bool AcceptRestoredEdits(){
        if(!dirty||loadError!=null)return false;
        var prior=configVersion==null?[new Rule{enabled=false}]:ParseRules(configVersion);
        if(prior.Length!=all.Count||prior[0].advertise!=advertise)return false;
        prior[0].advertise=false;
        if(JsonSerializer.Serialize(prior)!=JsonSerializer.Serialize(all))return false;
        dirty=false;
        recheckEdits.Stop();
        saveState.Text=configVersion==null?"尚无规则":"已保存";
        resident.Text=configVersion==null?"尚未配置":"正在读取状态";
        if(page is Desk or Overlay)result.Text="已恢复原值，无需保存。";
        UpdateRuleActions();
        RefreshBadges();
        return true;
    }
    void RefreshBadges(){foreach(var update in refreshers)update();}
    void UpdateRuleActions(){
        UpdatePolling();
        StartupHint();
        var (title,hint)=PrimaryLabel();
        save.Content=title;
        save.IsEnabled=loadError==null||!dirty;
        ToolTipService.SetToolTip(save,hint);
        revert.Visibility=dirty?Visibility.Visible:Visibility.Collapsed;
        ruleActions.Visibility=(page is Desk or Overlay) && NextStep()!=PrimaryStep.None
            ?Visibility.Visible:Visibility.Collapsed;
    }
    void Go(int index){if(index==page)Render();else nav.SelectedItem=nav.MenuItems[index];}
    long shortcutView;
    void Render(){
        shortcutView++;
        if(page!=Desk)shortcutRule=null;
        if(closing)return;
        if(previewRule!=null&&(page!=Overlay||previewRule!=ActiveRule))EndPreview();
        area.Children.Clear();refreshers.Clear();
        UpdateRuleActions();
        if(page==About)result.Text="关闭设置后，后台仍会运行。要完全退出，请右键单击托盘图标。";
        if(page==Appearance && !appearancePending)result.Text=preferenceError??AppearanceHint;
        else if(page!=Appearance && result.Text==AppearanceHint)result.Text=loadError??"选择规则后可编辑音轨、快捷键与浮窗。";
        heading.Text=Pages[page].title;summary.Text=page==Desk&&IsStarter&&!targetChosen?"选择机架电脑后，自动读取 Studio One 工程。":Pages[page].subtitle;
        if(loadError!=null&&page is Desk or Overlay){
            // Never expose the fallback Rule as an editable target. Keep
            // diagnostics and the option to turn off login startup accessible.
            area.Children.Add(Card("未加载规则","\uE7BA",
                Text(loadError),Note("请先备份并修复配置文件，再点击「重新读取规则」。"),
                Btn("查看反馈与日志",()=>Go(Logs))));
            if(page==Desk)AddStartupCard();
            return;
        }
        if(page==Overlay)area.Children.Add(RuleSelector());
        switch(page){
            case Desk:Dashboard();break;
            case Overlay:OverlayPage();break;
            case Appearance:AppearancePage();break;
            case Logs:LogPage();break;
            case About:AboutPage();break;
        }
        RefreshBadges();
    }
    static TextBlock Text(string t,int size=14,bool bold=false)=>new(){Text=t,FontSize=size,FontWeight=bold?Microsoft.UI.Text.FontWeights.SemiBold:Microsoft.UI.Text.FontWeights.Normal,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    static TextBlock Note(string t){var n=Text(t,13);n.Opacity=.75;return n;}
    static StackPanel Stack(bool horizontal,params UIElement[] items)
    {
        var panel=new StackPanel{Spacing=horizontal?ControlGap:10,Orientation=horizontal?Orientation.Horizontal:Orientation.Vertical};
        foreach(var i in items)panel.Children.Add(i);
        return panel;
    }
    static StackPanel Row(params UIElement[] items)=>Stack(true,items);
    static StackPanel Col(params UIElement[] items)=>Stack(false,items);
    static Grid Split(UIElement left,FrameworkElement right)
    {
        var g=new Grid{ColumnSpacing=SectionGap};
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
        var box=Col();if(t.Length>0)box.Children.Add(Row(Icon(glyph),Text(t,17,true)));
        foreach(var item in items)box.Children.Add(item);
        return GlassCard(box);
    }
    readonly ComboBox startupMode=new(){HorizontalAlignment=HorizontalAlignment.Stretch,MinWidth=102,ItemsSource=new[]{"无","注册表","计划任务","服务"},SelectedIndex=0};
    readonly ComboBox startupRole=new(){HorizontalAlignment=HorizontalAlignment.Stretch,MinWidth=164,ItemsSource=new[]{"快捷键与浮窗","仅检查 MIDI 端口"},SelectedIndex=0};
    string startupWarning="";
    int appliedMode=-1,appliedRole;
    Button? startupApply;
    readonly TextBlock startupHint=Note("");
    bool startupBusy;
    static readonly string[] StartupIds=["none","registry","task","service"];
    static async Task<int> StartupCall(string args){
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"StudioMute.Startup.exe"),args){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true};
        using var p=Process.Start(info)??throw new IOException("无法打开启动设置工具。");
        // Drain diagnostics concurrently even if a helper reports a long error.
        var stderr=p.StandardError.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try{await p.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){
            try{if(!p.HasExited)p.Kill(entireProcessTree:true);}
            catch(Exception ex){App.TraceEvent("startup timeout",ex.GetType().Name);}
            throw new TimeoutException("启动设置超时，请检查授权窗口并重新读取启动状态。");
        }
        if(!StartupResult.Valid(args,p.ExitCode)){
            var detail=await stderr;
            throw new IOException("启动设置未完成，请检查权限后刷新。"+detail.Trim());
        }
        return p.ExitCode;
    }
    void StartupHint(){
        int mode=startupMode.SelectedIndex;
        bool serve=mode>0&&startupRole.SelectedIndex==0;
        bool needsRules=serve&&(loadError!=null||dirty||configVersion==null);
        bool changed=mode!=appliedMode||(mode>0&&startupRole.SelectedIndex!=appliedRole);
        startupRole.IsEnabled=!startupBusy&&mode>0;
        if(startupApply!=null)startupApply.IsEnabled=!startupBusy&&!needsRules&&(changed||startupWarning.Length>0);
        startupHint.Text=startupBusy?"正在处理…":
            startupWarning.Length>0&&(!changed||appliedMode<0)?startupWarning:
            needsRules?"使用快捷键与浮窗前，请先保存规则。":
            mode==3?"服务模式需要管理员权限。":
            mode>0&&startupRole.SelectedIndex==1?"仅检查端口，不加载快捷键。":
            changed&&mode==0?"应用后取消自启，当前会话不受影响。":
            changed?"应用后于下次登录生效。":
            mode==0&&configVersion==null?"默认关闭。使用快捷键与浮窗前，请先保存规则。":"";
        startupHint.Visibility=startupHint.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
    }
    async Task StartupSettings(bool apply){
        if(startupBusy)return;
        startupBusy=true;
        StartupHint();
        if(startupActions!=null)startupActions.IsEnabled=false;
        startupMode.IsEnabled=startupRole.IsEnabled=false;
        try{
            var mode=startupMode.SelectedIndex;
            var role=startupRole.SelectedIndex==1?"setup":"serve";
            if(apply){
                if(mode<0||mode>=StartupIds.Length)throw new InvalidOperationException("请选择启动方式。");
                if(mode!=0&&role=="serve"){
                    if(loadError!=null||dirty||!File.Exists(Config))throw new InvalidOperationException("请先保存有效规则再设置启动后台。");
                    SyncPositions();
                }

                await StartupCall($"set {StartupIds[mode]} {role}");
            }
            var actual=await StartupCall("get");
            if(closing)return;
            var index=Array.IndexOf(new[]{0,1,2,4},actual&7);
            startupMode.SelectedIndex=Math.Max(0,index);
            startupRole.SelectedIndex=(actual&8)!=0||index==0&&!File.Exists(Config)&&File.Exists(Path.Combine(AppContext.BaseDirectory,"agent-only.flag"))?1:0;
            appliedMode=index;
            appliedRole=startupRole.SelectedIndex;
            startupWarning=index<0?"发现多个启动项，请选择一种方式并应用。":
                StartupResult.Inactive(actual)?"启动项已停用或条件已更改，请重新应用或选择「无」。":"";
            if(apply&&startupWarning.Length==0)result.Text="启动设置已应用。";
        }catch(Exception ex){if(!closing){startupWarning=ex.Message;appliedMode=-1;}}
        finally{
            startupBusy=false;
            if(!closing){
                if(startupActions!=null)startupActions.IsEnabled=true;
                startupMode.IsEnabled=true;StartupHint();
            }
        }
    }

    async Task<JsonElement> Call(string cmd,Rule cfg,string? revision=null)
    {
        var exe=Path.Combine(AppContext.BaseDirectory,"studiomute-core.exe");
        if(!File.Exists(exe))throw new FileNotFoundException("设置目录中找不到 studiomute-core.exe。");
        var utf8=new UTF8Encoding(false);
        var info=new ProcessStartInfo(exe){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=AppContext.BaseDirectory,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardInputEncoding=utf8,StandardOutputEncoding=utf8,StandardErrorEncoding=utf8};
        info.ArgumentList.Add(cmd);
        if(cmd=="save")
            info.ArgumentList.Add(revision==null?"missing":Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(revision))));
        if(cmd!="states")App.TraceEvent(cmd,"start");var elapsed=Stopwatch.StartNew();
        using var p=Process.Start(info)??throw new InvalidOperationException("无法启动控制程序。");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(cmd=="states"?3:30));
        var token=timeout.Token;
        var output=p.StandardOutput.ReadLineAsync(token);
        var stderr=p.StandardError.ReadToEndAsync(token);
        try{
            if(cmd is not ("hosts" or "screens" or "ensure" or "setup" or "discover" or "states")){
                var request=JsonSerializer.SerializeToNode(cfg)!.AsObject();
                if(cmd is "status" or "mute" or "live" or "toggle")request["requireResident"]=true;
                await p.StandardInput.WriteLineAsync(request.ToJsonString().AsMemory(),token);
            }
            p.StandardInput.Close();
            await p.WaitForExitAsync(token);
            var stdout=(await output)?.Trim()??"";
            if(stdout.Length==0)throw new Exception((await stderr).Trim() is {Length:>0} msg?msg:"未收到控制程序反馈。");
            using var doc=JsonDocument.Parse(stdout);
            var root=doc.RootElement;
            if(!root.GetProperty("ok").GetBoolean())throw new Exception(root.TryGetProperty("error",out var er)?er.ToString():root.GetProperty("result").ToString());
            if(cmd is "ensure" or "states" or "save"){
                try{stateReader.Observe(root);}
                catch(Exception ex){App.TraceEvent("state reader",ex.GetType().Name);}
            }
            if(cmd!="states")App.TraceEvent(cmd,$"ok elapsed_ms={elapsed.ElapsedMilliseconds}");
            return root.GetProperty("result").Clone();
        }catch(OperationCanceledException){
            App.TraceEvent(cmd,"timeout");
            if(!p.HasExited)try{p.Kill(true);}catch(InvalidOperationException){}
            throw new TimeoutException("响应超时。请在机架上核对状态后再操作。");
        }catch(Exception ex){if(cmd!="states")App.TraceEvent(cmd,$"failed {ex.GetType().Name} elapsed_ms={elapsed.ElapsedMilliseconds}");throw;
        }
    }

    static void CheckSnapshot(Snapshot? data){
        if(data==null || data.tracks==null || data.tracks.Length>512 ||
           string.IsNullOrWhiteSpace(data.song) || data.bankSize<0 ||
           data.tracks.Any(t=>t==null||string.IsNullOrWhiteSpace(t.id)||t.index<0||t.index>data.bankSize) ||
           data.tracks.Select(t=>t.id).Distinct().Count()!=data.tracks.Length ||
           data.tracks.Where(t=>t.index>0).GroupBy(t=>t.index).Any(g=>g.Count()>1))
            throw new FormatException("机架返回的工程快照无效，请重新读取。");
    }
    void DropStates(string text){
        states=[];resident.Text=text;UpdateRuleActions();RefreshBadges();
    }

    static FontIcon Icon(string glyph,int size=16)=>new(){Glyph=glyph,FontSize=size,VerticalAlignment=VerticalAlignment.Center};
    static TextBox Input(string title,string value,int width,Action<string> apply,int max=128){
        var box=new TextBox{Header=title,Text=value,MinWidth=width,MaxLength=max,HorizontalAlignment=HorizontalAlignment.Stretch};
        box.TextChanged+=(_,_)=>apply(box.Text);
        return box;
    }
    static ComboBox Choice(string title,string[] values,int selected,Action<int> apply,int min=140){
        var box=new ComboBox{Header=title,ItemsSource=values,SelectedIndex=Math.Clamp(selected,0,values.Length-1),MinWidth=min,HorizontalAlignment=HorizontalAlignment.Stretch};
        box.SelectionChanged+=(_,_)=>{if(box.SelectedIndex>=0)apply(box.SelectedIndex);};
        return box;
    }
    static CheckBox Check(string title,bool value,Action<bool> apply){
        var box=new CheckBox{Content=title,IsChecked=value};
        box.Click+=(_,_)=>apply(box.IsChecked==true);
        return box;
    }
    static Border Tag(string value){
        var badge=Text(value,13,true);badge.IsTextSelectionEnabled=true;
        return new Border{Child=badge,VerticalAlignment=VerticalAlignment.Center,Background=new SolidColorBrush(Windows.UI.Color.FromArgb(36,135,146,162)),Padding=new Thickness(10,5,10,5),CornerRadius=new CornerRadius(6)};
    }
    Border Badge(int index){
        var tag=Tag("");
        string? last=null;
        refreshers.Add(()=>{
            var status=!all[index].enabled?"DISABLED":dirty||index>=states.Length?"UNKNOWN":states[index];
            if(status==last)return;
            last=status;
            ((TextBlock)tag.Child).Text=status switch{"MUTED"=>"●  已静音","LIVE"=>"●  已开启","DISABLED"=>"已停用","MIXED"=>"◐  部分静音",_=>"○  未确认"};
            tag.Background=new SolidColorBrush(status switch{
                "MUTED"=>Windows.UI.Color.FromArgb(63,234,65,88),
                "LIVE"=>Windows.UI.Color.FromArgb(65,29,182,126),
                "MIXED"=>Windows.UI.Color.FromArgb(68,221,138,15),
                _=>Windows.UI.Color.FromArgb(40,142,147,154)});
        });
        return tag;
    }
    static string TruncateLabel(string value,int count)=>
        string.Concat(value.EnumerateRunes().Take(count).Select(rune=>rune.ToString()));
    void AddRule(bool clone=false){
        if(all.Count>=32){result.Text="最多可创建 32 条控制规则。";return;}
        var r=clone?ActiveRule.Copy():new Rule{host=ActiveRule.host,enabled=false};
        r.id=Guid.NewGuid().ToString("D");
        r.label=clone?TruncateLabel(ActiveRule.label,61)+" 副本":"规则 "+(all.Count+1);
        r.toggleKey=r.muteKey=r.liveKey=r.holdMuteKey=r.holdLiveKey="";
        if(clone&&confirmedTargets.Contains(ActiveRule))confirmedTargets.Add(r);
        all.Add(r);selected=all.Count-1;Mark();GoBinding();
    }
    async void RemoveRule(){
        if(all.Count<=1)return;
        var target=ActiveRule;
        try{
            var answer=await new ContentDialog{XamlRoot=nav.XamlRoot,Title="移除规则",Content="将从编辑列表移除「"+target.label+"」。保存后生效。",CloseButtonText="取消",PrimaryButtonText="移除",DefaultButton=ContentDialogButton.Close}.ShowAsync();
            if(closing||answer!=ContentDialogResult.Primary||all.Count<=1||!all.Remove(target))return;
            selected=Math.Max(0,selected-1);refreshers.Clear();Mark();Render();
        }catch(Exception ex){if(!closing)result.Text="移除未完成。"+ex.Message;}
    }
    Grid RuleSelector(){
        var chooser=Choice(null!,all.Select((r,i)=>IsStarter?"第一条规则 · 待绑定":
            $"{i+1:00}   {r.label}   ·   {HostName(r.host)}   ·   {Channels(r)}").ToArray(),selected,i=>{if(i!=selected){selected=i;Render();}});
        AutomationProperties.SetName(chooser,"当前规则");
        ToolTipService.SetToolTip(chooser,IsStarter?"尚未选择设备和通道":$"{ActiveRule.label} · {HostName(ActiveRule.host)} · {Channels(ActiveRule)}");
        if(IsStarter)return Split(chooser,Btn("选择通道",()=>{Go(Desk);FocusSetup();}));
        chooser.VerticalAlignment=VerticalAlignment.Center;
        var remove=Btn("移除",RemoveRule);remove.IsEnabled=all.Count>1;
        return Split(chooser,Row(Btn("编辑绑定",GoBinding),Btn("+ 新增",()=>AddRule()),Btn("复制",()=>AddRule(true)),remove));
    }
    static bool ColorValid(string? s)=>s is {Length:7} && s[0]=='#'&&s.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF".AsSpan())<0;
    static void ValidateVisuals(Rule r){
        if(string.IsNullOrWhiteSpace(r.label)||r.label.Contains('\0')||!ColorValid(r.color)||!ColorValid(r.warnColor)||!ColorValid(r.liveColor))
            throw new FormatException("请填写规则名称，并为三种状态使用 #RRGGBB 颜色。");
        if(r.size is <12 or >64||r.opacity is <20 or >100||r.x is <0 or >8192||r.y is <0 or >8192||r.radius is <0 or >128||r.duration is <300 or >60000)
            throw new FormatException("浮窗参数超出允许范围。");
    }
    sealed class RuleIssue(int index,int destination,string message):Exception(message){
        public int Index=>index;
        public int Destination=>destination;
    }
    Rule Root(){
        if(loadError!=null)throw new Exception(loadError);
        // The core checks conflicts by app scope, including key aliases.
        for(int i=0;i<all.Count;i++){
            var r=all[i];
            var prefix=$"规则 {i+1}「{TruncateLabel(r.label,20)}」";
            try{ValidateVisuals(r);}
            catch(FormatException ex){
                if(string.IsNullOrWhiteSpace(r.label)||r.label.Contains('\0'))
                    throw new RuleIssue(i,Desk,$"请填写第 {i+1} 条规则的名称。");
                throw new RuleIssue(i,Overlay,prefix+
                    (!ColorValid(r.color)||!ColorValid(r.warnColor)||!ColorValid(r.liveColor)
                        ?"请用 #RRGGBB 格式填写浮窗颜色。":ex.Message));
            }
            if(r.enabled&&r.trackId.Length==0&&!confirmedTargets.Contains(r))throw new RuleIssue(i,Desk,prefix+"请确认目标通道。");
            if(string.IsNullOrWhiteSpace(r.host))throw new RuleIssue(i,Desk,prefix+"请选择电脑。");
            if(r.group=="exclusive"&&r.tracks.Length==0)throw new RuleIssue(i,Desk,prefix+"互斥切换至少需要两个通道。");
        }
        var root=all[0].Copy();root.advertise=advertise;
        if(IsStarter)root.id=DiscoveryPlaceholderId;
        root.rules=all.Skip(1).Select(r=>r.Copy()).ToArray();
        foreach(var row in root.rules.Prepend(root))if(string.IsNullOrEmpty(row.id))row.id=Guid.NewGuid().ToString("D");
        return root;
    }
    Rule Preview(Rule r){
        var demo=r.Copy();
        if(r.style=="list")demo.rules=all.Where(x=>x!=r&&x.style=="list"&&x.screen==r.screen&&x.position==r.position&&x.x==r.x&&x.y==r.y).Select(x=>x.Copy()).ToArray();
        foreach(var row in demo.rules.Prepend(demo)){
            row.apps=row.toggleKey=row.muteKey=row.liveKey=row.holdMuteKey=row.holdLiveKey=row.trackId=row.song="";
            row.host=LocalKey;
            row.enabled=true;
            row.advertise=false;
        }
        return demo;
    }
    bool confirming,allowClose,needsReload;
    enum PrimaryStep { Save, Reload, Return, Apply, None }
    PrimaryStep NextStep(){
        if(loadError!=null)return PrimaryStep.Reload;
        if(dirty)return PrimaryStep.Save;
        if(needsReload)return PrimaryStep.Reload;
        if(configVersion==null||IsStarter)return PrimaryStep.None;
        if(page!=Desk)return PrimaryStep.Return;
        if(states.Length!=all.Count)return PrimaryStep.Apply;
        return PrimaryStep.None;
    }
    (string title,string hint) PrimaryLabel()=>NextStep() switch{
        PrimaryStep.Save=>("保存更改","保存全部规则和发现开关 (Ctrl+S)"),
        PrimaryStep.Reload=>("重新读取规则","加载磁盘中的最新规则，不会发送控制指令"),
        PrimaryStep.Return=>("返回控制面板","定位到当前规则"),
        PrimaryStep.None=>("",""),
        _=>("重新应用","重新注册已保存的快捷键，不更改规则的启用状态")
    };
    void PrimaryAction(){
        if(closing||busy||confirming)return;
        switch(NextStep()){
            case PrimaryStep.Reload: _=ReloadRules(false);break;
            case PrimaryStep.Return:
                device=ActiveRule.host;targetChosen=SingleBoundHost();
                deviceExpanded[device]=true;
                editingRule=null;focusCard=ActiveRule;
                Go(Desk);
                break;
            case PrimaryStep.Apply:
            case PrimaryStep.Save:_=Run("save");break;
        }
    }
    async Task ConfirmClose(){
        confirming=true;
        try{
            var draft=HasFeedbackDraft;
            if(appearancePending){
                var appearanceAnswer=await new ContentDialog{
                    XamlRoot=nav.XamlRoot,Title="外观尚未保存",
                    Content=result.Text+"\n关闭会丢失本窗口未保存的外观修改。",
                    PrimaryButtonText="重试保存",CloseButtonText="继续编辑",
                    SecondaryButtonText=dirty||draft?"放弃外观并继续":"放弃外观并关闭",
                    DefaultButton=ContentDialogButton.Close
                }.ShowAsync();
                if(closing||appearanceAnswer==ContentDialogResult.None)return;
                if(appearanceAnswer==ContentDialogResult.Primary){
                    FlushAppearance();
                    if(appearancePending)return;
                }
                if(!dirty&&!draft){allowClose=true;Close();return;}
            }
            var dialog=new ContentDialog{
                XamlRoot=nav.XamlRoot,
                Title=draft?"反馈草稿尚未发送或保存":"规则尚未保存",
                Content=draft
                    ? "关闭会丢失本机草稿。"+(dirty?"未保存的规则修改也会丢失。":"")
                    : "关闭后，后台会继续使用上次保存的规则。",
                PrimaryButtonText=draft?"查看草稿":"保存并关闭",
                SecondaryButtonText="放弃并关闭",CloseButtonText="继续编辑",
                DefaultButton=ContentDialogButton.Close
            };
            var answer=await dialog.ShowAsync();
            if(closing||answer==ContentDialogResult.None)return;
            if(answer==ContentDialogResult.Primary){
                if(draft){if(page!=Logs)Go(Logs);return;}
                if(page is not (Desk or Overlay))Go(Desk);
                await Run("save");
                if(dirty||closing||HasFeedbackDraft)return;
            }
            allowClose=true;
            Close();
        }catch(Exception ex){if(!closing)result.Text="请先完成当前操作。";App.TraceEvent("close",ex.GetType().Name);}
        finally{confirming=false;}
    }
    async void RevertRules(){
        if(!dirty||closing||busy||confirming)return;
        confirming=true;
        try{
            var answer=await new ContentDialog{
                XamlRoot=nav.XamlRoot,Title="撤销全部规则修改",
                Content="重新读取已保存的规则和局域网发现开关。外观、已添加的设备和启动设置会保留。",
                PrimaryButtonText="撤销更改",CloseButtonText="继续编辑",DefaultButton=ContentDialogButton.Close
            }.ShowAsync();
            if(closing||answer!=ContentDialogResult.Primary)return;
            await ReloadRules(true);
        }catch(Exception ex){if(!closing)result.Text="无法撤销更改。"+ex.Message;}
        finally{confirming=false;}
    }
    async Task ReloadRules(bool discard){
        if(closing||busy||(dirty&&!discard))return;
        try{
            var current=ReadJson(Config);
            var rows=current==null?[new Rule{enabled=false}]:ParseRules(current);
            var id=ActiveRule.id;
            epoch++;states=[];refreshers.Clear();projects.Clear();confirmedTargets.Clear();
            needsReload=false;ClearRuleGuidance();
            advertise=rows[0].advertise;rows[0].advertise=false;
            all.Clear();all.AddRange(rows);
            selected=Math.Max(0,all.FindIndex(r=>r.id==id));
            foreach(var r in all)if(r.enabled&&r.trackId.Length==0)confirmedTargets.Add(r);
            editingRule=null;firstDraft=null;configVersion=current;dirty=false;loadError=null;
            device=ActiveRule.host;targetChosen=SingleBoundHost();
            resident.Text="正在读取状态";saveState.Text=current==null?"尚无规则":"配置已加载";
            Render();
            if(current!=null)await RefreshStates();else resident.Text="尚未配置";
            if(!closing&&!dirty){
                result.Text=discard?"已撤销未保存的规则修改。":"已读取最新规则。";
                if(current!=null&&states.Length!=all.Count)
                    result.Text+=" 后台尚未同步，请回到控制面板核对后重新应用。";
            }
        }catch(Exception ex){if(!closing)result.Text="无法重新读取规则。"+ex.Message;}
    }
    bool Begin(bool showResult=true){
        if(busy||closing)return false;
        busy=true;epoch++;nav.IsEnabled=false;progress.Visibility=Visibility.Visible;
        if(showResult)result.Text="正在处理…";
        return true;
    }
    void End(){
        busy=false;if(!closing){nav.IsEnabled=true;progress.Visibility=Visibility.Collapsed;}
    }
    async Task Discover(bool redraw=true){
        if(!Begin(page is Desk or Overlay))return;
        try {
            var first=Call("hosts",ActiveRule);
            var second=Call("screens",ActiveRule);
            await Task.WhenAll(first,second);
            if(closing)return;
            aliases=first.Result.Deserialize<string[]>()??[];
            screens=second.Result.Deserialize<string[]>()??[];

            if(closing)return;
            if(redraw||page is Desk or Overlay)Render();
            if(page is Desk or Overlay)result.Text=loadError??preferenceError??(page==Desk?"展开列表可自动发现局域网设备。":"已更新显示器列表。");
        }catch(Exception ex){if(!closing)result.Text=ex.Message;}
        finally{End();}
    }
    async Task<string[]> ResolveStates()=> (await Call("states",ActiveRule)).Deserialize<string[]>()??[];
    async Task RefreshStates(bool explicitRequest=true){
        if(collecting||busy||closing||dirty||loadError!=null)return;
        if(configVersion==null)return;
        var rev=epoch;collecting=true;
        var previous=states;
        var step=NextStep();
        bool checkingConfig=false;
        try {
            var currentStates=await stateReader.ReadAsync(ResolveStates,explicitRequest);
            if(closing||rev!=epoch)return;
            checkingConfig=true;
            SyncPositions();
            needsReload=false;
            checkingConfig=false;
            var next=currentStates.Length==all.Count?currentStates:[];
            if(!states.AsSpan().SequenceEqual(next))states=next;
            ClearResolvedGuidance();
            var message=states.Length==0?"后台待命":$"后台已连接   ·   {all.Count(r=>r.enabled)} 条启用";
            if(resident.Text!=message)resident.Text=message;
        }
        catch(Exception ex){if(!closing&&rev==epoch){
            if(states.Length!=0)states=[];
            if(resident.Text!="后台未连接")resident.Text="后台未连接";
            // The resident rejects a changed channel, host, ID or enabled
            // flag before returning states. Check disk on that error path too.
            // Keep the normal path at one disk read per poll.
            if(!checkingConfig){
                try{SyncPositions();}
                catch(Exception disk){
                    // This runs inside the background-read failure handler.
                    // Invalid UTF-8, JSON or file access must not escape the
                    // dispatcher's async tick, nor replace the user's edits.
                    if(!needsReload)App.TraceEvent("rules reload",disk.GetType().Name);
                    checkingConfig=true;
                }
            }
            needsReload=checkingConfig;
            if(needsReload){
                if(page is Desk or Overlay)
                    result.Text="规则已更改或暂时无法读取。请点击「重新读取规则」。";
            }else if(explicitRequest&&page==Desk)result.Text="后台状态读取失败。"+ex.Message;
        }}
        finally{
            if(!closing&&rev==epoch){
                if(previous!=states)RefreshBadges();
                if(NextStep()!=step)UpdateRuleActions();
            }
            collecting=false;
        }
    }
    async Task Run(string cmd,Rule? source=null){
        if(!Begin())return;
        try{
            while(collecting&&!closing)await Task.Delay(25);
            if(closing)return;
            var r=source??ActiveRule;
            if(cmd=="save"){
                EndPreview();
                SyncPositions();
                await VerifyEditedShortcuts();
                if(closing)return;
            }
            if(cmd is "mute" or "live" or "toggle"){
                if(loadError!=null||dirty||configVersion==null||!File.Exists(Config))throw new Exception("请先保存并启用，再控制通道。");
                if(!r.enabled)throw new Exception("此规则已停用。");
                SyncPositions();
                var before=await stateReader.ReadAsync(ResolveStates,true);
                if(closing)return;
                if(before==null||before.Length!=all.Count||before[all.IndexOf(r)]=="DISABLED")
                    throw new InvalidOperationException("后台规则与界面不一致，请重新保存并启用。");
                SyncPositions();
            }
            if(cmd=="provision"){
                var app=Path.Combine(AppContext.BaseDirectory,"studiomute-core.exe");
                using var proc=Process.Start(new ProcessStartInfo(app,"provision"){UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden})??throw new IOException("无法启动端口配置。");
                await proc.WaitForExitAsync();
                if(closing)return;
                result.Text=proc.ExitCode switch{
                    0=>"端口已持久化，Windows MIDI 服务已设为自动。",
                    10=>"端口已保存。请重启 Windows 后打开 Studio One。",
                    _=>"请检查 MIDI 服务、同名端口和管理员权限。详情见 %TEMP%\\StudioMute-core.log。"};
                return;
            }
            if(cmd=="tracks"&&r.host==LocalKey){
                var info=(await Call("probe",r)).ToString();
                if(closing)return;
                deviceInfo[LocalKey]=info;
                if(!HasStudioOne(info)||StatusGuidance.FromProbe(info)==StatusGuidance.NoHost){
                    projects.Remove(LocalKey);
                    Render();
                    result.Text=HasStudioOne(info)?"请先打开并保存 Studio One 工程，再点击刷新。":"控制其他电脑时，本机无需安装 Studio One。";
                    return;
                }
            }
            var payload=cmd=="save"?Root():r;
            var reply=await Call(cmd,payload,configVersion);
            if(closing)return;
            if(cmd=="tracks"){
                var snap=reply.Deserialize<Snapshot>(json)??throw new Exception("无法读取工程快照。");
                CheckSnapshot(snap);
                projects[r.host]=snap;
                if(targetChosen&&device==r.host&&ActiveRule.host==r.host&&TargetBound(ActiveRule))
                    shortcutRule=ActiveRule;
                result.Text=!snap.verified?"暂时无法选择通道，请按上方提示确认工程。":
                    snap.bankSize>8||snap.tracks.Length==0?"请核对控制器分组和工程。":
                    "选择通道后可设置快捷键，再保存规则。";
                Render();
                return;
            }
            var response=reply.ToString();
            if(guidanceRule==r && cmd is ("mute" or "live" or "toggle") &&
               response is ("LIVE" or "MUTED" or "MIXED")){
                ClearRuleGuidance();
                RefreshBadges();
            }
            if(cmd=="probe"){
                deviceInfo[r.host]=response;
                // Only the second probe field describes the DAW. The song title may itself contain 未运行.
                var daw=response.Split(" · ",3).ElementAtOrDefault(1);
                if(daw=="未发现 Studio One" || daw?.EndsWith(" 已安装，未运行",StringComparison.Ordinal)==true)
                    projects.Remove(r.host);
                Render();
            }

            if(cmd=="save"){
                var saved=ReadJson(Config)??throw new IOException("没有找到保存后的配置。");
                var rows=ParseRules(saved);
                // A second editor may have changed the file after the core saved it.
                // A target-only comparison would accept stale hotkeys or overlay edits.
                var requested=payload.rules.Prepend(payload).ToArray();
                payload.rules=[];
                if(!rows.Zip(requested).All(pair=>JsonSerializer.Serialize(pair.First)==JsonSerializer.Serialize(pair.Second))
                    || rows.Length!=requested.Length)
                    throw new IOException("保存后规则已改变，请重新打开设置。");
                for(int i=0;i<rows.Length;i++)all[i].id=rows[i].id;
                configVersion=saved;firstDraft=null;needsReload=false;ClearRuleGuidance();
                editingRule=null;projects.Clear();
                dirty=false;saveState.Text="已保存";states=[];Render();
            }
            result.Text=response switch{
                "MUTED"=>$"{r.label}  ·  {DateTime.Now:HH:mm:ss} 已确认静音。",
                "LIVE"=>$"{r.label}  ·  {DateTime.Now:HH:mm:ss} 已确认恢复。",
                "MIXED"=>$"{r.label}  ·  部分通道已静音。",
                "READY"=>"端口已就绪，尚未确认通道状态。",
                "UNKNOWN"=>"未收到状态反馈，请核对机架。",
                _=>cmd=="save"?(all.Any(x=>x.enabled)?$"已保存，{all.Count(x=>x.enabled)} 条规则启用。":"已保存，当前未启用控制规则。"):response};
        }catch(Exception ex){
            if(closing)return;
            if(cmd is "mute" or "live" or "toggle" or "save")DropStates("状态未确认");
            if(cmd=="tracks"){
                var host=(source??ActiveRule).host;
                projects.Remove(host);
                if(host!=LocalKey)deviceInfo.Remove(host);
                Render();
            }
            if(cmd=="probe"){var host=(source??ActiveRule).host;deviceInfo[host]=ex.Message;projects.Remove(host);Render();}
            if(cmd=="save"){
                if(ex is RuleIssue issue){
                    selected=issue.Index;
                    if(issue.Destination==Desk)GoBinding();
                    else {
                        if(issue.Destination==Overlay)overlayDetailsOpen=true;
                        Go(issue.Destination);
                    }
                }else FocusShortcutConflict(ex.Message);
            }
            result.Text=ex.Message;
        }finally{End();}
        await RefreshStates();
    }
}










