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
    static Border PageBar(params UIElement[] rows)=>GlassCard(Col(rows));

    // Use available content width, not monitor width. Keep the same controls
    // and tab order when the navigation pane opens or the window is resized.
    static Grid FormColumns(double minimumWidth,params FrameworkElement[] fields){
        var grid=new Grid{ColumnSpacing=SectionGap,RowSpacing=ControlGap};
        foreach(var field in fields){
            field.VerticalAlignment=VerticalAlignment.Bottom;
            grid.Children.Add(field);
        }
        int previous=0;
        void Layout(double width){
            int count=Math.Clamp((int)((width+grid.ColumnSpacing)/(minimumWidth+grid.ColumnSpacing)),1,fields.Length);
            // Balance the last row; e.g. seven channels fit in 4+3 rather than 6+1.
            int rowCount=(fields.Length+count-1)/count;
            count=(fields.Length+rowCount-1)/rowCount;
            if(previous==count)return;
            previous=count;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for(int i=0;i<count;i++)grid.ColumnDefinitions.Add(new());
            for(int i=0;i<fields.Length;i++){
                if(i%count==0)grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
                // For 3 fields on 2 lines give the first field (display picker)
                // a full line; keep the remaining two selectors side by side.
                bool lead=fields.Length==3&&count==2;
                int slot=lead&&i>0?i+1:i;
                Grid.SetColumn(fields[i],slot%count);
                Grid.SetRow(fields[i],slot/count);
                Grid.SetColumnSpan(fields[i],lead&&i==0?2:1);
            }
        }
        Layout(0);
        grid.SizeChanged+=(_,e)=>Layout(e.NewSize.Width);
        return grid;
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
    string draftHost="";
    bool targetChosen;
    FrameworkElement RuleCard(Rule r){
        int idx=all.IndexOf(r);
        bool exclusive=r.group=="exclusive";
        string binding=r.song.Length>0?r.song+"   ·   按通道标识校验":"手动绑定";
        string link=r.tracks.Length==0?"":exclusive?"   ·   互斥":"   ·   联动";
        var label=Text(r.label,20,true);
        var target=Note($"{Channels(r)}{link}   ·   {binding}");
        var inspect=Btn("检查状态",()=>_=CheckRuleAsync(r));
        var toggle=Btn(exclusive?"轮换通道":"切换静音",()=>_=Run("toggle",r),true);
        var mute=Btn(r.tracks.Length==0?"静音":"全部静音",()=>_=Run("mute",r));
        var live=Btn(exclusive?"开启主通道":r.tracks.Length==0?"恢复声音":"全部恢复",()=>_=Run("live",r));
        var edit=Btn("编辑绑定",()=>EditBinding(r));
        if(focusCard==r){focusCard=null;FocusOnRender(edit);}
        var popup=Btn("浮窗",()=>EditRule(r,Overlay));
        var hint=Note("");
        foreach(var b in new[]{inspect,toggle,mute,live,edit,popup})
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
                !r.enabled?"":
                !connected?"等待后台反馈。若长时间未更新，请检查设备和机架。":
                status=="DISABLED"?"后台已停用此绑定，请核对配置。":
                known?"":
                r.tracks.Length>0?"未收到全部通道的反馈，请在机架中核对各通道。":
                "静音状态未确认。请先核对机架，切换静音可能会开启声音。";
            hint.Visibility=hint.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        });
        var actions=Row(Badge(idx),popup,edit);
        var controls=Split(Row(toggle,mute,live),inspect);
        controls.Visibility=r.enabled?Visibility.Visible:Visibility.Collapsed;
        var row=Col(Split(label,actions),Split(target,ConnectionAction(r)),
            controls,hint,GuidancePanel(r),ShortcutPanel(r));
        row.Spacing=7;
        return row;
    }


    readonly Dictionary<string,bool> deviceToolsExpanded=new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<Rule> confirmedTargets=[];
    Rule? editingRule;
    // Enabling LAN discovery can mark the form dirty before the first binding.
    // Do not create a second rule just because the discovery checkbox changed.
    const string DiscoveryPlaceholderId="1bcf7398-5f82-4e1a-9cf9-3d900eb91ed1";
    Rule? firstDraft;
    bool IsStarter=>loadError==null&&all.Count==1&&
        ((configVersion==null&&ActiveRule.id.Length==0)||ActiveRule.id==DiscoveryPlaceholderId)&&
        !ActiveRule.enabled&&editingRule==null&&!confirmedTargets.Contains(ActiveRule);
    void GoBinding(){
        editingRule=ActiveRule;
        focusBinding=ActiveRule;
        targetChosen=true;
        editingAddress=false;
        draftHost="";
        device=ActiveRule.host;

        Go(Desk);
    }
    void EditBinding(Rule r){
        selected=all.IndexOf(r);
        if(r.trackId.Length>0)shortcutRule=r;
        GoBinding();
    }
    void ConfirmTarget(Rule r){
        confirmedTargets.Add(r);
        shortcutRule=r;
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
            firstDraft=r=ActiveRule;
            r.id=Guid.NewGuid().ToString("D");
            // Only an unbound first draft inherits the selected computer.
            r.host=host;
            ClearTrack(r);
            confirmedTargets.Remove(r);
            r.enabled=false;
        }else{
            if(loadError!=null){result.Text=loadError;return;}
            if(all.Count>=32){result.Text="最多可添加 32 个通道绑定。";return;}
            r=new Rule{host=host,enabled=false,id=Guid.NewGuid().ToString("D"),
                label=$"绑定 {all.Count+1}",toggleKey=""};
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
    // Let WinUI animate the content and chevron and expose the native
    // ExpandCollapse pattern. Toggling does not rebuild the settings page.
    static StackPanel Foldout(string title,StackPanel content,bool expanded,Action<bool> store,string? accessible=null){
        var fold=new Expander{
            Header=Text(title,15,true),Content=content,IsExpanded=expanded,
            HorizontalAlignment=HorizontalAlignment.Stretch,
            HorizontalContentAlignment=HorizontalAlignment.Stretch,
            Padding=new Thickness(12),CornerRadius=new CornerRadius(8)
        };
        AutomationProperties.SetName(fold,accessible??title);
        fold.Expanding+=(_,_)=>store(true);
        fold.Collapsed+=(_,_)=>store(false);
        return Col(fold);
    }
    static bool HasStudioOne(string? info){
        var fields=info?.Split(" · ");
        return fields is {Length:>=4}&&fields[1].StartsWith("Studio One ",StringComparison.Ordinal);
    }
    void SelectTarget(string host,bool read=false){
        // Browsing a different machine never retargets an unsaved rule.
        // Keep that draft in its group and close only the old editor.
        if(editingRule!=null&&!editingRule.host.Equals(host,StringComparison.OrdinalIgnoreCase)){
            editingRule=null;
            focusBinding=null;
        }
        shortcutRule=null;
        device=host;
        targetChosen=true;
        int match=all.FindIndex(row=>row.host.Equals(host,StringComparison.OrdinalIgnoreCase));
        if(match>=0&&!ActiveRule.host.Equals(host,StringComparison.OrdinalIgnoreCase))selected=match;
        draftHost="";
        if(read)projects.Remove(host);
        Render();
        if(read)_=Run("tracks",new Rule{host=host});
    }
    Border TargetPicker(bool first){
        var line=new Grid{ColumnSpacing=SectionGap};
        line.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        line.ColumnDefinitions.Add(new());
        var title=Text("机架电脑",15,true);
        ToolTipService.SetToolTip(title,"运行 Studio One 的电脑");
        var picker=DevicePicker(first);
        Grid.SetColumn(picker,1);
        line.Children.Add(title);
        line.Children.Add(picker);
        var panel=Col(line);
        if(!first&&!targetChosen)panel.Children.Add(Note("选择机架电脑，查看这台电脑已绑定的通道。"));
        if(targetChosen&&editingRule==null&&!projects.ContainsKey(device)&&!deviceInfo.ContainsKey(device))
            panel.Children.Add(Note("点击刷新读取当前工程。更换工程请先在 Studio One 中打开并保存。"));
        if(targetChosen){
            var host=device;
            bool local=host==LocalKey;
            var info=deviceInfo.GetValueOrDefault(host);
            bool localStudio=local&&HasStudioOne(info);
            if(!projects.ContainsKey(host)&&info!=null){
                if(local&&!localStudio)panel.Children.Add(Note("本机未检测到 Studio One。请选择机架电脑，或安装后刷新。"));
                else if(!local)panel.Children.Add(Note(info));
            }
            if(localStudio){
                var share=Check("允许局域网内的 StudioMute 发现本机",advertise,v=>{advertise=v;Mark();});
                ToolTipService.SetToolTip(share,"保存后生效。远程控制仍需要 SSH 授权。");
                panel.Children.Add(share);
                var tools=Col(Note(info!),
                    Row(Btn("检查端口",()=>_=Run("setup")),Btn("配置持久端口",()=>_=Run("provision"),true)),
                    Note("配置需要管理员权限。卸载后保留端口。在 Studio One 添加 KORG nanoKONTROL 2，接收和发送均选 StudioMute B。"));
                panel.Children.Add(Foldout("设备设置",tools,deviceToolsExpanded.GetValueOrDefault(host,false),
                    v=>deviceToolsExpanded[host]=v,$"设备设置 {HostName(host)}"));
            }
        }
        return PageBar(panel);
    }
    void Dashboard(){
        setupDevice=null;
        confirmedTargets.RemoveWhere(r=>!all.Contains(r));
        if(editingRule!=null&&!all.Contains(editingRule))editingRule=null;
        bool first=IsStarter;
        area.Children.Add(TargetPicker(first));
        if(targetChosen&&projects.TryGetValue(device,out var project))
            area.Children.Add(PageBar(TrackList(device,project)));

        if(!first&&targetChosen){
            foreach(var binding in all.Where(item=>item.host.Equals(device,StringComparison.OrdinalIgnoreCase))){
                var body=ReferenceEquals(binding,editingRule)?BindingEditor(binding):RuleCard(binding);
                area.Children.Add(PageBar(body));
            }
        }
        AddStartupCard();
    }
    void AddStartupCard(){
        // The dashboard is rebuilt for edits, probes and device discovery. Read startup
        // settings once so those operations preserve the user's pending selection.
        if(startupCard==null){
            AutomationProperties.SetName(startupMode,"启动方式");
            AutomationProperties.SetName(startupRole,"登录后执行");
            ToolTipService.SetToolTip(startupMode,"启动方式");
            ToolTipService.SetToolTip(startupRole,"登录后执行");
            startupApply=Btn("应用",()=>_=StartupSettings(true),true);
            AutomationProperties.SetName(startupApply,"应用启动设置");
            var reload=Btn("重新读取",()=>_=StartupSettings(false));
            reload.Content=Icon("\uE72C");
            AutomationProperties.SetName(reload,"重新读取");
            ToolTipService.SetToolTip(reload,"重新读取启动设置");
            startupActions=new ContentControl{Content=Row(startupApply,reload),VerticalAlignment=VerticalAlignment.Center};
            var options=new Grid{ColumnSpacing=SectionGap};
            options.ColumnDefinitions.Add(new(){Width=new GridLength(2,GridUnitType.Star)});
            options.ColumnDefinitions.Add(new(){Width=new GridLength(3,GridUnitType.Star)});
            options.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            Grid.SetColumn(startupRole,1);
            Grid.SetColumn(startupActions,2);
            options.Children.Add(startupMode);
            options.Children.Add(startupRole);
            options.Children.Add(startupActions);
            AutomationProperties.SetLiveSetting(startupHint,Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
            startupCard=PageBar(InlineSection("开机自启动",startupHint,"\uE770"),options);
            _=StartupSettings(false);
        }
        area.Children.Add(startupCard);
    }
    static void ClearTrack(Rule r){
        r.song="";r.trackId="";r.tracks=[];r.group="all";
    }
    static Grid InlineField(string label,FrameworkElement field){
        var row=new Grid{ColumnSpacing=ControlGap};
        row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        row.ColumnDefinitions.Add(new());
        row.Children.Add(Text(label));
        Grid.SetColumn(field,1);
        row.Children.Add(field);
        return row;
    }
    static string DefaultRuleName(Rule r)=>TruncateLabel(r.song,48)+$" · 通道 {r.track:00}";
    FrameworkElement BindingEditor(Rule r){
        var name=Input("显示名称",r.label,100,v=>{r.label=v;Mark();},64);
        name.Header=null;
        AutomationProperties.SetName(name,"显示名称");

        name.PlaceholderText=r.trackId.Length>0?DefaultRuleName(r):"例如：变声人声、直播伴奏";
        ToolTipService.SetToolTip(name,"用于控制面板和浮窗，不会修改 Studio One 中的通道名称。");
        var enable=new CheckBox{Content="启用控制",IsChecked=r.enabled};
        ToolTipService.SetToolTip(enable,"启用后，面板和快捷键可控制所选通道。勾选本身不会静音。");
        enable.Click+=(_,_)=>{
            if(enable.IsChecked==true&&!r.enabled&&!confirmedTargets.Contains(r)&&r.trackId.Length==0){
                enable.IsChecked=false;result.Text="请先核对并确认主通道。";return;
            }
            r.enabled=enable.IsChecked==true;Mark();
        };
        if(focusBinding==r){focusBinding=null;FocusOnRender(name);}
        var done=Btn("返回列表",()=>{editingRule=null;focusCard=r;Render();});
        done.Content=Row(Icon("\uE72B",14),Text("返回列表"));
        AutomationProperties.SetName(done,"返回列表");
        ToolTipService.SetToolTip(done,"返回控制面板，保留未保存的编辑");
        var clone=Btn("复制",()=>{selected=all.IndexOf(r);CopyBinding();});clone.IsEnabled=all.Count<32;
        var remove=Btn("移除",()=>{selected=all.IndexOf(r);RemoveRule();});
        enable.VerticalAlignment=VerticalAlignment.Bottom;
        var snapshot=projects.GetValueOrDefault(r.host);
        bool verified=snapshot is {verified:true,bankSize:>=0 and <=8};
        var strips=verified?snapshot!.tracks.Where(x=>x.index is >=1 and <=8).OrderBy(x=>x.index).ToArray():Array.Empty<Track>();
        string Caption(int number){
            var strip=strips.FirstOrDefault(x=>x.index==number);
            if(strip==null)return verified?$"{number:00} · 当前工程无此通道":$"位置 {number:00} · 未核验";
            var label=string.IsNullOrWhiteSpace(strip.name)?"未命名":strip.name;
            return $"{number:00} · {label}（{strip.input} → {strip.output}）";
        }
        var current=strips.FirstOrDefault(x=>x.index==r.track&&x.id==r.trackId);
        string detail=r.trackId.Length>0?$"绑定工程：{r.song} · {(current!=null&&snapshot!.song==r.song?Caption(r.track):Channels(r))}":
            verified?$"按位置控制 · 当前工程：{snapshot!.song}":"按位置控制 · 未绑定工程";
        var content=Col(Split(InlineSection("Studio One 对应通道控制",Note(detail)),Row(clone,remove,done)),
            Split(InlineField("显示名称",name),enable));
        void EditManual(int primary,IEnumerable<int> extra,string action){
            if(!r.ChangeManualScope(primary,extra,action))return;
            confirmedTargets.Remove(r);
            Mark();
            Render();
            result.Text="绑定范围已更改。请核对全部通道和联动方式，重新确认后启用控制。";
        }
        if(r.trackId.Length>0){
            content.Children.Add(Split(Note("切换工程或通道不匹配时停止控制。"),Btn("改为按位置控制",()=>{
                ClearTrack(r);confirmedTargets.Remove(r);r.enabled=false;Mark();Render();
                if(!verified)_=Run("tracks",new Rule{host=r.host});
            })));
        }else{
            // Never turn a sparse bank into a dense list of channel numbers.
            var numbers=verified?strips.Select(x=>x.index).ToArray():Enumerable.Range(1,8).ToArray();
            bool valid=numbers.Contains(r.track)&&r.tracks.All(numbers.Contains);
            var manual=new ComboBox{Header=verified?"主通道":"控制器位置",ItemsSource=numbers.Select(Caption).ToArray(),
                SelectedIndex=Array.IndexOf(numbers,r.track),MinWidth=120,PlaceholderText="请选择主通道",
                HorizontalAlignment=HorizontalAlignment.Stretch};
            manual.SelectionChanged+=(_,_)=>{
                if(manual.SelectedIndex>=0&&manual.SelectedIndex<numbers.Length)
                    EditManual(numbers[manual.SelectedIndex],r.tracks,r.group);
            };
            var group=Choice("联动方式",["同时控制","互斥切换"],r.group=="exclusive"?1:0,
                i=>EditManual(r.track,r.tracks,i==1?"exclusive":"all"),120);
            group.IsEnabled=r.tracks.Length>0;
            var extras=new List<FrameworkElement>();
            foreach(var n in numbers.Concat(r.tracks).Distinct().Where(t=>t!=r.track)){
                var caption=Caption(n);
                var check=Check(caption,r.tracks.Contains(n),v=>{
                    EditManual(r.track,v?r.tracks.Append(n):r.tracks.Where(t=>t!=n),r.group);
                });
                check.MinWidth=50;
                ToolTipService.SetToolTip(check,caption);
                AutomationProperties.SetName(check,$"附加通道 {caption}");
                extras.Add(check);
            }
            content.Children.Add(Note(verified
                ?"名称来自已保存的工程。按位置控制只认编号，切换工程或重排后请重新核对。"
                :"01–08 是控制器的 8 个位置，不代表工程有 8 个通道。请核对分组，或刷新读取工程。"));
            content.Children.Add(FormColumns(235,manual,group));
            if(extras.Count>0){
                content.Children.Add(Note("附加通道（可选）"));
                content.Children.Add(FormColumns(220,extras.ToArray()));
            }
            if(!valid)content.Children.Add(Note("当前分组没有部分已选通道，请重新选择主通道或取消无效的附加通道。"));
            var confirm=Btn(confirmedTargets.Contains(r)?"再次确认手动通道":"确认手动通道",()=>{
                ConfirmTarget(r);Mark();Render();
                result.Text=$"已确认 {HostName(r.host)} · {Channels(r)} · {(r.group=="exclusive"?"互斥切换":"同时控制")}。可启用控制。";
            });confirm.IsEnabled=valid&&loadError==null;content.Children.Add(confirm);
        }
        // Single fresh draft only. Choosing a strip must never register a
        // shortcut by itself or silently commit other edits.
        var activate=Btn("启用并保存",()=>{
            if(busy||closing||confirming||(configVersion!=null&&firstDraft!=r)||loadError!=null||
               all.Count!=1||ActiveRule!=r||!confirmedTargets.Contains(r)||r.enabled)return;
            enable.IsChecked=true;
            r.enabled=true;
            Mark();
            _=Run("save");
        },true);
        ToolTipService.SetToolTip(activate,"保存绑定并启用通道控制。未设置快捷键时可使用面板控制。");
        var hint=Note("");
        void UpdateNextStep(){
            bool quick=(configVersion==null||firstDraft==r)&&all.Count==1&&confirmedTargets.Contains(r)&&!r.enabled;
            activate.Visibility=quick?Visibility.Visible:Visibility.Collapsed;
            var keys=ShortcutSummary(r);
            hint.Text=!confirmedTargets.Contains(r)&&r.trackId.Length==0?"确认主通道，或刷新工程后选择通道。":
                quick?(keys.Length==0?"点击「启用并保存」。快捷键可选。":keys):
                !r.enabled?"核对目标后勾选「启用控制」，再保存。":
                keys.Length==0?"保存后可使用控制面板。":keys;
        }
        refreshers.Add(UpdateNextStep);

        if(TargetBound(r)){
            if(shortcutRule!=r)content.Children.Add(ConnectionAction(r));
            content.Children.Add(ShortcutPanel(r));
        }
        content.Children.Add(Split(hint,Row(Btn("浮窗",()=>EditRule(r,Overlay)),activate)));
        return content;
    }
    // A fresh read opens the new snapshot. Ordinary re-renders retain its
    // disclosure state without holding on to obsolete song data.
    sealed class TrackDisclosure { public bool Open=true; }
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Snapshot,TrackDisclosure> trackDisclosures=new();
    FrameworkElement TrackList(string host,Snapshot project){
        var state=trackDisclosures.GetValue(project,static _=>new TrackDisclosure());
        var rows=Col();
        string? blocked=!project.verified
            ? host==LocalKey
                ?"请在 Studio One 打开并保存目标工程，然后重新检查。"
                :$"请在 {HostName(host)} 打开 StudioMute，保留托盘后台。确认 Studio One 已打开并保存目标工程，再回到这里重新检查。"
            :project.bankSize>8?"当前控制器分组超过 8 个通道。请在 Studio One 调整分组并保存工程。"
            :!project.tracks.Any(t=>t.index is >=1 and <=8)?"没有可绑定的通道。请检查隐藏设置并保存工程。":null;
        if(blocked!=null){
            var heading=!project.verified?$"尚未确认当前工程 · 最近保存的是「{project.song}」":$"暂时无法绑定 · {project.song}";
            var retry=Btn("重新检查",()=>_=Run("tracks",new Rule{host=host}),true);
            rows.Children.Add(Split(Col(Text(heading,16,true),Note(blocked)),retry));
            if(project.tracks.Length>0){
                var detail=string.Join(Environment.NewLine,project.tracks.Select(t=>$"{t.index:00}   {t.name}   ·   {t.input} → {t.output}"));
                rows.Children.Add(new Expander{Header="查看已保存的通道（只读）",HorizontalAlignment=HorizontalAlignment.Stretch,
                    Content=new ScrollViewer{MaxHeight=195,Content=Note(detail)}});
            }
            return rows;
        }
        rows.Children.Add(Note("按输入和输出选择通道。要切换工程，请在 Studio One 中打开并保存其他工程，再点刷新。"));
        var target=editingRule!=null&&editingRule.host.Equals(host,StringComparison.OrdinalIgnoreCase)?editingRule:null;
        if(target!=null&&target.song.Length>0&&target.song!=project.song){
            rows.Children.Add(Note($"当前工程与「{target.song}」不同。选择通道将新增绑定，原绑定保持不变。"));
            target=null;
        }
        if(target!=null)rows.Children.Add(Note($"正在编辑「{target.label}」。选择其他通道会替换原绑定，清除附加通道并停用此绑定。"));
        // Do not construct hundreds of disabled WinUI button rows for hidden
        // tracks. Keep routing details available separately for inspection.
        foreach(var tr in project.tracks.Where(t=>t.index is >=1 and <=8).OrderBy(t=>t.index)){
            var chosen=all.Where(r=>r.host.Equals(host,StringComparison.OrdinalIgnoreCase)&&r.song==project.song&&r.trackId==tr.id&&r.track==tr.index).ToArray();
            bool same=target!=null&&chosen.Contains(target);
            var num=tr.index.ToString("00");
            var action=same?"已绑定":target!=null?"绑定此通道":IsStarter?"选择通道":"新增绑定";
            var bind=Btn(action,()=>{
                state.Open=false;
                if(target==null){CreateDeviceRule(host,tr,project);return;}
                ClearTrack(target);target.track=tr.index;target.trackId=tr.id;target.song=project.song;
                target.enabled=false;
                ConfirmTarget(target);Mark();EditBinding(target);
            });
            if(IsStarter)bind.Style=(Style)Application.Current.Resources["AccentButtonStyle"];
            bind.IsEnabled=!same&&project.verified&&project.bankSize<=8&&tr.index is >=1 and <=8&&!string.IsNullOrWhiteSpace(tr.id)&&!string.IsNullOrWhiteSpace(project.song)&&(target!=null||all.Count<32)&&loadError==null;
            var source=string.IsNullOrWhiteSpace(tr.input)?"未识别输入":tr.input;
            var output=string.IsNullOrWhiteSpace(tr.output)?"未识别输出":tr.output;
            AutomationProperties.SetName(bind,$"{action} {HostName(host)} {num} {tr.name}");
            AutomationProperties.SetHelpText(bind,$"{num} {tr.name}，输入 {source}，输出 {output}，{(target==null?"新绑定":target.label)}");
            var channelName=Text(TruncateLabel(tr.name,64),15,true);
            channelName.TextTrimming=TextTrimming.CharacterEllipsis;
            channelName.TextWrapping=TextWrapping.NoWrap;
            ToolTipService.SetToolTip(channelName,tr.name);
            var channel=new Grid{ColumnSpacing=4};
            channel.ColumnDefinitions.Add(new(){Width=new GridLength(24)});
            channel.ColumnDefinitions.Add(new());
            channel.Children.Add(Text(num,14,true));
            Grid.SetColumn(channelName,1);
            channel.Children.Add(channelName);
            var labels=Col(FormColumns(150,channel,Note($"{source} → {output}")));
            labels.Spacing=3;
            if(chosen.Length>0)labels.Children.Add(Note($"已绑定 {string.Join("、",chosen.Select(r=>r.label))}"));
            rows.Children.Add(Split(labels,chosen.Length==1?Row(Badge(all.IndexOf(chosen[0])),bind):bind));
        }
        var unavailable=project.tracks.Where(t=>t.index is <1 or >8).ToArray();
        if(unavailable.Length>0){
            var lines=unavailable.Select(t=>$"{(t.index==0?"隐藏":t.index.ToString("00"))}   {t.name}   ·   {t.input} → {t.output}");
            var details=Note(string.Join(Environment.NewLine,lines));details.IsTextSelectionEnabled=true;
            rows.Children.Add(new Expander{
                Header=$"隐藏或超出分组的通道 · {unavailable.Length}",
                HorizontalAlignment=HorizontalAlignment.Stretch,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Content=new ScrollViewer{MaxHeight=210,Content=details}
            });
        }
        var title=$"Studio One 当前工程 · {project.song}";
        var machine=Note(HostName(host));
        machine.MaxWidth=190;
        machine.TextWrapping=TextWrapping.NoWrap;
        machine.TextTrimming=TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(machine,HostName(host));
        var fold=new Expander{
            Header=Split(Text(title,16,true),machine),Content=rows,IsExpanded=state.Open,
            HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,
            Padding=new Thickness(12),CornerRadius=new CornerRadius(8)
        };
        AutomationProperties.SetName(fold,$"{HostName(host)} 的 Studio One 当前工程 · {project.song}");
        fold.Expanding+=(_,_)=>state.Open=true;
        fold.Collapsed+=(_,_)=>state.Open=false;
        return fold;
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
    static string ActionTitle(Rule r,int i)=>r.group=="exclusive"&&i==0?"轮换通道":KeyTitles[i];
    (Rule rule,int index,string key,bool external)? focusedConflict;
    bool FocusShortcutConflict(string error){
        // Rust reports either a Windows registration conflict or two overlapping rules.
        var match=System.Text.RegularExpressions.Regex.Match(error,
            @"快捷键冲突 ([^（：\r\n]{1,128})(?:（(?:绑定|规则) (\d+)）|：(?:绑定|规则) \d+ 和 (\d+))");
        if(!match.Success)return false;
        bool external=match.Groups[2].Success;
        if(!int.TryParse(match.Groups[external?2:3].Value,out var number)||number<1||number>all.Count)return false;
        var rule=all[number-1];
        string key=KeyIdentity(match.Groups[1].Value);
        int index=Array.FindLastIndex(rule.Keys().ToArray(),value=>KeyIdentity(value)==key);
        if(index<0)return false;
        selected=number-1;
        focusedConflict=(rule,index,key,external);
        shortcutRule=rule;
        device=rule.host;targetChosen=true;draftHost="";editingAddress=false;
        Go(Desk);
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
    // Reserve the title's width and wrap only the supporting text on narrow windows.
    static Grid InlineSection(string title,TextBlock detail,string? glyph=null){
        var grid=new Grid{ColumnSpacing=SectionGap};
        grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        grid.ColumnDefinitions.Add(new());
        var label=Text(title,17,true);
        grid.Children.Add(glyph==null?label:Row(Icon(glyph),label));
        Grid.SetColumn(detail,1);
        grid.Children.Add(detail);
        return grid;
    }
    StackPanel ShortcutEditor(Rule r){
        var list=Col();
        const string idle="点击录入 · Backspace 清空 · Esc 结束";
        var guide=Note(idle);
        AutomationProperties.SetLiveSetting(guide,Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);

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

            suggested=suggestedIndex>=0?SuggestKey():null;
            suggestionRow.Visibility=suggested==null?Visibility.Collapsed:Visibility.Visible;
            if(suggested!=null){
                suggestion.Text=$"建议「{ActionTitle(r,suggestedIndex)}」用 {suggested}。保存时检查占用。";
                AutomationProperties.SetHelpText(apply,suggestion.Text);
            }
        }
        list.Children.Add(warning);
        list.Children.Add(suggestionRow);
        var layout=new Grid{ColumnSpacing=20,RowSpacing=7};
        layout.ColumnDefinitions.Add(new());
        layout.ColumnDefinitions.Add(new());
        for(int i=0;i<6;i++)layout.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var rows=new List<Grid>();
        Action<string>[] assign=[v=>r.toggleKey=v,v=>r.muteKey=v,v=>r.liveKey=v,v=>r.holdMuteKey=v,v=>r.holdLiveKey=v];
        for(int i=0;i<values.Length;i++){
            var n=i;
            var field=new TextBox{PlaceholderText="未设置",Text=values[i],MinWidth=100,IsReadOnly=true};
            fields.Add(field);
            string titleText=ActionTitle(r,n);
            AutomationProperties.SetName(field,titleText);
            var clear=new Button{Content=Icon("\uE894"),VerticalAlignment=VerticalAlignment.Bottom,CornerRadius=new CornerRadius(6)};
            ToolTipService.SetToolTip(clear,"清空"+titleText+"快捷键");
            clear.Click+=(_,_)=>Set("");
            clear.Visibility=values[i].Length>0?Visibility.Visible:Visibility.Collapsed;
            AutomationProperties.SetName(clear,"清空"+titleText+"快捷键");
            AutomationProperties.SetHelpText(clear,"清空"+titleText+"快捷键");
            void Set(string v){
                if(field.Text!=v){
                    field.Text=values[n]=v;assign[n](v);clear.Visibility=v.Length>0?Visibility.Visible:Visibility.Collapsed;Mark();
                    CheckBindings();
                }
                if(field.FocusState!=FocusState.Unfocused)
                    guide.Text=$"正在录入「{titleText}」 · "+(v.Length==0?"已清空":v)+"，按 Esc 结束。";
            }
            setters.Add(Set);
            if(conflict is {} target&&target.rule==r&&target.index==n){
                field.Loaded+=(_,_)=>field.DispatcherQueue.TryEnqueue(()=>{
                    if(!closing&&field.IsLoaded&&page==Desk&&r==shortcutRule){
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
            var more=new Button{Content=Icon("\uE712",14),Flyout=options,Width=32,Height=32,Padding=new Thickness(0)};
            ToolTipService.SetToolTip(more,"鼠标侧键或 Tab");
            clear.Width=clear.Height=32;clear.Padding=new Thickness(0);
            AutomationProperties.SetName(more,titleText+"的更多按键");
            AutomationProperties.SetHelpText(more,titleText+"的鼠标侧键与 Tab 选项");
            var row=new Grid{ColumnSpacing=10};
            row.ColumnDefinitions.Add(new(){Width=new GridLength(74)});
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            var actions=Row(more,clear);actions.Spacing=4;
            Grid.SetColumn(field,1);Grid.SetColumn(actions,2);
            row.Children.Add(Text(titleText,14,true));row.Children.Add(field);row.Children.Add(actions);
            rows.Add(row);
            layout.Children.Add(row);
        }
        layout.Children.Add(guide);
        bool? wide=null;
        void ArrangeKeys(double width){
            bool two=width>=664;
            if(wide==two)return;
            wide=two;
            for(int i=0;i<rows.Count;i++){
                int slot=i==0?0:i+1;
                Grid.SetRow(rows[i],two?slot/2:i);
                Grid.SetColumn(rows[i],two?slot%2:0);
                Grid.SetColumnSpan(rows[i],two?1:2);
            }
            Grid.SetColumn(guide,two?1:0);
            Grid.SetRow(guide,two?0:5);
            Grid.SetColumnSpan(guide,two?1:2);
        }
        ArrangeKeys(0);
        layout.SizeChanged+=(_,e)=>ArrangeKeys(e.NewSize.Width);
        list.Children.Add(layout);
        CheckBindings();
        var editor=Col(list,Note("按住操作依赖实时反馈，断线后请检查通道。单键可能影响打字。"));
        editor.Spacing=7;list.Spacing=6;
        var apps=Input("前台应用",r.apps,230,v=>{r.apps=v;Mark();CheckBindings();},500);
        apps.PlaceholderText="例如 game.exe, obs64.exe";
        var scope=Col(Split(apps,ApplicationPicker(apps)),
            Note("留空时全局生效。多个程序名用逗号分隔，限定后按键仍会传给前台应用。"));
        editor.Children.Add(Foldout("生效范围",scope,r.apps.Length>0,_=>{}));
        return editor;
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
        var input=Input(title,value,105,v=>{apply(v);Paint(v);Mark();},7);
        input.PlaceholderText="#RRGGBB";
        ToolTipService.SetToolTip(input,"输入十六进制颜色，例如 #DC2626");
        AutomationProperties.SetHelpText(input,"颜色格式为 #RRGGBB，例如 #DC2626");
        var colorField=Split(input,dot);
        colorField.ColumnSpacing=8;
        return colorField;
    }
    bool overlayDetailsOpen;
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
        var interactions=Split(Note("拖动与鼠标穿透互斥。预览结束自动保存位置，有其他修改时请一起保存。"),Row(drag,pass));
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
            // The screen border has a fixed position and always passes clicks
            // through. Keep the user's settings when switching back to a card.
            interactions.Visibility=board.Visibility=boxes[0].Visibility=boxes[1].Visibility=
                edge?Visibility.Collapsed:Visibility.Visible;
            pass.IsChecked=edge||r.through;
            drag.IsChecked=!edge&&r.draggable&&!r.through;
            boxes[0].IsEnabled=!edge&&(r.position.Contains("left")||r.position.Contains("right"));
            boxes[1].IsEnabled=!edge&&(r.position.Contains("top")||r.position.Contains("bottom"));
            boxes[2].Header=edge?"边框大小 (12–64)":"字号 · px";
            boxes[3].Visibility=edge||r.style=="icon"?Visibility.Collapsed:Visibility.Visible;
            for(int i=0;i<btns.Count;i++){
                var b=btns[i];bool on=!edge&&Positions[i]==r.position;
                b.IsEnabled=!edge;b.Content=on?"●":"○";
                b.Style=on?(Style)Application.Current.Resources["AccentButtonStyle"]:null;
                AutomationProperties.SetHelpText(b,on?"已选中":"");
                if(on)anchor.Text="位置 · "+Anchors[i];
            }
            if(edge)anchor.Text=$"四周边框 · {r.size/4} px";
            string target=!SpecialScreens.Contains(r.screen)&&!screens.Contains(r.screen)?"未检测到指定显示器，暂用主屏。":"";
            string status=r.mode=="off"?"仅预览，保存后不显示。":!r.enabled?"控制已停用，仍可预览。":"预览不会切换静音。";
            hint.Text=target+status+(r.style switch{
                "list"=>"合并列表需保持屏幕、位置、偏移、字号、圆角、不透明度、动画和交互设置一致。",
                "edge"=>"边框自动穿透鼠标，无法拖动。",_=>""
            });
        }
        var displays=Choice("显示器",names,Array.IndexOf(ids,r.screen),i=>{r.screen=ids[i];Mark();Describe();},140);
        var mode=Choice("显示时机",["静音时常驻","开启时常驻","始终显示","操作后短暂显示","仅异常时显示","不显示"],Array.IndexOf(Modes,r.mode),i=>{r.mode=Modes[i];Mark();Describe();});
        var style=Choice("样式",["简洁胶囊","极简图标","详细卡片","多轨列表","屏幕边缘"],Array.IndexOf(Styles,r.style),i=>{r.style=Styles[i];Mark();Describe();},108);
        var refresh=Btn("刷新显示器",()=>_=Discover());
        refresh.Content=Icon("\uE72C",15);
        refresh.Width=refresh.Height=32;
        refresh.Padding=new Thickness(0);
        AutomationProperties.SetName(refresh,"刷新显示器");
        ToolTipService.SetToolTip(refresh,"刷新显示器");
        var screen=Split(displays,refresh);
        screen.ColumnSpacing=6;
        boxes[2].ValueChanged+=(_,_)=>{if(r.style=="edge")anchor.Text=$"四周边框 · {r.size/4} px";};
        Describe();
        area.Children.Add(PageBar(Split(InlineSection("浮窗预览",hint),PreviewButton()),
            FormColumns(184,screen,mode,style),duration));
        var metrics=new Grid{ColumnSpacing=SectionGap,RowSpacing=ControlGap};
        for(int i=0;i<2;i++){metrics.ColumnDefinitions.Add(new());metrics.RowDefinitions.Add(new(){Height=GridLength.Auto});}
        for(int i=0;i<boxes.Length;i++){Grid.SetColumn(boxes[i],i%2);Grid.SetRow(boxes[i],i/2);metrics.Children.Add(boxes[i]);}
        area.Children.Add(PageBar(InlineSection("位置与大小",anchor,"\uE740"),Split(metrics,board),interactions));
        var details=Col(
            FormColumns(146,Tint("静音",r.color,v=>r.color=v),Tint("开启",r.liveColor,v=>r.liveColor=v),Tint("异常",r.warnColor,v=>r.warnColor=v)),
            Split(Num("不透明度 · %",r.opacity,20,100,v=>r.opacity=v),
                Row(Check("始终置顶",r.topmost,v=>{r.topmost=v;Mark();}),Check("渐显动画",r.animate,v=>{r.animate=v;Mark();}))),
            Split(Note("隐藏效果取决于捕获方式，直播前请检查实际画面。"),
                Check("尝试从录屏和直播中隐藏",r.excludeCapture,v=>{r.excludeCapture=v;Mark();})));
        area.Children.Add(PageBar(Foldout("颜色、透明度与录屏",details,overlayDetailsOpen,v=>overlayDetailsOpen=v)));
    }
    FrameworkElement? startupCard;
    ContentControl? startupActions;
    void LogPage(){
        BuildFeedback();
    }
    void AboutPage(){
        var v=typeof(App).Assembly.GetName().Version?.ToString(3);
        area.Children.Add(PageBar(InlineSection("StudioMute   "+v,Note(Portable?"Windows x64 · 便携版":"Windows x64 · 安装版"),"\uE720"),
            Note("在本机或通过 SSH 控制 Studio One 混音器。虚拟 MIDI 仅传递控制消息。"),
            Note("安装版和便携版分别保存配置。"),
            Row(Btn("向作者反馈",()=>Go(Logs),true),Btn("查看 GitHub 项目",()=>_=OpenProject(result)))));
    }
}
