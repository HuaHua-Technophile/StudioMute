using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Input;
using Windows.System;
using Windows.UI.Core;
using System.Diagnostics;

namespace StudioMute;

sealed partial class SettingsWindow
{
    static readonly string[] Positions=["top-left","top-center","top-right","center-left","center","center-right","bottom-left","bottom-center","bottom-right"];
    static readonly string[] Anchors=["左上","上方居中","右上","左侧居中","正中","右侧居中","左下","底部居中","右下"];
    static readonly string[] Modes=["muted","live","always","brief","error","off"];
    static readonly string[] Styles=["pill","icon","detail","list","edge"];
    static readonly string[] Placement=["主屏幕","鼠标所在屏幕","活动窗口所在屏幕","全部屏幕"];
    static readonly string[] SpecialScreens=["","mouse","active","all"];
    static readonly string[] KeyTitles=["切换静音","强制静音","恢复声音","按住静音","按住说话"];
    string[] DevicesList()=>new[]{LocalKey}.Concat(personal.hosts).Concat(aliases).Concat(nearby)
        .Concat(all.Select(r=>r.host)).Append(device).Select(Canonical).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    static string DeviceType(string key,string[] nearby,string[] aliases)=>key==LocalKey?Environment.MachineName:aliases.Contains(key,StringComparer.OrdinalIgnoreCase)?"SSH 别名":nearby.Contains(key,StringComparer.OrdinalIgnoreCase)?"局域网":"已添加";
    static readonly string[] ActionNames=["切换","静音","恢复","按住静音","按住说话"];
    void EditRule(Rule rule,int destination){
        selected=all.IndexOf(rule);
        Go(destination);
    }
    static string ShortcutSummary(Rule rule){
        var commands=rule.Keys().Select((key,i)=>key.Length==0?null:
            $"{(rule.group=="exclusive" && i==0?"轮换":ActionNames[i])}   {key}").OfType<string>();
        return string.Join("     ·     ",commands);
    }
    static Border PageBar(params UIElement[] rows){
        var panel=GlassCard(Col(rows));
        panel.Padding=new Thickness(18,10,18,10);
        return panel;
    }
    // Editing or selecting a device rebuilds the page. Move focus only after
    // an explicit action, never on a background status or discovery refresh.
    Control? dashboardDestination;
    void FocusOnRender(Control control){
        dashboardDestination=control;
        control.Loaded+=(_,_)=>control.DispatcherQueue.TryEnqueue(()=>{
            if(closing||page!=Desk||control!=dashboardDestination||!control.IsLoaded)return;
            dashboardDestination=null;
            control.Focus(FocusState.Programmatic);
            control.StartBringIntoView();
        });
    }
    Rule? focusBinding,focusCard;
    string? focusDevice;
    string draftHost="";
    bool? showDeviceManagement;
    bool focusManagement;
    Border RuleCard(Rule r){
        int idx=all.IndexOf(r);
        bool exclusive=r.group=="exclusive";
        string binding=r.song.Length>0?r.song+"   ·   按音轨标识校验":"手动绑定";
        string link=r.tracks.Length==0?"":exclusive?"   ·   互斥":"   ·   联动";
        var label=Text(r.label,20,true);
        var target=Note($"{Channels(r)}{link}   ·   {binding}");
        var keys=ShortcutSummary(r);
        var editKeys=Btn(keys.Length==0?"设置快捷键":"快捷键",()=>EditRule(r,Hotkeys));
        var inspect=Btn("检查状态",()=>_=CheckRuleAsync(r));
        var toggle=Btn(exclusive?"轮换音轨":"切换静音",()=>_=Run("toggle",r),true);
        var mute=Btn(r.tracks.Length==0?"静音":"全部静音",()=>_=Run("mute",r));
        var live=Btn(exclusive?"开启主通道":r.tracks.Length==0?"恢复声音":"全部恢复",()=>_=Run("live",r));
        var edit=Btn("编辑绑定",()=>EditBinding(r));
        if(focusCard==r){focusCard=null;FocusOnRender(edit);}
        var popup=Btn("浮窗",()=>EditRule(r,Overlay));
        var hint=Note("");
        foreach(var b in new[]{inspect,toggle,mute,live,edit,editKeys,popup})
            AutomationProperties.SetHelpText(b,$"{r.label}，{HostName(r.host)}，{Channels(r)}");
        refreshers.Add(()=>{
            var connected=states.Length==all.Count&&!dirty&&loadError==null;
            var status=connected?states[idx]:"UNKNOWN";
            var known=status is "MUTED" or "LIVE" or "MIXED";
            inspect.IsEnabled=loadError==null&&r.enabled&&!dirty&&configVersion!=null;
            var enabled=connected&&r.enabled&&status!="DISABLED";
            // A single physical toggle can elicit the first feedback. Absolute
            // and multi-strip actions require verified state before dispatch.
            toggle.IsEnabled=enabled&&(known||r.tracks.Length==0);
            mute.IsEnabled=live.IsEnabled=enabled&&known;
            hint.Text=loadError!=null?"请先修复配置。":
                dirty?"保存后可控制新目标，原快捷键可能仍在生效。":
                !r.enabled?"规则已停用。打开「编辑绑定」后可启用。":
                !connected?"等待后台反馈。若长时间未更新，请检查设备和机架。":
                status=="DISABLED"?"后台已停用此规则，请核对配置。":
                known?"":
                r.tracks.Length>0?"未收到全部通道的反馈，请在机架中核对各通道。":
                "静音状态未确认。请先核对机架，切换静音可能会开启声音。";
            hint.Visibility=hint.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        });
        return Card("","",Split(Col(label,target),Badge(idx)),
            Split(Row(toggle,mute,live),inspect),hint,GuidancePanel(r),
            Split(Note(keys.Length==0?"尚未设置快捷键":keys),Row(editKeys,popup,edit)));
    }

    readonly Dictionary<string,bool> deviceExpanded=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,bool> deviceToolsExpanded=new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<Rule> confirmedTargets=[];
    Rule? editingRule;
    // Enabling LAN discovery can mark the form dirty before the first binding.
    // Do not create a second rule just because the discovery checkbox changed.
    bool IsStarter=>configVersion==null&&loadError==null&&all.Count==1&&ActiveRule.id.Length==0&&
        !ActiveRule.enabled&&editingRule==null&&!confirmedTargets.Contains(ActiveRule);
    ComboBox? setupDevice;
    void FocusSetup(){
        if(!IsStarter||setupDevice==null){GoBinding();return;}
        var chooser=setupDevice;
        chooser.DispatcherQueue.TryEnqueue(()=>{
            if(closing||page!=Desk||chooser!=setupDevice||!chooser.IsLoaded)return;
            chooser.StartBringIntoView();
            chooser.Focus(FocusState.Programmatic);
            chooser.IsDropDownOpen=true;
        });
    }
    void GoBinding(){
        editingRule=ActiveRule;
        focusBinding=ActiveRule;
        device=ActiveRule.host;
        deviceExpanded[device]=true;
        Go(Desk);
    }
    void GoDevices(){
        deviceExpanded[device]=true;
        Go(Desk);
    }
    void EditBinding(Rule r){
        selected=all.IndexOf(r);
        GoBinding();
    }
    void ConfirmTarget(Rule r){
        confirmedTargets.Add(r);
    }
    void ChangeTarget(Rule r,string host){
        r.host=host;
        ClearTrack(r);
        confirmedTargets.Remove(r);
        r.enabled=false;
        Mark();
    }
    string TrackLabel(Track track,Snapshot project){
        var name=track.name?.Trim();
        if(string.IsNullOrEmpty(name))return $"通道 {track.index:00}";
        var label=TruncateLabel(name,64);
        if(project.tracks.Any(t=>t.id!=track.id&&TruncateLabel(t.name?.Trim()??"",64).Equals(label,StringComparison.OrdinalIgnoreCase))||
           all.Any(rule=>rule.label.Equals(label,StringComparison.OrdinalIgnoreCase)&&rule.track!=track.index))
            return $"{track.index:00} · {TruncateLabel(name,59)}";
        return label;
    }
    void CreateDeviceRule(string host,Track? track=null,Snapshot? project=null){
        // Reuse the initial unsaved, disabled rule when selecting the first target.
        Rule r;
        if(IsStarter){
            r=ActiveRule;
            r.id=Guid.NewGuid().ToString("D");
            ChangeTarget(r,host);
        }else{
            if(loadError!=null){result.Text=loadError;return;}
            if(all.Count>=32){result.Text="最多可创建 32 条控制规则。";return;}
            r=new Rule{host=host,enabled=false,id=Guid.NewGuid().ToString("D"),
                label=$"规则 {all.Count+1}",toggleKey=""};
            all.Add(r);
        }
        if(track!=null&&project!=null){
            r.label=TrackLabel(track,project);
            r.track=track.index;r.trackId=track.id;r.song=project.song;
            ConfirmTarget(r);
        }
        Mark();
        EditBinding(r);
    }
    StackPanel Foldout(string title,StackPanel content,bool expanded,Action<bool> store,string? accessible=null){
        var button=new Button{CornerRadius=new CornerRadius(6)};
        // Update only the foldout, keeping keyboard focus and scroll position.
        void Show(bool open){
            content.Visibility=open?Visibility.Visible:Visibility.Collapsed;
            button.Content=open?"收起":"展开";
            AutomationProperties.SetName(button,$"{(open?"收起":"展开")} {accessible??title}");
        }
        Show(expanded);
        button.Click+=(_,_)=>{
            bool next=content.Visibility!=Visibility.Visible;
            Show(next);store(next);
        };
        return Col(Split(Text(title,15,true),button),content);
    }
    static bool HasStudioOne(string? info){
        var fields=info?.Split(" · ");
        return fields is {Length:>=4}&&fields[1].StartsWith("Studio One ",StringComparison.Ordinal);
    }
    string FirstStep(string host){
        bool local=host==LocalKey;
        if(!deviceInfo.TryGetValue(host,out var info))
            return local?"本机运行 Studio One 时选「本机」。双机使用时，选择运行 Studio One 的电脑。":
                "先在机架电脑打开 StudioMute 和已保存的工程。点击「读取工程音轨」时才会连接 SSH。";
        if(!HasStudioOne(info))
            return local?"只用本机按键控制另一台电脑？选 SSH 别名，或在下方输入地址并点击「添加并读取」。本机无需配置 MIDI。":
                "请在机架电脑安装 StudioMute、打开 Studio One 工程，并确认当前账户已获 SSH 授权。";
        var issue=StatusGuidance.FromProbe(info);
        if(issue==StatusGuidance.NoHost)
            return "打开并保存 Studio One 工程后，点击「读取工程音轨」。初次配置外部设备可查看下方的设备设置。";
        if(issue==StatusGuidance.Port||issue==StatusGuidance.Mapping)return issue.NextStep;
        return "读取已保存的工程，按输入和输出选择音轨。选择后可核对快捷键，再启用并保存。";
    }
    Border FirstBinding(string[] hosts){
        // Browsing a device must not trigger SSH. Only an explicit action
        // reads a snapshot, and never enables a rule or sends MIDI.
        var chooser=Choice("Studio One 所在电脑",hosts.Select(HostName).ToArray(),
            Array.FindIndex(hosts,h=>h.Equals(device,StringComparison.OrdinalIgnoreCase)),i=>{
                if(device.Equals(hosts[i],StringComparison.OrdinalIgnoreCase))return;
                device=hosts[i];
                deviceExpanded[device]=true;
                focusDevice=device;
                Render();
            });
        setupDevice=chooser;
        var read=Btn("读取工程音轨",()=>_=Run("tracks",new Rule{host=device}),true);
        var manual=Btn("手动绑定",()=>CreateDeviceRule(device));
        AutomationProperties.SetName(chooser,"Studio One 所在电脑");
        ToolTipService.SetToolTip(read,"读取所选电脑最近保存的工程，无需先探测。");
        ToolTipService.SetToolTip(manual,"按控制器通道编号绑定，需要手动核对。");
        if(focusDevice!=null){focusDevice=null;FocusOnRender(read);}
        var panel=Col(Text("设置第一条静音规则",17,true),Split(chooser,Row(read,manual)));
        if(projects.TryGetValue(device,out var project))panel.Children.Add(TrackList(device,project));
        else panel.Children.Add(Note(FirstStep(device)));
        return PageBar(panel);
    }
    void Dashboard(){
        setupDevice=null;
        confirmedTargets.RemoveWhere(r=>!all.Contains(r));
        if(editingRule!=null&&!all.Contains(editingRule))editingRule=null;
        var input=new TextBox{PlaceholderText="SSH 别名、主机名或 IP",MaxLength=255,Text=draftHost};
        input.TextChanged+=(_,_)=>draftHost=input.Text;
        AutomationProperties.SetName(input,"添加设备地址");
        void Add(bool read=false){
            var h=Canonical(input.Text);
            if(!System.Text.RegularExpressions.Regex.IsMatch(h,@"\A(?!-)[A-Za-z0-9_.:-]+\z")||!h.Any(char.IsAsciiLetterOrDigit)){
                result.Text="请输入 SSH 配置中的别名、主机名或 IP。";
                input.Focus(FocusState.Programmatic);return;
            }
            // Discovery, the current selector and rule targets are transient.
            // An explicit Add should also pin an already visible remote host.
            if(h!=LocalKey&&!personal.hosts.Contains(h,StringComparer.OrdinalIgnoreCase)){
                var previous=personal.hosts;
                personal.hosts=personal.hosts.Append(h).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if(!StoreUi()){personal.hosts=previous;return;}
            }
            draftHost="";device=h;deviceExpanded[h]=true;focusDevice=h;Render();
            if(read){_=Run("tracks",new Rule{host=h});return;}
            result.Text=$"已选中 {HostName(h)}。可直接读取工程音轨，或先探测设备。";
        }
        input.KeyDown+=(_,e)=>{if(e.Key==VirtualKey.Enter){e.Handled=true;Add();}};
        var refresh=Btn("刷新状态",()=>_=RefreshStates());
        refreshers.Add(()=>refresh.IsEnabled=!dirty&&loadError==null&&configVersion!=null);
        var hosts=DevicesList();
        bool first=IsStarter;
        if(first)area.Children.Add(FirstBinding(hosts));
        var advertiseToggle=Check("允许局域网内的 StudioMute 发现本机",advertise,v=>{advertise=v;Mark();});
        ToolTipService.SetToolTip(advertiseToggle,"保存后生效。远程控制仍需要 SSH 授权。");
        var addActions=Row(Btn("添加设备",()=>Add()));
        if(first){
            var addAndRead=Btn("添加并读取",()=>Add(true));
            ToolTipService.SetToolTip(addAndRead,"保存地址并读取该电脑的工程音轨。远程读取会发起 SSH 连接。");
            addActions.Children.Add(addAndRead);
        }
        var management=Col(
            Split(Note("在机架电脑勾选并保存，控制端即可发现。远程读取仍需 SSH 授权。"),Btn("发现局域网设备",()=>_=Discover(true,true))),
            Split(input,addActions),
            Split(Note($"{hosts.Length} 台电脑 · {all.Count(r=>r.enabled)} 条规则设为启用"),Row(Btn("刷新列表",()=>_=Discover()),refresh)));
        var manage=new Button{CornerRadius=new CornerRadius(6)};
        void SetManagement(bool open){
            manage.Content=open?"收起设备管理":"展开设备管理";
            management.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        }
        SetManagement(showDeviceManagement??(configVersion==null||loadError!=null||!all.Any(r=>r.enabled)));
        manage.Click+=(_,_)=>{
            var open=management.Visibility!=Visibility.Visible;
            showDeviceManagement=open;
            if(first)SetManagement(open);
            else{focusManagement=true;Render();}
        };
        if(focusManagement){focusManagement=false;FocusOnRender(manage);}
        area.Children.Add(PageBar(Split(advertiseToggle,manage),management));
        foreach(var host in hosts.OrderByDescending(h=>all.Any(r=>r.enabled&&r.host.Equals(h,StringComparison.OrdinalIgnoreCase)))
            .ThenByDescending(h=>all.Any(r=>r.host.Equals(h,StringComparison.OrdinalIgnoreCase)))){
            if(first&&!device.Equals(host,StringComparison.OrdinalIgnoreCase))continue;
            var rules=all.Where(r=>r.host.Equals(host,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(!first&&rules.Length==0&&management.Visibility==Visibility.Collapsed)continue;
            var body=Col();
            if(!first){
                var read=Btn("读取工程音轨",()=>_=Run("tracks",new Rule{host=host}));
                var add=Btn("新增规则",()=>CreateDeviceRule(host));add.IsEnabled=all.Count<32&&loadError==null;
                AutomationProperties.SetName(read,$"读取工程音轨 {HostName(host)}");
                AutomationProperties.SetName(add,$"{add.Content} {HostName(host)}");
                body.Children.Add(Split(Note("工程与控制规则"),Row(read,add)));
                if(projects.TryGetValue(host,out var project))body.Children.Add(TrackList(host,project));
                foreach(var r in rules){
                    if(ReferenceEquals(r,editingRule))body.Children.Add(BindingEditor(r));
                    else body.Children.Add(RuleCard(r));
                }
            }
            var tools=Col();
            var probe=Btn("探测设备",()=>_=Run("probe",new Rule{host=host}));
            if(host.Equals(focusDevice,StringComparison.OrdinalIgnoreCase)){focusDevice=null;FocusOnRender(probe);}
            AutomationProperties.SetName(probe,$"探测设备 {HostName(host)}");
            if(personal.hosts.Contains(host,StringComparer.OrdinalIgnoreCase)){
                tools.Children.Add(Btn("忘记",()=>{
                    var previous=personal.hosts;
                    personal.hosts=personal.hosts.Where(v=>!v.Equals(host,StringComparison.OrdinalIgnoreCase)).ToArray();
                    if(!StoreUi()){personal.hosts=previous;return;}
                    if(device.Equals(host,StringComparison.OrdinalIgnoreCase))device=LocalKey;
                    projects.Remove(host);deviceInfo.Remove(host);Render();
                    result.Text="已从手动添加列表移除，SSH 配置和现有规则仍然保留。";
                }));
            }
            if(host==LocalKey)tools.Children.Add(Col(
                Note("本机 MIDI 端口配置需要管理员权限。退出或卸载仍保留端口。"),
                Row(Btn("检查端口",()=>_=Run("setup")),Btn("配置持久端口",()=>_=Run("provision"),true)),
                Note("端口就绪后，在 Studio One 添加 KORG nanoKONTROL 2，接收和发送均选 StudioMute B。需要同步控制监听时检查提示混音静音跟随。")));
            if(tools.Children.Count>0)
                body.Children.Add(Foldout("设备设置",tools,deviceToolsExpanded.GetValueOrDefault(host,
                    first&&host==LocalKey&&HasStudioOne(deviceInfo.GetValueOrDefault(host))),
                    v=>deviceToolsExpanded[host]=v,$"设备设置 {HostName(host)}"));
            var group=first?body:Foldout(HostName(host),body,deviceExpanded.GetValueOrDefault(host,rules.Length>0),v=>deviceExpanded[host]=v);
            var info=deviceInfo.TryGetValue(host,out var last)?last:"尚未探测";
            var metadata=Col(Note(first?HostName(host):$"{DeviceType(host,nearby,aliases)} · {rules.Length} 条规则"),Note(info));
            group.Children.Insert(first?0:1,Split(metadata,probe));
            AutomationProperties.SetName(group,$"设备 {HostName(host)}");
            area.Children.Add(PageBar(group));
        }
        AddStartupCard();
    }
    void AddStartupCard(){
        // The dashboard is rebuilt for edits, probes and device discovery. Read startup
        // settings once so those operations preserve the user's pending selection.
        if(startupCard==null){
            startupActions=new ContentControl{Content=Row(
                Btn("应用启动设置",()=>_=StartupSettings(true),true),
                Btn("重新读取",()=>_=StartupSettings(false)))};
            startupCard=Card("开机自启动","\uE770",startupStatus,Row(startupMode,startupRole),startupHint,
                startupActions,Note("本机默认关闭自启动。选择「快捷键与浮窗」前请先保存有效规则。关闭自启动后，Windows MIDI 系统服务仍可用。"));
            _=StartupSettings(false);
        }
        area.Children.Add(startupCard);
    }
    static void ClearTrack(Rule r){
        r.song="";r.trackId="";r.tracks=[];r.group="all";
    }
    FrameworkElement BindingEditor(Rule r){
        var targets=DevicesList();
        var choice=Choice("目标电脑",targets.Select(HostName).ToArray(),Array.FindIndex(targets,h=>h.Equals(r.host,StringComparison.OrdinalIgnoreCase)),i=>{
            if(r.host.Equals(targets[i],StringComparison.OrdinalIgnoreCase))return;
            ChangeTarget(r,targets[i]);EditBinding(r);
        },150);
        var name=Input("规则名称",r.label,100,v=>{r.label=v;Mark();},64);
        var enable=new CheckBox{Content="启用规则",IsChecked=r.enabled};
        enable.Click+=(_,_)=>{
            if(enable.IsChecked==true&&!r.enabled&&!confirmedTargets.Contains(r)&&r.trackId.Length==0){
                enable.IsChecked=false;result.Text="请先核对并确认主通道。";return;
            }
            r.enabled=enable.IsChecked==true;Mark();
        };
        if(focusBinding==r){focusBinding=null;FocusOnRender(name);}
        var done=Btn("收起编辑",()=>{editingRule=null;focusCard=r;Render();});
        var clone=Btn("复制",()=>{selected=all.IndexOf(r);AddRule(true);});clone.IsEnabled=all.Count<32;
        var remove=Btn("移除",()=>{selected=all.IndexOf(r);RemoveRule();});remove.IsEnabled=all.Count>1;
        var content=Col(Split(Text("编辑绑定",17,true),Row(clone,remove,done)),Split(name,enable),choice);
        void EditManual(int primary,IEnumerable<int> extra,string action){
            if(!r.ChangeManualScope(primary,extra,action))return;
            confirmedTargets.Remove(r);
            Mark();
            Render();
            result.Text="绑定范围已更改。请核对全部通道和联动方式，重新确认后启用规则。";
        }
        var manual=Choice("主通道",Enumerable.Range(1,8).Select(i=>$"通道 {i:00}").ToArray(),r.track-1,i=>{
            if(r.track!=i+1)EditManual(i+1,r.tracks,r.group);
        },120);
        var group=Choice("联动方式",["同时控制","互斥切换"],r.group=="exclusive"?1:0,
            i=>EditManual(r.track,r.tracks,i==1?"exclusive":"all"),120);
        group.IsEnabled=r.tracks.Length>0;
        var extras=Col();
        foreach(var numbers in Enumerable.Range(1,8).Where(t=>t!=r.track).Chunk(4)){
            var row=Row();
            foreach(var n in numbers){
                var check=Check(n.ToString("00"),r.tracks.Contains(n),v=>{
                    EditManual(r.track,v?r.tracks.Append(n):r.tracks.Where(t=>t!=n),r.group);
                });check.MinWidth=50;
                AutomationProperties.SetName(check,$"附加通道 {n:00}");row.Children.Add(check);
            }
            extras.Children.Add(row);
        }
        if(r.trackId.Length>0){
            content.Children.Add(Split(Text(r.song,16,true),Badge(all.IndexOf(r))));
            content.Children.Add(Split(Note(Channels(r)+" · 按音轨标识校验"),Btn("改为手动选择通道",()=>{
                ClearTrack(r);confirmedTargets.Remove(r);r.enabled=false;Mark();Render();
            })));
        }else{
            content.Children.Add(Text("手动绑定",15,true));
            content.Children.Add(Row(manual,group));
            content.Children.Add(Note("附加通道（可选） · 勾选多个通道后，可选择同时控制或互斥切换。"));
            content.Children.Add(extras);
            var confirm=Btn(confirmedTargets.Contains(r)?"再次确认手动通道":"确认手动通道",()=>{
                ConfirmTarget(r);Mark();Render();
                result.Text=$"已确认 {HostName(r.host)} · {Channels(r)} · {(r.group=="exclusive"?"互斥切换":"同时控制")}。可启用规则。";
            });confirm.IsEnabled=loadError==null;content.Children.Add(confirm);
            content.Children.Add(Note("手动绑定只认当前分组的通道编号。切换工程或重排音轨后，请重新核对。"));
        }
        var next=Btn("设置快捷键",()=>EditRule(r,Hotkeys));
        // Single fresh draft only. Choosing a strip must never register a
        // shortcut by itself or silently commit other edits.
        var activate=Btn("启用并保存",()=>{
            if(busy||closing||confirming||configVersion!=null||loadError!=null||
               all.Count!=1||ActiveRule!=r||!confirmedTargets.Contains(r)||r.enabled)return;
            enable.IsChecked=true;
            r.enabled=true;
            Mark();
            _=Run("save");
        },true);
        ToolTipService.SetToolTip(activate,"保存首条规则和发现开关，立即应用快捷键。不会发送静音指令。");
        var hint=Note("");
        void UpdateNextStep(){
            bool quick=configVersion==null&&all.Count==1&&confirmedTargets.Contains(r)&&!r.enabled;
            activate.Visibility=quick?Visibility.Visible:Visibility.Collapsed;
            var keys=ShortcutSummary(r);
            hint.Text=!confirmedTargets.Contains(r)&&r.trackId.Length==0?"确认主通道，或通过「读取工程音轨」选择目标。":
                quick?(keys.Length==0?"保存后可使用面板控制。":keys):
                !r.enabled?"核对目标后勾选「启用规则」，再保存。":
                keys.Length==0?"可设置快捷键，或保存后使用控制面板。":keys;
        }
        refreshers.Add(UpdateNextStep);
        content.Children.Add(Split(hint,Row(next,Btn("浮窗",()=>EditRule(r,Overlay)),activate)));
        return PageBar(content);
    }
    FrameworkElement TrackList(string host,Snapshot project){
        var close=Btn("收起音轨",()=>{projects.Remove(host);focusDevice=host;Render();});
        AutomationProperties.SetName(close,$"收起音轨 {HostName(host)}");
        var rows=Col(Split(Text($"工程快照 · {project.song}",15,true),close),Note(project.note??""));
        if(!project.verified)rows.Children.Add(Note("未确认当前工程；远程校验需在机架电脑的桌面会话中启动 StudioMute 后台。"));
        else if(project.bankSize>8)rows.Children.Add(Note("当前分组超过 8 个通道，无法自动校验。请在 Studio One 中调整分组后重新读取。"));
        else if(project.tracks.Length==0)rows.Children.Add(Note("没有可选音轨。请保存工程后重新读取。"));
        else if(!project.tracks.Any(t=>t.index is >=1 and <=8))rows.Children.Add(Note("当前分组没有可绑定的通道。请在 Studio One 中检查隐藏设置。"));
        var target=editingRule!=null&&editingRule.host.Equals(host,StringComparison.OrdinalIgnoreCase)?editingRule:null;
        if(target!=null)rows.Children.Add(Note($"正在编辑「{target.label}」。选择其他音轨会替换原绑定，清除附加通道并停用此规则。"));
        // Do not construct hundreds of disabled WinUI button rows for hidden
        // tracks. Keep routing details available separately for inspection.
        foreach(var tr in project.tracks.Where(t=>t.index is >=1 and <=8).OrderBy(t=>t.index)){
            var chosen=all.Where(r=>r.host.Equals(host,StringComparison.OrdinalIgnoreCase)&&r.song==project.song&&r.trackId==tr.id&&r.track==tr.index).ToArray();
            bool same=target!=null&&chosen.Contains(target);
            var num=tr.index.ToString("00");
            var action=same?"已绑定":target!=null?"绑定到编辑规则":IsStarter?"选择音轨":"新增绑定";
            var bind=Btn(action,()=>{
                projects.Remove(host);
                if(target==null){CreateDeviceRule(host,tr,project);return;}
                ClearTrack(target);target.track=tr.index;target.trackId=tr.id;target.song=project.song;
                target.enabled=false;
                ConfirmTarget(target);Mark();EditBinding(target);
            });
            bind.IsEnabled=!same&&project.verified&&project.bankSize<=8&&tr.index is >=1 and <=8&&!string.IsNullOrWhiteSpace(tr.id)&&!string.IsNullOrWhiteSpace(project.song)&&(target!=null||all.Count<32)&&loadError==null;
            var source=string.IsNullOrWhiteSpace(tr.input)?"未识别输入":tr.input;
            var output=string.IsNullOrWhiteSpace(tr.output)?"未识别输出":tr.output;
            AutomationProperties.SetName(bind,$"{action} {HostName(host)} {num} {tr.name}");
            AutomationProperties.SetHelpText(bind,$"{num} {tr.name}，输入 {source}，输出 {output}，{(target==null?"新规则":target.label)}");
            var labels=Col(Text($"{num}   {tr.name}",15,true),Note($"{source} → {output}"));
            if(chosen.Length>0)labels.Children.Add(Note($"已绑定 {string.Join("、",chosen.Select(r=>r.label))}"));
            rows.Children.Add(Split(labels,Row(chosen.Length==1?Badge(all.IndexOf(chosen[0])):Tag(tr.muted?"保存时静音":"保存时开启"),bind)));
        }
        var unavailable=project.tracks.Where(t=>t.index is <1 or >8).ToArray();
        if(unavailable.Length>0){
            var lines=unavailable.Select(t=>$"{(t.index==0?"隐藏":t.index.ToString("00"))}   {t.name}   ·   {t.input} → {t.output}");
            var details=Note(string.Join(Environment.NewLine,lines));details.IsTextSelectionEnabled=true;
            rows.Children.Add(new Expander{
                Header=$"隐藏或超出分组的音轨 · {unavailable.Length}",
                HorizontalAlignment=HorizontalAlignment.Stretch,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Content=new ScrollViewer{MaxHeight=210,Content=details}
            });
        }
        return PageBar(rows);
    }

    // Mirror the aliases and foreground scope in desktop/input.rs. The core
    // still validates the final configuration and OS-wide registrations.
    static string KeyIdentity(string value)=>string.Join("+",value.Split('+').Select(part=>part.Trim().ToUpperInvariant() switch {
        "CONTROL"=>"CTRL","WINDOWS"=>"WIN","MOUSE4"=>"XBUTTON1","MOUSE5"=>"XBUTTON2",
        var key when key.StartsWith('F')&&uint.TryParse(key.AsSpan(1),out var fn)=>"F"+fn,
        var key when key.StartsWith("NUMPAD",StringComparison.Ordinal)&&uint.TryParse(key.AsSpan(6),out var num)=>"NUMPAD"+num,
        var key=>key
    }).OrderBy(s=>s,StringComparer.Ordinal));
    static HashSet<string> AppScope(string value)=>value
        .Split([',','，',';','；','\n'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
        .Select(s=>s.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?s:s+".exe")
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    static string ActionTitle(Rule r,int i)=>r.group=="exclusive"&&i==0?"轮换音轨":KeyTitles[i];
    (Rule rule,int index,string key,bool external)? focusedConflict;
    bool FocusShortcutConflict(string error){
        // Rust reports either a Windows registration conflict or two overlapping rules.
        var match=System.Text.RegularExpressions.Regex.Match(error,
            @"快捷键冲突 ([^（：\r\n]{1,128})(?:（规则 (\d+)）|：规则 \d+ 和 (\d+))");
        if(!match.Success)return false;
        bool external=match.Groups[2].Success;
        if(!int.TryParse(match.Groups[external?2:3].Value,out var number)||number<1||number>all.Count)return false;
        var rule=all[number-1];
        string key=KeyIdentity(match.Groups[1].Value);
        int index=Array.FindLastIndex(rule.Keys().ToArray(),value=>KeyIdentity(value)==key);
        if(index<0)return false;
        selected=number-1;
        focusedConflict=(rule,index,key,external);
        Go(Hotkeys);
        return true;
    }
    string? SuggestKey(){
        // Never temporarily register a live shortcut just to probe availability.
        var taken=all.SelectMany(rule=>rule.Keys()).Select(KeyIdentity).ToHashSet(StringComparer.Ordinal);
        foreach(var modifiers in new[]{"Ctrl+Alt+","Ctrl+Shift+","Ctrl+Alt+Shift+"})
            foreach(int fn in new[]{8,9,10,11,7,6,5,4,3,2,1}){
                string key=modifiers+"F"+fn;
                if(!taken.Contains(KeyIdentity(key)))return key;
            }
        return null;
    }
    static string[] OpenApplicationNames(){
        using var self=Process.GetCurrentProcess();
        int session=self.SessionId;
        var names=new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var process in Process.GetProcesses()){
            using(process){
                try{
                    if(process.Id==self.Id||process.SessionId!=session||process.MainWindowHandle==0)continue;
                    var name=process.ProcessName+".exe";
                    if(name.Length<=255&&name.IndexOfAny([',','，',';','；'])<0&&!name.Any(char.IsControl))names.Add(name);
                }catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){
                    // A process may close or deny access during enumeration.
                }
            }
        }
        return names.ToArray();
    }
    Button ApplicationPicker(TextBox apps){
        var choose=new Button{Content="选取应用",VerticalAlignment=VerticalAlignment.Bottom,CornerRadius=new CornerRadius(6)};
        choose.Click+=async (sender,args)=>{
            if(!choose.IsEnabled||closing)return;
            choose.IsEnabled=false;
            try{
                var names=await Task.Run(OpenApplicationNames);
                if(closing||!choose.IsLoaded)return;
                var menu=new MenuFlyout();
                var current=AppScope(apps.Text);
                foreach(var name in names){
                    var item=new MenuFlyoutItem{Text=name,IsEnabled=!current.Contains(name)};
                    item.Click+=(_,_)=>{
                        if(closing||!apps.IsLoaded||AppScope(apps.Text).Contains(name))return;
                        var value=string.IsNullOrWhiteSpace(apps.Text)?name:apps.Text.TrimEnd()+", "+name;
                        if(value.Length>apps.MaxLength){result.Text="应用列表已达到长度限制，请先移除部分程序。";return;}
                        apps.Text=value;
                    };
                    menu.Items.Add(item);
                }
                if(names.Length==0)menu.Items.Add(new MenuFlyoutItem{Text="没有其他可选窗口，可手动填写",IsEnabled=false});
                choose.IsEnabled=true;
                menu.ShowAt(choose);
            }catch(Exception){
                if(!closing&&choose.IsLoaded)result.Text="暂时无法列出窗口，请手动输入程序名。";
            }finally{if(!closing&&choose.IsLoaded)choose.IsEnabled=true;}
        };
        ToolTipService.SetToolTip(choose,"从本机已打开的窗口添加程序名");
        return choose;
    }
    void ShortcutPage(){
        var r=ActiveRule;
        var list=Col();
        if(!r.enabled)list.Children.Add(Note("此规则已停用。可先设置按键，再到顶部的绑定设置中启用。"));
        var guide=Note("");
        const string idle="选中输入框后直接按键。Backspace 清空，Esc 结束录入，Tab 切换下一项。";
        guide.Text=idle;
        list.Children.Add(guide);
        string[] values=r.Keys().ToArray();
        var warning=Text("",13,true);
        AutomationProperties.SetLiveSetting(warning,Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var fields=new List<TextBox>();
        var setters=new List<Action<string>>();
        var conflict=focusedConflict;
        focusedConflict=null;
        int problem=conflict is {} issue&&issue.rule==r&&issue.external?issue.index:-1;
        int suggestedIndex=-1;
        string? suggested=null;
        var suggestion=Note("");
        var apply=Btn("采用建议",()=>{
            if(suggestedIndex<0||suggested==null)return;
            setters[suggestedIndex](suggested);
        });
        var suggestionRow=Split(suggestion,apply);
        void CheckBindings(){
            var scope=AppScope(r.apps);
            var errors=new string?[values.Length];
            var identities=values.Select(KeyIdentity).ToArray();
            foreach(var other in all.Where(o=>o==r || o.enabled)){
                var otherScope=AppScope(other.apps);
                if(scope.Count>0 && otherScope.Count>0 && !scope.Overlaps(otherScope))continue;
                var keys=other.Keys().Select(KeyIdentity).ToArray();
                for(int i=0;i<values.Length;i++){
                    if(values[i].Length==0 || errors[i]!=null)continue;
                    for(int j=0;j<keys.Length;j++){
                        if((other==r && i==j)||identities[i]!=keys[j])continue;
                        var target=other==r?"":$"{other.label} · ";
                        errors[i]=$"「{ActionTitle(r,i)}」与「{target}{ActionTitle(other,j)}」都使用 {values[i]}。请更换或清空其中一项。";
                        break;
                    }
                }
            }
            if(problem>=0&&conflict is {} failed&&identities[problem]==failed.key&&scope.Count==0)
                errors[problem]??=$"「{ActionTitle(r,problem)}」的 {values[problem]} 无法注册，请更换按键。";
            for(int i=0;i<fields.Count;i++){
                var field=fields[i];
                AutomationProperties.SetHelpText(field,errors[i]??idle);
                if(errors[i]!=null)field.BorderBrush=new SolidColorBrush(Windows.UI.Color.FromArgb(255,224,123,45));
                else field.ClearValue(Control.BorderBrushProperty);
            }
            warning.Text=errors.FirstOrDefault(s=>s!=null)??"";
            warning.Visibility=warning.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            suggestedIndex=Array.FindIndex(errors,error=>error!=null);
            if(suggestedIndex<0&&values[0].Length==0)suggestedIndex=0;
            suggested=suggestedIndex>=0?SuggestKey():null;
            suggestionRow.Visibility=suggested==null?Visibility.Collapsed:Visibility.Visible;
            if(suggested!=null){
                suggestion.Text=$"建议将「{ActionTitle(r,suggestedIndex)}」设为 {suggested}。保存时检查系统占用。";
                AutomationProperties.SetHelpText(apply,suggestion.Text);
            }
        }
        list.Children.Add(warning);
        list.Children.Add(suggestionRow);
        Action<string>[] assign=[v=>r.toggleKey=v,v=>r.muteKey=v,v=>r.liveKey=v,v=>r.holdMuteKey=v,v=>r.holdLiveKey=v];
        for(int i=0;i<values.Length;i++){
            var n=i;
            var field=new TextBox{PlaceholderText="未设置",Text=values[i],MinWidth=150,IsReadOnly=true};
            fields.Add(field);
            string titleText=ActionTitle(r,n);
            AutomationProperties.SetName(field,titleText);
            var clear=new Button{Content="清空",VerticalAlignment=VerticalAlignment.Bottom,CornerRadius=new CornerRadius(6)};
            clear.Click+=(_,_)=>Set("");
            clear.IsEnabled=values[i].Length>0;
            AutomationProperties.SetName(clear,"清空"+titleText+"快捷键");
            AutomationProperties.SetHelpText(clear,"清空"+titleText+"快捷键");
            void Set(string v){
                if(field.Text!=v){
                    field.Text=values[n]=v;assign[n](v);clear.IsEnabled=v.Length>0;Mark();
                    CheckBindings();
                }
                if(field.FocusState!=FocusState.Unfocused)
                    guide.Text=$"正在录入「{titleText}」 · "+(v.Length==0?"已清空":v)+"，按 Esc 结束。";
            }
            setters.Add(Set);
            if(conflict is {} target&&target.rule==r&&target.index==n){
                field.Loaded+=(_,_)=>field.DispatcherQueue.TryEnqueue(()=>{
                    if(!closing&&field.IsLoaded&&page==Hotkeys&&r==ActiveRule){
                        field.StartBringIntoView();
                        field.Focus(FocusState.Programmatic);
                    }
                });
            }
            var hwnd=WinRT.Interop.WindowNative.GetWindowHandle(this);
            field.GotFocus+=(_,_)=>{
                if(!SetPropW(hwnd,Recording,1)){nav.Focus(FocusState.Programmatic);result.Text="无法暂停快捷键，已取消录入。";return;}
                guide.Text=$"正在录入「{titleText}」 · 快捷键已暂停。Backspace 清空，Esc 结束。";
            };
            field.LostFocus+=(_,_)=>{RemovePropW(hwnd,Recording);guide.Text=idle;};
            field.PreviewKeyDown+=(_,e)=>{
                if(e.Key==VirtualKey.Tab)return;
                e.Handled=true;
                if(e.Key==VirtualKey.Escape){nav.Focus(FocusState.Programmatic);return;}
                if(e.Key==VirtualKey.Back){Set("");return;}
                int k=(int)e.Key;
                string? main=k switch{
                    >=48 and <=57 or >=65 and <=90=>((char)k).ToString(),
                    >=96 and <=105=>"NumPad"+(k-96),
                    >=112 and <=135 when k!=123=>"F"+(k-111),
                    32=>"Space",19=>"Pause",45=>"Insert",46=>"Delete",20=>"CapsLock",
                    36=>"Home",35=>"End",33=>"PageUp",34=>"PageDown",145=>"ScrollLock",_=>null};
                if(main==null){
                    if(k==123)guide.Text="F12 由系统保留，请换一个按键。";
                    else if(k is not (16 or 17 or 18 or 91 or 92 or >=160 and <=165))
                        guide.Text="不支持此按键。请使用字母、数字、功能键，或从「更多」选择鼠标侧键。";
                    return;
                }
                var combo=new List<string>();
                foreach(var (vk,s) in new[]{(VirtualKey.Control,"Ctrl"),(VirtualKey.Menu,"Alt"),(VirtualKey.Shift,"Shift"),(VirtualKey.LeftWindows,"Win"),(VirtualKey.RightWindows,"Win")})
                    if(InputKeyboardSource.GetKeyStateForCurrentThread(vk).HasFlag(CoreVirtualKeyStates.Down)&&!combo.Contains(s))combo.Add(s);
                combo.Add(main);
                Set(string.Join("+",combo));
            };
            var options=new MenuFlyout();
            foreach(var (title,key) in new[]{("鼠标侧键 1","XButton1"),("鼠标侧键 2","XButton2"),("Tab","Tab")}){
                var item=new MenuFlyoutItem{Text=title};
                item.Click+=(_,_)=>Set(key);options.Items.Add(item);
            }
            var more=new DropDownButton{Content="更多",Flyout=options};
            AutomationProperties.SetName(more,titleText+"的更多按键");
            AutomationProperties.SetHelpText(more,titleText+"的鼠标侧键与 Tab 选项");
            var row=new Grid{ColumnSpacing=10};
            row.ColumnDefinitions.Add(new(){Width=new GridLength(74)});
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            var actions=Row(more,clear);
            Grid.SetColumn(field,1);Grid.SetColumn(actions,2);
            row.Children.Add(Text(titleText,14,true));row.Children.Add(field);row.Children.Add(actions);
            list.Children.Add(row);
        }
        CheckBindings();
        area.Children.Add(Card("按键录入","\uE765",list,Note("按住操作依赖机架实时反馈。断线或退出后，请检查音轨状态。单个字母或数字可能影响打字。")));
        var apps=Input("前台应用",r.apps,230,v=>{r.apps=v;Mark();CheckBindings();},500);
        apps.PlaceholderText="例如 game.exe, obs64.exe";
        area.Children.Add(Card("生效范围","\uE8A7",Split(apps,ApplicationPicker(apps)),
            Note("留空时全局生效。可选取已打开的应用，或用逗号分隔程序名。限定应用的按键和鼠标侧键仍会传给前台应用。")));
    }
    NumberBox Num(string title,int value,int min,int max,Action<int> setter){
        var field=new NumberBox{Header=title,Minimum=min,Maximum=max,Value=Math.Clamp(value,min,max),SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline,MinWidth=125,SmallChange=1};
        field.ValueChanged+=(_,e)=>{
            if(!double.IsFinite(e.NewValue)){field.Value=double.IsFinite(e.OldValue)?e.OldValue:min;return;}
            var v=(int)Math.Round(e.NewValue);
            setter(v);Mark();
            if(e.NewValue!=v)field.Value=v;
        };
        return field;
    }
    FrameworkElement Tint(string title,string value,Action<string> apply){
        var dot=new Border{Width=20,Height=20,CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(1),BorderBrush=new SolidColorBrush(Windows.UI.Color.FromArgb(145,149,149,149)),VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(0,0,0,6)};
        void Paint(string v){dot.Background=ColorValid(v)?new SolidColorBrush(Windows.UI.Color.FromArgb(255,Convert.ToByte(v[1..3],16),Convert.ToByte(v[3..5],16),Convert.ToByte(v[5..7],16))):null;}
        Paint(value);
        var input=Input(title,value,105,v=>{apply(v);Paint(v);Mark();},7);input.Width=105;
        return Row(dot,input);
    }
    bool overlayDetailsOpen;
    (Rule owner,string beforeMode,string beforeStyle,string mode,string style)? previousOverlay;
    void OverlayPage(){
        var r=ActiveRule;
        var ids=SpecialScreens.Concat(screens).Append(r.screen).Distinct().ToArray();
        string DisplayName(string id){
            int index=Array.IndexOf(screens,id);
            const string prefix=@"\\.\DISPLAY";
            string label=id.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)?"显示器 "+id[prefix.Length..]:id;
            return label+(index==0?" · 主屏":index<0?" · 未检测到":"");
        }
        var names=Placement.Concat(ids.Skip(SpecialScreens.Length).Select(DisplayName)).ToArray();
        var hint=Note("");
        var duration=Num("短暂显示 · 毫秒",r.duration,300,60000,v=>r.duration=v);
        CheckBox drag=null!,pass=null!;
        drag=Check("允许拖动",r.draggable,v=>{
            r.draggable=v;
            if(v){pass.IsChecked=false;r.through=false;}
            Mark();
        });
        pass=Check("鼠标穿透",r.through,v=>{
            r.through=v;
            if(v){drag.IsChecked=false;r.draggable=false;}
            Mark();
        });
        var anchor=Note("");
        NumberBox[] boxes=[Num("水平偏移 · px",r.x,0,8192,v=>r.x=v),Num("垂直偏移 · px",r.y,0,8192,v=>r.y=v),
            Num("字号 · px",r.size,12,64,v=>r.size=v),Num("圆角 · px",r.radius,0,128,v=>r.radius=v)];
        var board=new Grid{RowSpacing=5,ColumnSpacing=5,VerticalAlignment=VerticalAlignment.Center};
        for(int i=0;i<3;i++){board.ColumnDefinitions.Add(new());board.RowDefinitions.Add(new());}
        List<Button> btns=[];
        for(int i=0;i<9;i++){
            var j=i;
            var btn=new Button{Width=61,Height=33,Padding=new Thickness(0)};
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn,Anchors[i]);
            ToolTipService.SetToolTip(btn,Anchors[i]);
            Grid.SetRow(btn,i/3);Grid.SetColumn(btn,i%3);board.Children.Add(btn);btns.Add(btn);
            btn.Click+=(_,_)=>{if(r.position!=Positions[j]){r.position=Positions[j];Mark();Describe();}};
        }
        void Describe(){
            bool edge=r.style=="edge";
            duration.Visibility=r.mode=="brief"?Visibility.Visible:Visibility.Collapsed;
            drag.IsEnabled=!edge;
            pass.IsEnabled=!edge;
            pass.IsChecked=edge||r.through;
            drag.IsChecked=!edge&&r.draggable&&!r.through;
            boxes[0].IsEnabled=!edge&&(r.position.Contains("left")||r.position.Contains("right"));
            boxes[1].IsEnabled=!edge&&(r.position.Contains("top")||r.position.Contains("bottom"));
            boxes[2].Header=edge?"边框大小 (12–64)":"字号 · px";
            boxes[3].IsEnabled=!edge&&r.style!="icon";
            for(int i=0;i<btns.Count;i++){
                var b=btns[i];bool on=!edge&&Positions[i]==r.position;
                b.IsEnabled=!edge;b.Content=on?"●":"○";
                b.Style=on?(Style)Application.Current.Resources["AccentButtonStyle"]:null;
                AutomationProperties.SetHelpText(b,on?"已选中":"");
                if(on)anchor.Text="位置 · "+Anchors[i];
            }
            if(edge)anchor.Text=$"四周边框 · {r.size/4} px";
            string target=!SpecialScreens.Contains(r.screen)&&!screens.Contains(r.screen)?"未检测到指定显示器，暂用主屏。":"";
            string status=r.mode=="off"?"当前只可预览，保存后不显示。":!r.enabled?"规则已停用，仍可预览。":"预览不改变音轨状态。";
            hint.Text=target+status+(r.style switch{
                "list"=>"合并列表需使用相同的屏幕、位置、偏移、字号和交互选项。",
                "edge"=>"边框自动穿透鼠标，无法拖动。",_=>""
            });
        }
        var displays=Choice("显示器",names,Array.IndexOf(ids,r.screen),i=>{r.screen=ids[i];Mark();Describe();},140);
        bool applying=false;
        Button undo=null!;
        void ChangeSelection(string nextMode,string nextStyle){
            if(applying||r.mode==nextMode&&r.style==nextStyle)return;
            (r.mode,r.style)=(nextMode,nextStyle);
            previousOverlay=null;
            undo.IsEnabled=false;
            Mark();Describe();
        }
        var mode=Choice("显示时机",["静音时常驻","开启时常驻","始终显示","操作后短暂显示","仅异常时显示","不显示"],Array.IndexOf(Modes,r.mode),i=>ChangeSelection(Modes[i],r.style));
        var style=Choice("样式",["简洁胶囊","极简图标","详细卡片","多轨列表","屏幕边缘"],Array.IndexOf(Styles,r.style),i=>ChangeSelection(r.mode,Styles[i]),108);
        bool CanUndo()=>previousOverlay is {} p && p.owner==r && p.mode==r.mode && p.style==r.style;
        void SetPreset(string nextMode,string nextStyle,bool restore=false){
            if(r.mode==nextMode&&r.style==nextStyle)return;
            previousOverlay=restore?null:(r,r.mode,r.style,nextMode,nextStyle);
            (r.mode,r.style)=(nextMode,nextStyle);
            applying=true;
            try{
                mode.SelectedIndex=Array.IndexOf(Modes,r.mode);
                style.SelectedIndex=Array.IndexOf(Styles,r.style);
            }finally{applying=false;}
            undo.IsEnabled=CanUndo();
            Mark();Describe();
        }
        undo=Btn("撤销预设",()=>{
            if(CanUndo()&&previousOverlay is {} p)SetPreset(p.beforeMode,p.beforeStyle,true);
        });
        undo.IsEnabled=CanUndo();
        var presets=Row(Btn("静音常驻",()=>SetPreset("muted","pill")),
            Btn("操作后提示",()=>SetPreset("brief","pill")),Btn("边缘提醒",()=>SetPreset("muted","edge")),undo);
        boxes[2].ValueChanged+=(_,_)=>{if(r.style=="edge")anchor.Text=$"四周边框 · {r.size/4} px";};
        Describe();
        area.Children.Add(Card("浮窗预览","\uE8B9",presets,Split(displays,Row(mode,style)),duration,
            Split(hint,PreviewButtons())));
        var metrics=new Grid{ColumnSpacing=12,RowSpacing=8};
        for(int i=0;i<2;i++){metrics.ColumnDefinitions.Add(new());metrics.RowDefinitions.Add(new(){Height=GridLength.Auto});}
        for(int i=0;i<boxes.Length;i++){Grid.SetColumn(boxes[i],i%2);Grid.SetRow(boxes[i],i/2);metrics.Children.Add(boxes[i]);}
        area.Children.Add(Card("位置与大小","\uE740",Split(metrics,Col(anchor,board))));
        area.Children.Add(PageBar(Split(Note("拖动与鼠标穿透只能选一项，切换时自动调整。"),Row(drag,pass))));
        var details=Col(
            Row(Tint("静音",r.color,v=>r.color=v),Tint("开启",r.liveColor,v=>r.liveColor=v),Tint("异常",r.warnColor,v=>r.warnColor=v)),
            Note("颜色格式为 #RRGGBB，例如 #DC2626。"),
            Row(Num("不透明度 · %",r.opacity,20,100,v=>r.opacity=v),
                Check("始终置顶",r.topmost,v=>{r.topmost=v;Mark();}),Check("渐显动画",r.animate,v=>{r.animate=v;Mark();})),
            Check("尝试从录屏和直播中隐藏",r.excludeCapture,v=>{r.excludeCapture=v;Mark();}),
            Note("录屏隐藏取决于捕获方式，直播前请检查实际画面。"));
        area.Children.Add(PageBar(Foldout("颜色、透明度与录屏",details,overlayDetailsOpen,v=>overlayDetailsOpen=v)));
    }
    FrameworkElement? startupCard;
    ContentControl? startupActions;
    void LogPage(){
        BuildFeedback();
    }
    void AboutPage(){
        var v=typeof(App).Assembly.GetName().Version?.ToString(3);
        area.Children.Add(Card("StudioMute   "+v,"\uE720",
            Text(Portable?"Windows x64 · 便携版":"Windows x64 · 安装版"),
            Note("在本机或通过 SSH 控制 Studio One 混音器。虚拟 MIDI 仅传递控制消息。"),
            Note("安装版和便携版的配置分别保存。工程和音轨的识别取决于工程保存状态与当前远程分组。"),
            Row(Btn("向作者反馈",()=>Go(Logs),true),Btn("查看 GitHub 项目",()=>_=OpenProject(result)))));
    }
}
