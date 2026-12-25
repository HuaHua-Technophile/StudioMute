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
    Border RuleCard(Rule r){
        int idx=all.IndexOf(r);
        bool exclusive=r.group=="exclusive";
        string binding=r.song.Length>0?r.song+"   ·   按音轨标识校验":"手动绑定";
        string link=r.tracks.Length==0?"":exclusive?"   ·   互斥":"   ·   联动";
        var label=Text(r.label,20,true);
        var target=Note($"{Channels(r)}{link}   ·   {binding}");
        var keys=ShortcutSummary(r);
        var editKeys=Btn(keys.Length==0?"设置快捷键":"快捷键",()=>EditRule(r,Hotkeys));
        var inspect=Btn("检查状态",()=>_=Run("status",r));
        var toggle=Btn(exclusive?"轮换音轨":"切换静音",()=>_=Run("toggle",r),true);
        var mute=Btn(r.tracks.Length==0?"静音":"全部静音",()=>_=Run("mute",r));
        var live=Btn(exclusive?"开启主通道":r.tracks.Length==0?"恢复声音":"全部恢复",()=>_=Run("live",r));
        var edit=Btn("编辑绑定",()=>EditRule(r,Binding));
        var hint=Note("");
        foreach(var b in new[]{inspect,toggle,mute,live,edit,editKeys})
            AutomationProperties.SetHelpText(b,$"{r.label}，{HostName(r.host)}，{Channels(r)}");
        refreshers.Add(()=>{
            var connected=states.Length==all.Count&&!dirty&&loadError==null;
            var status=connected?states[idx]:"UNKNOWN";
            var known=status is "MUTED" or "LIVE" or "MIXED";
            inspect.IsEnabled=loadError==null&&r.enabled;
            var enabled=connected&&r.enabled&&status!="DISABLED";
            // A single physical toggle can elicit the first feedback. Absolute
            // and multi-strip actions require verified state before dispatch.
            toggle.IsEnabled=enabled&&(known||r.tracks.Length==0);
            mute.IsEnabled=live.IsEnabled=enabled&&known;
            hint.Text=loadError!=null?"请先修复配置。":
                !r.enabled?"规则已停用，可在编辑绑定中启用。":
                dirty?"保存后可控制新目标，原快捷键可能仍在生效。":
                !connected?"请先核对通道，再点击「保存并启用」。":
                status=="DISABLED"?"后台已停用此规则，请核对配置。":
                known?"":
                r.tracks.Length>0?"未收到全部通道的反馈，请在机架中核对各通道。":
                "静音状态未确认。请先核对机架，切换静音可能会开启声音。";
            hint.Visibility=hint.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        });
        return Card("","",Split(Col(label,target),Badge(idx)),
            Split(Note(keys.Length==0?"尚未设置快捷键":keys),Row(editKeys,edit)),
            Split(Row(toggle,mute,live),inspect),hint);
    }
    void Dashboard(){
        if(configVersion==null&&loadError==null&&!dirty){
            area.Children.Add(Card("首次设置","\uE8D7",
                Note("先选择运行 Studio One 的电脑，核对要控制的音轨。设置快捷键后，点击「保存并启用」。"),
                Row(Btn("选择电脑与音轨",()=>Go(Binding),true),Btn("检查设备",()=>Go(Devices)))));
            return;
        }
        var groups=all.GroupBy(r=>r.host,StringComparer.OrdinalIgnoreCase).ToList();
        var counts=Note($"{groups.Count} 台电脑   ·   {all.Count} 条规则   ·   {all.Count(r=>r.enabled)} 条设为启用");
        var refresh=Btn("刷新状态",()=>_=RefreshStates());
        var create=Btn("+ 新增规则",()=>AddRule());
        refresh.IsEnabled=!dirty&&loadError==null;
        create.IsEnabled=all.Count<32&&loadError==null;
        var toolbar=Split(counts,Row(refresh,create));
        if(groups.Count>1)area.Children.Add(PageBar(toolbar));
        foreach(var group in groups){
            var title=group.Key;
            var inspect=Btn("探测设备",()=>_=Run("probe",new Rule{host=title}));
            var deviceRow=Split(Text(HostName(title),18,true),Row(Tag(DeviceType(title,nearby,aliases)),inspect));
            var header=groups.Count==1?Col(toolbar,deviceRow):Col(deviceRow);
            if(deviceInfo.TryGetValue(title,out var info))header.Children.Add(Note(info));
            area.Children.Add(PageBar(header));
            foreach(var r in group)area.Children.Add(RuleCard(r));
        }
    }
    void DevicePage(){
        var list=DevicesList();
        var input=new TextBox{PlaceholderText="SSH 别名、主机名或 IP",MaxLength=255};
        AutomationProperties.SetName(input,"添加设备地址");
        void Add(){
            var h=Canonical(input.Text);
            if(!System.Text.RegularExpressions.Regex.IsMatch(h,@"\A(?!-)[A-Za-z0-9_.:-]+\z")||!h.Any(char.IsAsciiLetterOrDigit)){
                result.Text="请输入 SSH 配置中的别名、主机名或 IP。";
                input.Focus(FocusState.Programmatic);
                return;
            }
            if(h==LocalKey||personal.hosts.Contains(h,StringComparer.OrdinalIgnoreCase)){
                device=h;Render();
                result.Text=$"{HostName(h)} 已在设备列表中。";
                return;
            }
            var previous=personal.hosts;
            personal.hosts=personal.hosts.Append(h).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(!StoreUi()){personal.hosts=previous;return;}
            device=h;Render();
            result.Text=$"已添加 {HostName(h)}，请先探测设备，再用于当前规则。";
        }
        input.KeyDown+=(_,e)=>{if(e.Key==VirtualKey.Enter){e.Handled=true;Add();}};
        area.Children.Add(Card("设备列表","\uE968",
            Split(input,Btn("添加设备",Add)),
            Split(Note($"当前规则   ·   {ActiveRule.label}"),Row(Btn("刷新列表",()=>_=Discover()),Btn("发现局域网设备",()=>_=Discover(true,true),true))),
            Note("可通过 SSH 别名或 Tailscale 地址连接。首次使用请先在本机完成 SSH 密钥登录和主机身份确认。")));
        foreach(var h in list.OrderByDescending(key=>key.Equals(device,StringComparison.OrdinalIgnoreCase))){
            bool active=ActiveRule.host.Equals(h,StringComparison.OrdinalIgnoreCase);
            var actions=Row(Btn("探测设备",()=>_=Run("probe",new Rule{host=h})),Btn(active?"编辑绑定":"用于当前规则",()=>{
                if(!ActiveRule.host.Equals(h,StringComparison.OrdinalIgnoreCase)){ActiveRule.host=h;ClearTrack(ActiveRule);Mark();}
                device=h;
                Go(Binding);}));
            if(personal.hosts.Contains(h,StringComparer.OrdinalIgnoreCase))actions.Children.Add(Btn("忘记",()=>{
                var previous=personal.hosts;
                personal.hosts=personal.hosts.Where(v=>!v.Equals(h,StringComparison.OrdinalIgnoreCase)).ToArray();
                if(!StoreUi()){personal.hosts=previous;return;}
                if(device==h)device=LocalKey;Render();
                result.Text="已从手动添加列表移除，SSH 配置和现有规则仍然保留。";}));
            var info=deviceInfo.TryGetValue(h,out var last)?last:"尚未探测";
            var kind=DeviceType(h,nearby,aliases)+(active?"   ·   当前规则":"");
            area.Children.Add(Card(HostName(h),h==LocalKey?"\uE770":"\uE839",Split(Note(kind),actions),Note(info)));
        }
        area.Children.Add(Card("本机 MIDI 端口","\uE95E",
            Note("此操作只影响当前电脑，需要管理员权限。配置会持久保存端口，并将 Windows MIDI 服务设为自动。退出或卸载后仍保留端口。"),
            Row(Btn("检查端口",()=>_=Run("setup")),Btn("配置持久端口",()=>_=Run("provision"),true)),
            Note("端口就绪后，在 Studio One 添加 KORG nanoKONTROL 2，接收和发送均选 StudioMute B。需要同步控制监听时检查提示混音静音跟随。")));
    }
    static void ClearTrack(Rule r){
        r.song="";r.trackId="";r.tracks=[];r.group="all";
    }
    void BindingPage(){
        var r=ActiveRule;
        var targets=DevicesList();
        var choice=Choice("目标电脑",targets.Select(HostName).ToArray(),Array.FindIndex(targets,h=>h.Equals(r.host,StringComparison.OrdinalIgnoreCase)),i=>{
            if(r.host.Equals(targets[i],StringComparison.OrdinalIgnoreCase))return;
            r.host=device=targets[i];ClearTrack(r);Mark();Render();},174);
        var name=Input("规则名称",r.label,178,v=>{r.label=v;Mark();},64);
        var enable=Check("启用规则",r.enabled,v=>{r.enabled=v;Mark();});
        area.Children.Add(Card("规则目标","\uE7F4",Split(name,enable),Split(choice,Row(Btn("管理设备",()=>Go(Devices)),Btn("读取工程音轨",()=>_=Run("tracks",r),true))),
            Row(Btn("设置快捷键",()=>Go(Hotkeys)),Btn("设置浮窗",()=>Go(Overlay)))));
        var manual=Choice("主通道",Enumerable.Range(1,8).Select(i=>$"通道 {i:00}").ToArray(),r.track-1,i=>{
            r.track=i+1;r.tracks=r.tracks.Where(t=>t!=r.track).ToArray();
            if(r.tracks.Length==0)r.group="all";
            Mark();Render();
        });
        var group=Choice("联动方式",["同时控制","互斥切换"],r.group=="exclusive"?1:0,i=>{r.group=i==1?"exclusive":"all";Mark();});
        group.IsEnabled=r.tracks.Length>0;
        var extra=Row();
        foreach(var n in Enumerable.Range(1,8).Where(t=>t!=r.track)){
            var check=Check(n.ToString("00"),r.tracks.Contains(n),v=>{
                r.tracks=v?r.tracks.Append(n).Distinct().Order().ToArray():r.tracks.Where(t=>t!=n).ToArray();
                group.IsEnabled=r.tracks.Length>0;
                if(!group.IsEnabled){r.group="all";group.SelectedIndex=0;}
                Mark();
            });check.MinWidth=52;
            AutomationProperties.SetName(check,$"附加通道 {n:00}");
            extra.Children.Add(check);
        }
        if(r.trackId.Length>0){
            area.Children.Add(Card("工程绑定","\uE9D9",Split(Text(r.song,16,true),Badge(selected)),Note(Channels(r)+"   ·   按音轨标识校验"),Btn("改为手动选择通道",()=>{ClearTrack(r);Mark();Render();})));
        }else{
            area.Children.Add(Card("手动绑定","\uE9D9",Split(Row(manual,group),Badge(selected)),Note("选择附加通道后，可设置联动方式。"),extra,
                Note("通道编号对应当前远程控制分组。手动绑定不校验工程，重排音轨或切换工程后请重新核对。互斥模式按主通道、附加通道的顺序轮换开启。")));
        }
        if(!projects.TryGetValue(r.host,out var project))return;
        var snapshot=Col(Note(project.note??""),Note("同名音轨请按输入和输出区分。隐藏的通道无法绑定。"));
        if(!project.verified)snapshot.Children.Add(Note("未确认当前工程，仅可手动选择通道。远程校验需在机架电脑的桌面会话中启动 StudioMute 后台。"));
        foreach(var tr in project.tracks){
            var chosen=r.trackId.Length>0&&r.track==tr.index&&r.trackId==tr.id&&r.song==project.song;
            var num=tr.index>0?tr.index.ToString("00"):"隐藏";
            var bind=Btn(chosen?"已绑定":tr.index==0?"已隐藏":tr.index>8?"超出分组":"绑定",()=>{
                ClearTrack(r);r.track=tr.index;r.trackId=tr.id;r.song=project.song;
                Mark();Render();
            });
            bind.IsEnabled=!chosen&&project.verified&&project.bankSize<=8&&tr.index is >=1 and <=8&&!string.IsNullOrWhiteSpace(tr.id)&&!string.IsNullOrWhiteSpace(project.song);
            var input=string.IsNullOrWhiteSpace(tr.input)?"未识别输入":tr.input;
            var output=string.IsNullOrWhiteSpace(tr.output)?"未识别输出":tr.output;
            AutomationProperties.SetHelpText(bind,$"{num} {tr.name}，输入 {input}，输出 {output}");
            snapshot.Children.Add(Split(Col(Text($"{num}   {tr.name}",15,true),Note($"{input}   →   {output}")),Row(Tag(tr.muted?"保存时静音":"保存时开启"),bind)));
        }
        area.Children.Add(Card("工程快照   ·   "+project.song,"\uE8A5",snapshot));
    }

    void ShortcutPage(){
        var r=ActiveRule;
        var list=Col(Note("点选输入框后按下组合键，按 Esc 退出录入。录入时暂停触发快捷键。"));
        string[] values=r.Keys().ToArray();
        Action<string>[] assign=[v=>r.toggleKey=v,v=>r.muteKey=v,v=>r.liveKey=v,v=>r.holdMuteKey=v,v=>r.holdLiveKey=v];
        for(int i=0;i<values.Length;i++){
            var n=i;
            var field=new TextBox{PlaceholderText="未设置",Text=values[i],MinWidth=150,IsReadOnly=true};
            string titleText=r.group=="exclusive"&&n==0?"轮换音轨":KeyTitles[n];
            AutomationProperties.SetName(field,titleText);
            var clear=new Button{Content="清空",VerticalAlignment=VerticalAlignment.Bottom,CornerRadius=new CornerRadius(6)};
            clear.Click+=(_,_)=>Set("");
            clear.IsEnabled=values[i].Length>0;
            AutomationProperties.SetHelpText(clear,"清空"+titleText+"快捷键");
            void Set(string v){
                if(field.Text==v)return;
                field.Text=values[n]=v;assign[n](v);clear.IsEnabled=v.Length>0;Mark();
                if(v.Length==0)return;
                for(int j=0;j<values.Length;j++)if(j!=n&&v.Equals(values[j],StringComparison.OrdinalIgnoreCase)){
                    result.Text=$"{v} 同时用于「{KeyTitles[j]}」和「{titleText}」，请修改其中一项。";
                    break;
                }
            }
            var hwnd=WinRT.Interop.WindowNative.GetWindowHandle(this);
            field.GotFocus+=(_,_)=>{
                if(!SetPropW(hwnd,Recording,1)){nav.Focus(FocusState.Programmatic);result.Text="无法暂停快捷键，已取消录入。";}
            };
            field.LostFocus+=(_,_)=>RemovePropW(hwnd,Recording);
            field.PreviewKeyDown+=(_,e)=>{
                if(e.Key==VirtualKey.Tab)return;
                e.Handled=true;
                if(e.Key==VirtualKey.Escape){nav.Focus(FocusState.Programmatic);return;}
                int k=(int)e.Key;
                string? main=k switch{
                    >=48 and <=57 or >=65 and <=90=>((char)k).ToString(),
                    >=96 and <=105=>"NumPad"+(k-96),
                    >=112 and <=135 when k!=123=>"F"+(k-111),
                    32=>"Space",19=>"Pause",45=>"Insert",46=>"Delete",20=>"CapsLock",
                    36=>"Home",35=>"End",33=>"PageUp",34=>"PageDown",145=>"ScrollLock",_=>null};
                if(main==null){
                    if(k==123)result.Text="F12 由系统保留。";
                    else if(k is not (16 or 17 or 18 or 91 or 92 or >=160 and <=165))
                        result.Text="不支持此按键。请使用字母、数字、功能键，或从「更多」选择鼠标侧键。";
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
            AutomationProperties.SetHelpText(more,titleText+"的鼠标侧键与 Tab 选项");
            var row=Split(Split(Text(titleText,14,true),field),Row(more,clear));
            list.Children.Add(row);
        }
        area.Children.Add(Card("按键录入","\uE765",list,Note("按住操作需要机架实时反馈。断线、退出或更改路由后，请在机架确认静音状态。单独字母和数字会影响日常输入。鼠标侧键和限定应用的按键保留原应用行为。")));
        area.Children.Add(Card("生效范围","\uE8A7",Input("仅当前台为这些应用时生效",r.apps,230,v=>{r.apps=v;Mark();},500),
            Note("留空对所有应用生效。多个程序用半角逗号分隔，例如 game.exe,obs64.exe。")));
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
    void OverlayPage(){
        var r=ActiveRule;
        var ids=SpecialScreens.Concat(screens).Append(r.screen).Distinct().ToArray();
        var names=Placement.Concat(ids.Skip(4)).ToArray();
        var displays=Choice("显示器",names,Array.IndexOf(ids,r.screen),i=>{r.screen=ids[i];Mark();},158);
        var duration=Num("短暂显示 · 毫秒",r.duration,300,60000,v=>r.duration=v);
        duration.IsEnabled=r.mode=="brief";
        var mode=Choice("显示时机",["静音时常驻","开启时常驻","始终显示","操作后短暂显示","仅异常时显示","不显示"],Array.IndexOf(Modes,r.mode),i=>{r.mode=Modes[i];duration.IsEnabled=r.mode=="brief";Mark();});
        var style=Choice("样式",["简洁胶囊","极简图标","详细卡片","多轨列表","屏幕边缘"],Array.IndexOf(Styles,r.style),i=>{r.style=Styles[i];Mark();},116);
        area.Children.Add(Card("浮窗预览","\uE8B9",Split(displays,Row(mode,style)),
            Split(Note("预览不改变音轨状态。多轨列表请使用相同的屏幕、位置、字号和交互选项。"),Btn("预览浮窗",()=>_=Run("preview"),true))));
        var board=new Grid{RowSpacing=5,ColumnSpacing=5,VerticalAlignment=VerticalAlignment.Center};
        for(int i=0;i<3;i++){board.ColumnDefinitions.Add(new());board.RowDefinitions.Add(new());}
        List<Button> btns=[];
        for(int i=0;i<9;i++){
            var j=i;
            var btn=new Button{Width=61,Height=33,Padding=new Thickness(0)};
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn,Anchors[i]);
            ToolTipService.SetToolTip(btn,Anchors[i]);
            Grid.SetRow(btn,i/3);Grid.SetColumn(btn,i%3);board.Children.Add(btn);btns.Add(btn);
            btn.Click+=(_,_)=>{r.position=Positions[j];Mark();Paint();};
        }
        void Paint(){for(int i=0;i<9;i++){var b=btns[i];bool on=Positions[i]==r.position;b.Content=on?"●":"○";b.Style=on?(Style)Application.Current.Resources["AccentButtonStyle"]:null;}}
        Paint();
        var metrics=new Grid{ColumnSpacing=12,RowSpacing=8};
        for(int i=0;i<2;i++){metrics.ColumnDefinitions.Add(new());metrics.RowDefinitions.Add(new(){Height=GridLength.Auto});}
        NumberBox[] boxes=[Num("水平偏移 · px",r.x,0,8192,v=>r.x=v),Num("垂直偏移 · px",r.y,0,8192,v=>r.y=v),
            Num("字号 · px",r.size,12,64,v=>r.size=v),Num("圆角 · px",r.radius,0,128,v=>r.radius=v)];
        for(int i=0;i<boxes.Length;i++){Grid.SetColumn(boxes[i],i%2);Grid.SetRow(boxes[i],i/2);metrics.Children.Add(boxes[i]);}
        area.Children.Add(Card("位置与大小","\uE740",Split(metrics,board)));
        area.Children.Add(Card("颜色与停留时间","\uE790",
            Row(Tint("静音",r.color,v=>r.color=v),Tint("开启",r.liveColor,v=>r.liveColor=v),Tint("异常",r.warnColor,v=>r.warnColor=v)),
            Row(Num("不透明度 · %",r.opacity,20,100,v=>r.opacity=v),duration),Note("颜色使用 #RRGGBB 格式。短暂显示时长只在「操作后短暂显示」模式生效。")));
        var drag=Check("允许拖动",r.draggable,v=>{r.draggable=v;Mark();});drag.IsEnabled=!r.through;
        var pass=Check("鼠标穿透",r.through,v=>{r.through=v;drag.IsEnabled=!v;if(v){drag.IsChecked=false;r.draggable=false;}Mark();});
        area.Children.Add(Card("交互与录屏","\uE7F4",
            Row(Check("始终置顶",r.topmost,v=>{r.topmost=v;Mark();}),pass,drag,Check("渐显动画",r.animate,v=>{r.animate=v;Mark();})),
            Check("尝试从录屏和直播中隐藏",r.excludeCapture,v=>{r.excludeCapture=v;Mark();}),
            Note("拖动需关闭鼠标穿透。录屏隐藏取决于捕获方式，直播前请检查实际画面。")));
    }
    StackPanel? general;
    void GeneralPage(){
        general??=Col(
            Card("界面外观","\uE790",
                Split(Note("切换主题与背景，调整透明度和磨砂效果。"),Btn("设置外观",GoAppearance))),
            Card("设备发现","\uE713",
                Check("允许局域网内的 StudioMute 发现本机",advertise,v=>{advertise=v;Mark();}),
                Note("局域网发现随「保存并启用」生效。仅在可信网络启用，远程控制仍需 SSH 授权。")),
            Card("开机自启动","\uE770",startupStatus,Row(startupMode,startupRole),startupHint,
                Row(Btn("应用启动设置",()=>_=StartupSettings(true),true),Btn("重新读取",()=>_=StartupSettings(false)))),
            Card("双电脑配置","\uE977",Note("控制电脑选择「快捷键与浮窗」，需先保存规则。机架电脑无需启动本软件即可使用已配置的端口。"),
                Note("启动设置仅管理本机，默认关闭。关闭自启不会停用 Windows MIDI 系统服务。")));
        area.Children.Add(general);_=StartupSettings(false);
    }
    void LogPage(){
        area.Children.Add(PageBar(Split(Note("日志保存在本机临时目录，仅显示最新 50 行。"),Btn("刷新日志",Render))));
        foreach(var log in new[]{"StudioMute-core.log","StudioMute-ui.log"}){
            var path=Path.Combine(Path.GetTempPath(),log);
            string contents;
            try{contents=File.Exists(path)?string.Join(Environment.NewLine,File.ReadLines(path).TakeLast(50).Reverse()):"尚无记录。";}
            catch(Exception ex){contents=ex.Message;}
            var view=Text(contents,12);view.FontFamily=new FontFamily("Consolas");view.IsTextSelectionEnabled=true;
            area.Children.Add(Card(log,"\uE9D5",new ScrollViewer{MaxHeight=230,Content=view},Note(path)));
        }
    }
    void AboutPage(){
        var v=typeof(App).Assembly.GetName().Version?.ToString(3);
        area.Children.Add(Card("StudioMute   "+v,"\uE720",
            Text(Portable?"Windows x64 · 便携版":"Windows x64 · 安装版"),
            Note("在本机或通过 SSH 控制 Studio One 混音器。虚拟 MIDI 仅传递控制消息。"),
            Note("安装版和便携版的配置分别保存。工程和音轨的识别取决于工程保存状态与当前远程分组。"),
            Btn("查看 GitHub 项目",()=>_=Launcher.LaunchUriAsync(new Uri("https://github.com/HuaHua-Technophile/StudioMute")))));
    }
}
