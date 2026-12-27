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
    void FocusOnRender(Control control,bool scroll=true){
        dashboardDestination=control;
        control.Loaded+=(_,_)=>control.DispatcherQueue.TryEnqueue(()=>{
            if(closing||page!=Desk||control!=dashboardDestination||!control.IsLoaded)return;
            dashboardDestination=null;
            control.Focus(FocusState.Programmatic);
            if(scroll)control.StartBringIntoView();
        });
    }
    Rule? focusBinding,focusCard;
    string draftHost="";
    bool targetChosen;
    ToggleSwitch RuleSwitch(Rule r){
        var toggle=new ToggleSwitch{IsOn=TargetBound(r)&&r.enabled,IsEnabled=TargetBound(r),
            OffContent="未启用",OnContent="已启用",MinWidth=0,VerticalAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(toggle,"启用控制 "+r.label);
        ToolTipService.SetToolTip(toggle,"可同时启用多条控制。保存更改后生效，不会立即切换声音。");
        toggle.Toggled+=(_,_)=>{
            if(toggle.IsOn==r.enabled)return;
            if(busy||confirming||closing||loadError!=null||!TargetBound(r)||!all.Contains(r)){
                toggle.IsOn=r.enabled;
                return;
            }
            r.enabled=toggle.IsOn;
            Mark();
        };
        return toggle;
    }
    static Button ActionLabel(Button button,string glyph){
        var title=(string)button.Content;
        AutomationProperties.SetName(button,title);
        button.Content=Row(Icon(glyph,14),Text(title));
        button.VerticalAlignment=VerticalAlignment.Center;
        return button;
    }
    static Grid DetailActions(FrameworkElement detail,FrameworkElement tools,double minimum=540){
        var grid=Split(detail,tools);
        grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
        grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
        grid.SizeChanged+=(_,e)=>{
            bool wrap=e.NewSize.Width<minimum;
            Grid.SetColumn(tools,wrap?0:1);
            Grid.SetRow(tools,wrap?1:0);
            Grid.SetColumnSpan(tools,wrap?2:1);
            Grid.SetColumnSpan(detail,wrap?2:1);
            grid.RowSpacing=wrap?6:0;
        };
        return grid;
    }
    FrameworkElement RuleCard(Rule r){
        int idx=all.IndexOf(r);
        bool exclusive=r.group=="exclusive";
        bool bound=TargetBound(r);

        var label=Text(string.IsNullOrWhiteSpace(r.label)?DefaultRuleName(r):r.label,17,true);
        label.TextWrapping=TextWrapping.NoWrap;
        label.TextTrimming=TextTrimming.CharacterEllipsis;
        var target=Note(bound?ControlSummary(r):"旧版只保存了编号。请重新选择工程中的通道后启用。");
        var inspect=ActionLabel(Btn("检查状态",()=>_=CheckRuleAsync(r)),"\uE9D9");
        var toggle=ActionLabel(Btn(exclusive?"轮换通道":"切换静音",()=>_=Run("toggle",r),true),"\uE8AB");
        var mute=ActionLabel(Btn(r.tracks.Length==0?"静音":"全部静音",()=>_=Run("mute",r)),"\uE74F");
        var live=ActionLabel(Btn(exclusive?"开启主通道":r.tracks.Length==0?"恢复声音":"全部恢复",()=>_=Run("live",r)),"\uE767");
        var edit=ActionLabel(new Button{Content="编辑",CornerRadius=new CornerRadius(6)},"\uE70F");
        if(focusCard==r){focusCard=null;FocusOnRender(edit);}
        var hint=Note("");
        void DescribeActions(){
            foreach(var b in new[]{inspect,toggle,mute,live,edit})
                AutomationProperties.SetHelpText(b,$"{label.Text}，{HostName(r.host)}，{Channels(r)}");
        }
        DescribeActions();
        ToolTipService.SetToolTip(label,label.Text);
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
                dirty?"":
                !r.enabled?"":
                !connected?"等待后台反馈。若长时间未更新，请检查设备和机架。":
                status=="DISABLED"?"后台未启用这组控制。请检查设置后重新应用。":
                known?"":
                r.tracks.Length>0?"未收到全部通道的反馈，请在机架中核对各通道。":
                "还不知道通道是否静音。请先点「检查状态」，直接切换可能开启声音。";
            hint.Visibility=hint.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        });
        var controls=DetailActions(Row(toggle,mute,live),inspect);
        var title=new Grid{MinHeight=40};
        label.Margin=new Thickness(10,0,0,0);
        title.Children.Add(label);
        var enable=RuleSwitch(r);
        var heading=Split(title,Row(enable,edit));
        var targetLine=new Grid{ColumnSpacing=6};
        targetLine.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        targetLine.ColumnDefinitions.Add(new());
        targetLine.Children.Add(Icon("\uE8FD",14));
        Grid.SetColumn(target,1);targetLine.Children.Add(target);
        var info=Col(Split(targetLine,Badge(idx)),controls,hint,GuidancePanel(r));
        var row=Col(heading);
        row.Spacing=0;
        EditorReveal? reveal=null;
        TextBox? nameBox=null;
        Action? refreshDetails=null;
        bool collapsing=false;
        edit.Click+=(_,_)=>ToggleEditor();
        refreshers.Add(()=>controls.Visibility=bound&&r.enabled&&!dirty?Visibility.Visible:Visibility.Collapsed);

        void SetEditing(bool open){
            string text=open?"收起":"编辑";
            edit.Content=Row(Icon(open?"\uE70E":"\uE70F",14),Text(text));
            AutomationProperties.SetName(edit,text);
            ToolTipService.SetToolTip(edit,open?"收起编辑区，保留未保存的修改":"编辑名称、通道和快捷键");
            ToolTipService.SetToolTip(label,label.Text);
        }
        void OpenEditor(bool focus){
            var name=nameBox=RuleNameBox(r);
            if(focus)FocusOnRender(name,!row.IsLoaded);
            label.IsHitTestVisible=false;
            title.Children.Add(name);
            SetEditing(true);
            var details=Col(info,BindingDetails(r,enable,row.ActualWidth,out refreshDetails));
            details.Padding=new Thickness(0,5,0,0);
            reveal=new EditorReveal(details,name,label,focus,()=>windowsUi.AnimationsEnabled);
            row.Children.Add(reveal.View);
        }
        void ToggleEditor(){
            if(closing||busy||confirming||collapsing||!row.IsLoaded||!all.Contains(r))return;
            if(reveal is {} active){
                var details=active.View;
                if(!details.IsLoaded)return;
                collapsing=true;
                var view=shortcutView;
                details.IsHitTestVisible=false;
                label.Text=string.IsNullOrWhiteSpace(r.label)?DefaultRuleName(r):r.label;
                active.Close(()=>{
                    if(view!=shortcutView||editingRule!=r||!row.IsLoaded||page!=Desk||!all.Contains(r))return;
                    editingRule=focusBinding=null;
                    if(changingChannels==r){
                        focusCard=r;
                        Render();
                        return;
                    }
                    shortcutView++;
                    if(refreshDetails!=null)refreshers.Remove(refreshDetails);
                    refreshDetails=null;
                    row.Children.Remove(details);
                    if(details is StackPanel stack&&stack.Children[0] is StackPanel inner)inner.Children.Remove(info);
                    reveal=null;
                    collapsing=false;
                    label.Text=string.IsNullOrWhiteSpace(r.label)?DefaultRuleName(r):r.label;
                    if(nameBox!=null)title.Children.Remove(nameBox);
                    nameBox=null;
                    label.IsHitTestVisible=true;
                    AutomationProperties.SetName(enable,"启用控制 "+label.Text);
                    DescribeActions();
                    SetEditing(false);
                    RefreshBadges();
                    edit.Focus(FocusState.Programmatic);
                });
                return;
            }
            if(editingRule!=null||editingAddress||!device.Equals(r.host,StringComparison.OrdinalIgnoreCase)){EditBinding(r);return;}
            selected=idx;
            editingRule=r;
            OpenEditor(true);
            RefreshBadges();
        }
        if(editingRule==r){
            var focus=focusBinding==r;
            if(focus)focusBinding=null;
            OpenEditor(focus);
        }
        return row;
    }

    readonly Dictionary<string,bool> deviceToolsExpanded=new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<Rule> confirmedTargets=[];
    Rule? editingRule,changingChannels;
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

        GoBinding();
    }
    void ConfirmTarget(Rule r){
        confirmedTargets.Add(r);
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
    string ControlSummary(Rule rule){
        var group=rule.tracks.Length==0?"":rule.group=="exclusive"?" · 互斥切换":" · 联动静音";
        var snapshot=projects.GetValueOrDefault(rule.host);
        if(snapshot?.verified!=true||snapshot.song!=rule.song)return $"{rule.song} · {Channels(rule)}{group}";
        var indices=rule.tracks.Prepend(rule.track).ToArray();
        var names=rule.trackIds.Prepend(rule.trackId).Select((id,i)=>{
            var track=snapshot.tracks.FirstOrDefault(t=>t.id==id&&t.index==indices[i]);
            return track==null?$"{indices[i]:00}（请重新核对）":$"{indices[i]:00} {TruncateLabel(track.name??"",18)}";
        });
        return $"{rule.song} · {string.Join("、",names)}{group}";
    }
    void ChooseChannels(Rule rule){
        if(closing||busy||confirming||!all.Contains(rule))return;
        selected=all.IndexOf(rule);
        targetChosen=true;
        device=rule.host;
        draftHost="";
        editingAddress=false;
        editingRule=changingChannels=rule;
        focusBinding=null;
        projects.Remove(device);
        scroll.ChangeView(null,0,null,true);
        _=Run("tracks",new Rule{host=device});
    }

    void ApplyChannels(string host,Snapshot project,Rule? target,Track[] selection,string group){
        if(closing||confirming||busy||loadError!=null||selection.Length==0||
           !targetChosen||!device.Equals(host,StringComparison.OrdinalIgnoreCase)||
           !projects.TryGetValue(host,out var current)||!ReferenceEquals(current,project)||
           !project.verified||project.bankSize>8)return;
        if(target!=null&&(target!=changingChannels||!ReferenceEquals(target,editingRule)||!all.Contains(target)||
            !target.host.Equals(host,StringComparison.OrdinalIgnoreCase)||
            target.song.Length>0&&target.song!=project.song))return;
        var main=selection[0];
        bool fresh=target==null;
        Rule r;
        if(target!=null)r=target;
        else if(IsStarter){
            firstDraft=r=ActiveRule;
            r.id=Guid.NewGuid().ToString("D");
            r.host=host;
        }else{
            if(all.Count>=32){result.Text="最多可添加 32 组控制。";return;}
            r=new Rule{host=host,enabled=false,id=Guid.NewGuid().ToString("D")};
            r.CopyOverlayFrom(all[0]);
            all.Add(r);
        }
        if(fresh||string.IsNullOrWhiteSpace(r.label))
            r.label=NewControlName(r,string.Join(" + ",selection.Select(t=>TrackLabel(t,project))));
        r.track=main.index;
        r.trackId=main.id;
        r.tracks=selection.Skip(1).Select(t=>t.index).ToArray();
        r.trackIds=selection.Skip(1).Select(t=>t.id).ToArray();
        r.song=project.song;
        r.group=selection.Length>1?group:"all";
        var applied=trackDisclosures.GetValue(project,static _=>new TrackDisclosure());
        changingChannels=null;
        applied.Target=r;
        applied.Open=false;
        applied.Group=r.group;
        r.enabled=false;
        ConfirmTarget(r);
        Mark();
        EditBinding(r);
        result.Text="已选好通道，尚未保存。请核对名称和快捷键，再启用控制。";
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
        var title=Row(Icon("\uE7F8"),Text("机架电脑",15,true));
        title.VerticalAlignment=VerticalAlignment.Top;
        ToolTipService.SetToolTip(title,"运行 Studio One 的电脑");
        var picker=DevicePicker(first);
        Grid.SetColumn(picker,1);
        line.Children.Add(title);
        line.Children.Add(picker);
        var panel=Col(line);
        if(!first&&!targetChosen)panel.Children.Add(Note("选择机架电脑，查看这台电脑已绑定的通道。"));
        if(targetChosen&&editingRule==null&&!projects.ContainsKey(device)&&!deviceInfo.ContainsKey(device))
            panel.Children.Add(Note("点击「读取工程通道」。更换工程请先在 Studio One 中打开并保存。"));
        if(targetChosen){
            var host=device;
            bool local=host==LocalKey;
            var info=deviceInfo.GetValueOrDefault(host);
            bool localStudio=local&&HasStudioOne(info);
            if(!projects.ContainsKey(host)&&info!=null){
                if(local&&!localStudio)panel.Children.Add(Note("本机未检测到 Studio One。请选择机架电脑，或安装后点「检查机架环境」。"));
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
    (Rule owner,Expander list)? channelPicker;
    void Dashboard(){
        channelPicker=null;
        if(changingChannels!=editingRule)changingChannels=null;
        setupDevice=null;
        confirmedTargets.RemoveWhere(r=>!all.Contains(r));
        if(editingRule!=null&&(editingRule!=ActiveRule||!all.Contains(editingRule))){
            editingRule=changingChannels=focusBinding=null;
        }
        bool first=IsStarter;
        area.Children.Add(TargetPicker(first));
        if(targetChosen&&projects.TryGetValue(device,out var project))
            area.Children.Add(PageBar(TrackList(device,project)));

        if(!first&&targetChosen){
            foreach(var binding in all.Where(item=>item.host.Equals(device,StringComparison.OrdinalIgnoreCase))){
                var body=RuleCard(binding);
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
            reload.VerticalAlignment=VerticalAlignment.Center;
            reload.Width=34;reload.Height=32;reload.Padding=new Thickness(0);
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
            var title=Row(Icon("\uE770"),Text("开机自启动",15,true));
            title.VerticalAlignment=VerticalAlignment.Center;
            var line=new Grid{ColumnSpacing=SectionGap};
            line.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            line.ColumnDefinitions.Add(new());
            line.RowDefinitions.Add(new(){Height=GridLength.Auto});
            line.RowDefinitions.Add(new(){Height=GridLength.Auto});
            line.Children.Add(title);
            line.Children.Add(options);
            Grid.SetColumn(options,1);
            line.SizeChanged+=(_,e)=>{
                bool narrow=e.NewSize.Width<550;
                Grid.SetColumn(options,narrow?0:1);
                Grid.SetColumnSpan(options,narrow?2:1);
                Grid.SetRow(options,narrow?1:0);
                line.RowSpacing=narrow?6:0;
            };
            startupCard=PageBar(line,startupHint);
            _=StartupSettings(false);
        }
        area.Children.Add(startupCard);
    }

    string NewControlName(Rule owner,string suffix){
        int n=1;
        while(all.Any(x=>x!=owner&&x.label.StartsWith($"控制规则{n}--",StringComparison.Ordinal)))n++;
        return TruncateLabel($"控制规则{n}--{suffix}",64);
    }
    string DefaultRuleName(Rule r)=>NewControlName(r,$"{r.song} · {Channels(r)}");
    TextBox RuleNameBox(Rule r){
        var name=Input("显示名称",r.label,100,v=>{r.label=v;Mark();},64);
        name.Header=null;
        AutomationProperties.SetName(name,"显示名称");

        name.PlaceholderText=r.trackId.Length>0?DefaultRuleName(r):"例如：变声人声、直播伴奏";
        const string nameHelp="这个名称只显示在本机 StudioMute 的控制面板和状态浮窗中。修改它不会给 Studio One 的通道改名。";
        ToolTipService.SetToolTip(name,nameHelp);
        AutomationProperties.SetHelpText(name,nameHelp);
        name.Padding=new Thickness(9,4,6,4);
        name.VerticalContentAlignment=VerticalAlignment.Center;
        name.VerticalAlignment=VerticalAlignment.Center;
        name.FontSize=17;
        name.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        return name;
    }
    FrameworkElement BindingDetails(Rule r,ToggleSwitch enable,double width,out Action refresh){
        bool bound=TargetBound(r);
        var clone=ActionLabel(Btn("复制",()=>{selected=all.IndexOf(r);CopyBinding();}),"\uE8C8");
        clone.IsEnabled=all.Count<32;
        var remove=ActionLabel(Btn("移除",()=>{selected=all.IndexOf(r);RemoveRule();}),"\uE74D");
        var content=Col();
        var picker=channelPicker is {} current&&current.owner==r?current.list:null;
        var change=Btn(bound?"更改通道":"重新选择通道",()=>{
            if(picker==null){ChooseChannels(r);return;}
            picker.IsExpanded=true;
            picker.StartBringIntoView();
        },!bound);
        if(picker!=null){
            void SyncAction()=>change.Visibility=picker.IsExpanded?Visibility.Collapsed:Visibility.Visible;
            picker.RegisterPropertyChangedCallback(Expander.IsExpandedProperty,(_,_)=>SyncAction());
            SyncAction();
        }
        var scope=Note(!bound?"重新选择会保留显示名称和快捷键。":
            r.tracks.Length==0?"仅控制所选工程的通道。切换工程后暂停控制。":
            r.group=="exclusive"?$"轮换时只打开一个通道，恢复时只打开 {r.track:00} 号主通道。切换工程后此组暂停控制。":
            "所选通道一起静音、一起恢复。切换工程后此组暂停控制。");
        if(bound){
            var explanation=$"按键前会核对 {HostName(r.host)} 上的工程「{r.song}」和已保存的通道标识。若位置上的通道已变化，就不会发送该指令。请先在 Studio One 保存工程，再点「更改通道」。";
            ToolTipService.SetToolTip(scope,explanation);
            AutomationProperties.SetHelpText(scope,explanation);
        }
        content.Children.Add(DetailActions(scope,Row(change,clone,remove)));
        // Single fresh draft only. Choosing channels must never register a
        // shortcut by itself or silently commit other edits.
        var activate=Btn("启用并保存",()=>{
            if(busy||closing||confirming||(configVersion!=null&&firstDraft!=r)||loadError!=null||
               all.Count!=1||ActiveRule!=r||!confirmedTargets.Contains(r)||r.enabled)return;
            enable.IsOn=true;
            _=Run("save");
        },true);
        ToolTipService.SetToolTip(activate,"保存绑定并启用通道控制。未设置快捷键时可使用面板控制。");
        var quickAction=Split(Note("快捷键可选，保存后即可控制。"),activate);
        void UpdateNextStep(){
            bool quick=(configVersion==null||firstDraft==r)&&all.Count==1&&confirmedTargets.Contains(r)&&!r.enabled;
            quickAction.Visibility=quick?Visibility.Visible:Visibility.Collapsed;

        }
        refresh=UpdateNextStep;
        refreshers.Add(refresh);

        if(bound){
            content.Children.Add(ShortcutPanel(r,width));
        }

        content.Children.Add(quickAction);
        return content;
    }
    // A fresh read opens the new snapshot. Ordinary re-renders retain its
    // disclosure state without holding on to obsolete song data.
    sealed class TrackDisclosure {
        public bool Open=true;
        public Rule? Target;
        public readonly List<Track> Selected=[];
        public string Group="all";
    }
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
        var target=editingRule!=null&&changingChannels==editingRule&&editingRule.host.Equals(host,StringComparison.OrdinalIgnoreCase)?editingRule:null;
        if(target!=null&&target.song.Length>0&&target.song!=project.song){
            rows.Children.Add(Note($"工程已切换。新建控制不会替换「{target.song}」的通道。"));
            target=null;
        }
        var tracks=project.tracks.Where(t=>t.index is >=1 and <=8).OrderBy(t=>t.index).ToArray();
        if(!ReferenceEquals(state.Target,target)){
            state.Target=target;
            if(target!=null)state.Open=true;
            state.Selected.Clear();
            state.Group=target?.group??"all";
            if(target!=null&&TargetBound(target)){
                foreach(var id in target.trackIds.Prepend(target.trackId)){
                    var track=tracks.FirstOrDefault(t=>t.id==id);
                    if(track!=null)state.Selected.Add(track);
                }
            }
        }
        var picked=state.Selected;
        rows.Children.Add(Note(target==null?"勾选一个或多个通道，再点「创建控制」。":
            $"正在修改「{target.label}」。勾选需要的通道，点击「确认选择」后再保存。"));
        var status=Note("");
        AutomationProperties.SetLiveSetting(status,Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var controls=Col();
        var apply=Btn(target==null?"创建控制":"确认选择",()=>{
            if(picked.Count==0)return;
            state.Open=false;
            ApplyChannels(host,project,target,picked.ToArray(),state.Group);
        },true);
        void SyncSelection(bool rebuild=true){
            var count=picked.Count;
            string group=count>1?state.Group:"all";
            bool identical=target!=null&&target.song==project.song&&target.group==group&&
                picked.Select(t=>t.id).SequenceEqual(target.trackIds.Prepend(target.trackId))&&
                picked.Select(t=>t.index).SequenceEqual(target.tracks.Prepend(target.track));
            apply.IsEnabled=count>0&&!identical&&(target!=null||IsStarter||all.Count<32);
            if(rebuild)controls.Children.Clear();
            controls.Visibility=count>1?Visibility.Visible:Visibility.Collapsed;
            if(rebuild&&count>1){
                var ordered=picked.OrderBy(t=>t.index).ToArray();
                var behavior=Choice("控制方式",["联动静音","互斥切换"],state.Group=="exclusive"?1:0,i=>{
                    state.Group=i==1?"exclusive":"all";
                    SyncSelection(false);
                });
                var primary=Choice("主通道",ordered.Select(t=>$"{t.index:00} · {t.name}").ToArray(),
                    Array.IndexOf(ordered,picked[0]),i=>{
                        var next=ordered[i];
                        picked.Remove(next);picked.Insert(0,next);
                        SyncSelection(false);
                    });
                AutomationProperties.SetName(behavior,"控制方式");
                AutomationProperties.SetName(primary,"主通道");
                controls.Children.Add(FormColumns(175,behavior,primary));
            }
            status.Text=identical?"更改通道或控制方式后即可确认。":
                count==0?"尚未选择通道。":
                target==null&&!IsStarter&&all.Count>=32?"最多可添加 32 组控制。":
                count==1?$"已选 {picked[0].index:00} · {picked[0].name}":
                group=="exclusive"?$"按 {string.Join(" → ",picked.Select(t=>t.index.ToString("00")))} 轮换，每次只开一个通道。":
                $"已选 {count} 个通道，将一起静音和恢复。";
        }
        foreach(var tr in tracks){
            string num=tr.index.ToString("00");
            string channelName=string.IsNullOrWhiteSpace(tr.name)?"未命名":TruncateLabel(tr.name,64);
            var check=Check($"{num}   {channelName}",picked.Contains(tr),value=>{
                if(value){if(!picked.Contains(tr))picked.Add(tr);}
                else picked.Remove(tr);
                SyncSelection();
            });
            check.IsEnabled=!string.IsNullOrWhiteSpace(tr.id);
            var source=string.IsNullOrWhiteSpace(tr.input)?"未识别输入":tr.input;
            var output=string.IsNullOrWhiteSpace(tr.output)?"未识别输出":tr.output;
            AutomationProperties.SetName(check,$"选择通道 {num} {channelName}");
            AutomationProperties.SetHelpText(check,$"输入 {source}，输出 {output}");
            check.Content=FormColumns(150,Text($"{num}   {channelName}",15,true),Note($"{source} → {output}"));
            check.HorizontalAlignment=HorizontalAlignment.Stretch;
            check.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            rows.Children.Add(check);
        }
        SyncSelection();
        rows.Children.Add(controls);
        rows.Children.Add(Split(status,apply));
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
        var projectTitle=Text(title,16,true);
        projectTitle.TextTrimming=TextTrimming.CharacterEllipsis;
        projectTitle.TextWrapping=TextWrapping.NoWrap;
        ToolTipService.SetToolTip(projectTitle,title);
        var machine=Note($"{tracks.Length} 路通道");
        machine.MaxWidth=190;
        machine.TextWrapping=TextWrapping.NoWrap;
        machine.TextTrimming=TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(machine,HostName(host));
        var fold=new Expander{
            Header=Split(projectTitle,machine),Content=rows,IsExpanded=state.Open,
            HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,
            Padding=new Thickness(12),CornerRadius=new CornerRadius(8)
        };
        AutomationProperties.SetName(fold,$"{HostName(host)} 的 Studio One 当前工程 · {project.song}");
        if(target!=null)channelPicker=(target,fold);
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
        editingRule=rule;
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
    StackPanel ShortcutEditor(Rule r,double width,out Action? focusAfterCheck){
        focusAfterCheck=null;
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
            var field=new TextBox{PlaceholderText="点击录入",Text=values[i],MinWidth=100,IsReadOnly=true};
            fields.Add(field);
            string titleText=ActionTitle(r,n);
            AutomationProperties.SetName(field,titleText);
            var clear=new Button{Content=Icon("\uE894"),VerticalAlignment=VerticalAlignment.Bottom,CornerRadius=new CornerRadius(6)};
            ToolTipService.SetToolTip(clear,"清空"+titleText+"快捷键");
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
                focusAfterCheck=()=>field.DispatcherQueue.TryEnqueue(()=>{
                    if(!closing&&field.IsLoaded&&page==Desk&&r==editingRule){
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
            var actions=Row(more,clear);actions.Spacing=4;
            var row=ShortcutRow(titleText,field,actions);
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
        ArrangeKeys(width);
        layout.SizeChanged+=(_,e)=>ArrangeKeys(e.NewSize.Width);
        list.Children.Add(layout);
        CheckBindings();
        var apps=Input("生效范围",r.apps,100,v=>{r.apps=v;Mark();CheckBindings();},500);
        apps.Header=null;
        apps.PlaceholderText="留空全局生效，或输入 game.exe, obs64.exe";
        const string help="仅在指定应用位于前台时生效，多个程序名用逗号分隔。留空全局生效。限定后按键仍会传给前台应用。";
        AutomationProperties.SetName(apps,"生效范围");
        AutomationProperties.SetHelpText(apps,help);
        ToolTipService.SetToolTip(apps,help);
        list.Children.Add(ShortcutRow("生效范围",apps,ApplicationPicker(apps)));
        list.Spacing=6;
        var editor=Col(list,Note("按住操作依赖实时反馈，断线后请检查通道。单键可能影响打字。"));
        editor.Spacing=7;
        return editor;
    }
    static Grid ShortcutRow(string title,FrameworkElement field,FrameworkElement actions){
        var row=new Grid{ColumnSpacing=10};
        row.ColumnDefinitions.Add(new(){Width=new GridLength(74)});
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        Grid.SetColumn(field,1);
        Grid.SetColumn(actions,2);
        row.Children.Add(Text(title,14,true));
        row.Children.Add(field);
        row.Children.Add(actions);
        return row;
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

    void OverlayPage(){
        var r=OverlaySettings;
        bool list=all.Count>1;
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
        var interactions=DetailActions(Note("拖动与鼠标穿透互斥。仅调整位置时，预览结束自动保存。"),Row(drag,pass));
        var anchor=Note("");
        NumberBox[] boxes=[Num("水平偏移 · px",r.x,0,8192,v=>r.x=v),Num("垂直偏移 · px",r.y,0,8192,v=>r.y=v),
            Num("字号 · px",r.size,12,64,v=>r.size=v),Num("圆角 · px",r.radius,0,128,v=>r.radius=v)];
        var board=new Grid{RowSpacing=3,ColumnSpacing=3,VerticalAlignment=VerticalAlignment.Center};
        var screenDiagram=new Border{Padding=new Thickness(6),CornerRadius=new CornerRadius(7),
            BorderThickness=new Thickness(1),BorderBrush=cardEdge,
            Width=196,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Child=board};
        var edgeDiagram=new Border{Width=196,Height=110,CornerRadius=new CornerRadius(6),
            BorderThickness=new Thickness(5),BorderBrush=cardEdge,
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
            Child=new TextBlock{Text="屏幕四周",FontSize=13,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};

        var diagrams=new Grid();
        diagrams.Children.Add(screenDiagram);
        diagrams.Children.Add(edgeDiagram);
        for(int i=0;i<3;i++){board.ColumnDefinitions.Add(new());board.RowDefinitions.Add(new());}
        List<Button> btns=[];
        for(int i=0;i<9;i++){
            var j=i;
            var marker=new Border{Width=19,Height=6,CornerRadius=new CornerRadius(3),
                HorizontalAlignment=(i%3) switch{0=>HorizontalAlignment.Left,1=>HorizontalAlignment.Center,_=>HorizontalAlignment.Right},
                VerticalAlignment=(i/3) switch{0=>VerticalAlignment.Top,1=>VerticalAlignment.Center,_=>VerticalAlignment.Bottom}};
            var cell=new Grid{Width=42,Height=21};
            cell.Children.Add(marker);
            var btn=new Button{Width=54,Height=31,Padding=new Thickness(4),Content=cell,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
            marker.SetBinding(Border.BackgroundProperty,new Microsoft.UI.Xaml.Data.Binding{Source=btn,Path=new PropertyPath("Foreground")});
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn,Anchors[i]);
            ToolTipService.SetToolTip(btn,Anchors[i]);
            Grid.SetRow(btn,i/3);Grid.SetColumn(btn,i%3);board.Children.Add(btn);btns.Add(btn);
            btn.Click+=(_,_)=>{if(r.position!=Positions[j]){r.position=Positions[j];Mark();Describe();}};
        }
        void Describe(){
            bool edge=!list&&r.style=="edge";
            duration.Visibility=r.mode=="brief"?Visibility.Visible:Visibility.Collapsed;
            // The screen border has a fixed position and always passes clicks
            // through. Keep the user's settings when switching back to a card.
            interactions.Visibility=screenDiagram.Visibility=boxes[0].Visibility=boxes[1].Visibility=
                edge?Visibility.Collapsed:Visibility.Visible;
            edgeDiagram.Visibility=edge?Visibility.Visible:Visibility.Collapsed;
            pass.IsChecked=edge||r.through;
            drag.IsChecked=!edge&&r.draggable&&!r.through;
            boxes[0].IsEnabled=!edge&&(r.position.Contains("left")||r.position.Contains("right"));
            boxes[1].IsEnabled=!edge&&(r.position.Contains("top")||r.position.Contains("bottom"));
            boxes[2].Header=edge?"边框大小 (12–64)":"字号 · px";
            boxes[3].Visibility=edge||(!list&&r.style=="icon")?Visibility.Collapsed:Visibility.Visible;
            for(int i=0;i<btns.Count;i++){
                var b=btns[i];bool on=!edge&&Positions[i]==r.position;
                b.IsEnabled=!edge;
                ((Border)((Grid)b.Content).Children[0]).Opacity=on?1:.46;
                b.Style=on?(Style)Application.Current.Resources["AccentButtonStyle"]:null;
                AutomationProperties.SetHelpText(b,on?"已选中":"");
                if(on)anchor.Text=Anchors[i];
            }
            if(edge)anchor.Text=$"四周边框 · {r.size/4} px";
            Grid.SetRow(boxes[2],edge?0:1);
            Grid.SetColumn(boxes[2],0);
            Grid.SetColumnSpan(boxes[2],edge||(!list&&r.style=="icon")?2:1);
            string target=!SpecialScreens.Contains(r.screen)&&!screens.Contains(r.screen)?"未检测到指定显示器，暂用主屏。":"";
            string status=r.mode=="off"?"仅预览，保存后不显示。":!all.Any(x=>x.enabled)?"尚未启用控制，仍可预览。":"";
            hint.Text=target+status+(list?"规则名称与静音状态分列显示。":edge?"屏幕边框自动穿透鼠标，无法拖动。":"");
        }
        var displays=Choice("显示器",names,Array.IndexOf(ids,r.screen),i=>{r.screen=ids[i];Mark();Describe();},140);
        var mode=Choice("显示时机",["静音时常驻","开启时常驻","始终显示","操作后短暂显示","仅异常时显示","不显示"],Array.IndexOf(Modes,r.mode),i=>{r.mode=Modes[i];Mark();Describe();});
        var refresh=Btn("刷新显示器",()=>_=Discover());
        refresh.Content=Icon("\uE72C",15);
        refresh.Width=refresh.Height=32;
        refresh.Padding=new Thickness(0);
        AutomationProperties.SetName(refresh,"刷新显示器");
        ToolTipService.SetToolTip(refresh,"刷新显示器");
        var screen=Split(displays,refresh);
        screen.ColumnSpacing=6;
        boxes[2].ValueChanged+=(_,_)=>{if(!list&&r.style=="edge")anchor.Text=$"四周边框 · {r.size/4} px";};
        var options=list?FormColumns(184,screen,mode):FormColumns(184,screen,mode,
            OverlayStyleChoice(r,()=>{Mark();Describe();}));
        area.Children.Add(PageBar(Split(InlineSection(list?"规则列表":"浮窗预览",hint,"\uE91B"),PreviewButton()),options,duration));
        var metrics=new Grid{ColumnSpacing=SectionGap,RowSpacing=ControlGap};
        for(int i=0;i<2;i++){metrics.ColumnDefinitions.Add(new());metrics.RowDefinitions.Add(new(){Height=GridLength.Auto});}
        for(int i=0;i<boxes.Length;i++){Grid.SetColumn(boxes[i],i%2);Grid.SetRow(boxes[i],i/2);metrics.Children.Add(boxes[i]);}
        Describe();
        area.Children.Add(PageBar(InlineSection("位置与大小",anchor,"\uE740"),DetailActions(metrics,diagrams,580),interactions));
        var privacy=Check("尝试从录屏和直播中隐藏",r.excludeCapture,v=>{r.excludeCapture=v;Mark();});
        ToolTipService.SetToolTip(privacy,"隐藏效果取决于捕获方式，直播前请检查实际画面。");
        area.Children.Add(PageBar(Row(Icon("\uE790"),Text("颜色、透明度与录屏",17,true)),
            FormColumns(146,Tint("静音",r.color,v=>r.color=v),Tint("开启",r.liveColor,v=>r.liveColor=v),
                Tint("异常",r.warnColor,v=>r.warnColor=v),Num("不透明度 · %",r.opacity,20,100,v=>r.opacity=v)),
            DetailActions(Row(Check("始终置顶",r.topmost,v=>{r.topmost=v;Mark();}),Check("淡入淡出",r.animate,v=>{r.animate=v;Mark();})),privacy)));
    }
    ComboBox OverlayStyleChoice(Rule r,Action changed){
        string[] names=["简洁胶囊","极简图标","详细卡片","多轨列表","屏幕边缘"];
        string[] glyphs=["▰","●","▤","☷","□"];
        var selector=new ComboBox{Header="样式",MinWidth=150,HorizontalAlignment=HorizontalAlignment.Stretch};
        for(int i=0;i<names.Length;i++){
            var item=new ComboBoxItem{Content=Row(Text(glyphs[i],19,true),Text(names[i]))};
            AutomationProperties.SetName(item,names[i]);
            selector.Items.Add(item);
        }
        selector.SelectedIndex=Math.Max(0,Array.IndexOf(Styles,r.style));
        selector.SelectionChanged+=(_,_)=>{
            if(selector.SelectedIndex<0)return;
            r.style=Styles[selector.SelectedIndex];changed();
        };
        return selector;
    }
    FrameworkElement? startupCard;
    ContentControl? startupActions;
    void LogPage(){
        BuildFeedback();
        var v=typeof(App).Assembly.GetName().Version?.ToString(3);
        area.Children.Add(PageBar(DetailActions(InlineSection("关于 StudioMute",Note(v+(Portable?" · Windows x64 · 便携版":" · Windows x64 · 安装版")),"\uE946"),Btn("查看 GitHub 项目",()=>_=OpenProject(result))),
            Note("在本机或通过 SSH 控制 Studio One 混音器。虚拟 MIDI 仅传递控制消息。"),
            Note("安装版和便携版分别保存配置。关闭设置后后台继续运行，右键托盘图标可退出后台。")));
    }
}
