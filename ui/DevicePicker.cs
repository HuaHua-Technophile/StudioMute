using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;
using Windows.System;

namespace StudioMute;

sealed partial class SettingsWindow
{
    AutoSuggestBox? setupDevice;
    bool editingAddress;
    Task? pickerScan;
    long pickerScannedAt;
    Action? openPicker;
    void FocusSetup(){
        var picker=setupDevice;
        picker?.DispatcherQueue.TryEnqueue(()=>{
            if(closing||page!=Desk||picker!=setupDevice||!picker.IsLoaded)return;
            picker.StartBringIntoView();
            picker.Focus(FocusState.Programmatic);
            openPicker?.Invoke();
        });
    }

    // Directory discovery is independent of the current rule and never starts SSH.
    async Task ScanPicker(){
        var known=Call("hosts",ActiveRule);
        var lan=Call("discover",ActiveRule);
        try{await Task.WhenAll(known,lan);}
        finally{
            if(known.IsCompletedSuccessfully)aliases=known.Result.Deserialize<string[]>()??[];
            if(lan.IsCompletedSuccessfully)nearby=lan.Result.Deserialize<string[]>()??[];
            pickerScannedAt=Environment.TickCount64;
        }
    }
    static bool IsDeviceAddress(string s)=>s.Length is >0 and <=255&&s[0]!='-'&&
        s.Any(char.IsAsciiLetterOrDigit)&&s.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or ':' or '_' or '-');

    Grid DevicePicker(bool first){
        string selected=targetChosen?HostName(device):"";
        var box=new AutoSuggestBox{
            PlaceholderText="选择电脑，或输入 SSH 别名、主机名、IP",
            Text=editingAddress?draftHost:selected,
            UpdateTextOnSelect=false,HorizontalAlignment=HorizontalAlignment.Stretch,
            MaxSuggestionListHeight=350
        };
        setupDevice=box;
        AutomationProperties.SetName(box,"Studio One 所在电脑");
        AutomationProperties.SetHelpText(box,"输入地址后按 Enter 添加并读取，按 Esc 取消。");
        static Button ActionButton(string label,string glyph){
            var b=new Button{Content=Icon(glyph),Width=38,Height=36,Padding=new Thickness(0),VerticalAlignment=VerticalAlignment.Center};
            AutomationProperties.SetName(b,label);
            ToolTipService.SetToolTip(b,label);
            return b;
        }
        // Reserve AutoSuggestBox's native query slot, to the right of its clear
        // button. One native input paints the full fill, outline and focus line.
        // An arrow opens suggestions; it must never submit a query over SSH.
        box.QueryIcon=new FontIcon {Glyph="\uE70D",Opacity=0};
        box.MinHeight=36;
        var drop=ActionButton("展开电脑列表","\uE70D");
        drop.Style=(Style)Application.Current.Resources["SubtleButtonStyle"];
        drop.Width=36;
        drop.Height=double.NaN;
        drop.MinHeight=0;
        drop.VerticalAlignment=VerticalAlignment.Stretch;
        drop.HorizontalAlignment=HorizontalAlignment.Right;
        drop.BorderThickness=new Thickness(0);
        drop.Content=Icon("\uE70D",12);
        var frame=new Grid();
        frame.Children.Add(box);
        frame.Children.Add(drop);
        Action<string>? pendingAction=null;
        const string prompt="选择电脑，或输入 SSH 别名、主机名、IP";
        void CancelAction(){
            if(pendingAction==null)return;
            pendingAction=null;
            box.PlaceholderText=prompt;
            result.Text="已取消设备操作。";
        }
        var refresh=ActionButton("刷新电脑列表","\uE72C");
        refresh.Style=(Style)Application.Current.Resources["SubtleButtonStyle"];
        refresh.HorizontalAlignment=HorizontalAlignment.Left;
        refresh.Width=34;
        refresh.Height=32;
        refresh.Margin=new Thickness(2,0,0,0);
        refresh.BorderThickness=new Thickness(0);
        refresh.Content=Icon("\uE72C",14);
        // Reserve the leading edge, leaving the native clear button and arrow alone.
        static TextBox? Editor(DependencyObject parent){
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){
                var child=VisualTreeHelper.GetChild(parent,i);
                if(child is TextBox editor)return editor;
                if(Editor(child) is {} found)return found;
            }
            return null;
        }
        box.Loaded+=(_,_)=>{
            if(Editor(box) is not {} input)return;
            var pad=input.Padding;
            input.Padding=new Thickness(40,pad.Top,pad.Right,pad.Bottom);
        };
        frame.Children.Add(refresh);

        bool Current()=>!closing&&page==Desk&&box==setupDevice&&box.IsLoaded;
        var refreshIcon=refresh.Content;
        var scanning=new ProgressRing{Width=17,Height=17,IsActive=false};
        AutomationProperties.SetName(scanning,"正在发现局域网设备");
        bool submitted=false,navigating=false,closeOnClick=false,dismissed=false;
        int generation=0;
        static bool Within(DependencyObject? source,UIElement container){
            for(var node=source;node!=null;node=VisualTreeHelper.GetParent(node))
                if(node==container)return true;
            return false;
        }
        bool HasInputFocus()=>box.XamlRoot is { } root&&Within(FocusManager.GetFocusedElement(root) as DependencyObject,box);
        void Dismiss(){
            generation++;
            navigating=false;
            dismissed=true;
            CancelAction();
            box.IsSuggestionListOpen=false;
        }
        // Blank areas cannot take focus. Move it only if the click has not
        // already focused another control, without consuming the click.
        PointerEventHandler outside=(_,e)=>{
            if(!Current()||e.OriginalSource is not DependencyObject source)return;
            if(Within(source,box)||Within(source,drop)||Within(source,refresh))return;
            if(!box.IsSuggestionListOpen&&!HasInputFocus())return;
            Dismiss();
            if(HasInputFocus())drop.Focus(FocusState.Pointer);
        };
        void Activation(object sender,WindowActivatedEventArgs e){
            if(!Current()||e.WindowActivationState!=WindowActivationState.Deactivated)return;
            Dismiss();
            if(HasInputFocus())drop.Focus(FocusState.Programmatic);
        }
        Grid? attached=null;
        box.Loaded+=(_,_)=>{
            if(attached!=null||glassRoot==null)return;
            attached=glassRoot;
            attached.AddHandler(UIElement.PointerPressedEvent,outside,true);
            Activated+=Activation;
        };
        box.Unloaded+=(_,_)=>{
            attached?.RemoveHandler(UIElement.PointerPressedEvent,outside);
            attached=null;
            Activated-=Activation;
            Dismiss();
            if(setupDevice==box){setupDevice=null;openPicker=null;}
        };
        void ResetInput(){
            editingAddress=false;
            draftHost="";
            Dismiss();
            box.Text=selected;
        }
        ToolTipService.SetToolTip(refresh,"刷新电脑列表，重新读取 SSH 别名并查找局域网中的 StudioMute");

        void Populate(){
            var text=draftHost.Trim();
            var keys=DevicesList();
            var rows=new List<Grid>();
            void Add(string host,string caption,string kind,string glyph){
                var label=Text(caption);
                label.TextTrimming=TextTrimming.CharacterEllipsis;
                label.TextWrapping=TextWrapping.NoWrap;
                var row=new Grid{ColumnSpacing=8};
                row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
                row.ColumnDefinitions.Add(new());
                row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
                var type=Note(kind);
                row.Children.Add(Icon(glyph));
                Grid.SetColumn(label,1);row.Children.Add(label);
                Grid.SetColumn(type,2);row.Children.Add(type);
                ToolTipService.SetToolTip(row,caption+" · "+kind);
                row.Tag=host;
                row.Padding=new Thickness(1,5,1,5);
                AutomationProperties.SetName(row,caption);
                rows.Add(row);
            }
            foreach(var key in keys){
                var caption=HostName(key);
                if(!caption.Contains(text,StringComparison.OrdinalIgnoreCase)&&!key.Contains(text,StringComparison.OrdinalIgnoreCase)
                    &&!(key==LocalKey&&Environment.MachineName.Contains(text,StringComparison.OrdinalIgnoreCase)))continue;
                var kind=key==LocalKey?Environment.MachineName:personal.hosts.Contains(key,StringComparer.OrdinalIgnoreCase)
                    ?"已保存":DeviceType(key,nearby,aliases);
                Add(key,caption,kind,key==LocalKey?"\uE7F8":"\uE839");
            }
            var address=Canonical(text);
            if(IsDeviceAddress(address)&&!keys.Contains(address,StringComparer.OrdinalIgnoreCase))
                Add(address,"添加并连接 "+address,"SSH","\uE710");
            box.ItemsSource=rows;
            box.IsSuggestionListOpen=rows.Count!=0;
        }
        async void Show(bool force=false){
            if(!Current()||submitted)return;
            if(!force&&box.IsSuggestionListOpen)return;
            var scanGeneration=++generation;
            dismissed=false;
            navigating=false;
            Populate();
            if(!force&&pickerScan is {IsCompleted:true}&&Environment.TickCount64-pickerScannedAt<5000)return;
            if(pickerScan==null||pickerScan.IsCompleted)pickerScan=ScanPicker();
            refresh.IsEnabled=false;
            scanning.IsActive=true;
            refresh.Content=scanning;
            try{
                await pickerScan;
                if(Current()&&scanGeneration==generation&&box.IsSuggestionListOpen&&!submitted&&!navigating)Populate();
                if(Current()&&scanGeneration==generation&&force&&!busy)result.Text=$"已刷新，发现 {nearby.Length} 台局域网设备。";
            }catch(Exception){
                if(Current()&&scanGeneration==generation&&force&&!busy)result.Text="刷新失败，仍可输入地址或选择已保存的电脑。";
            }finally{
                scanning.IsActive=false;
                refresh.Content=refreshIcon;
                refresh.IsEnabled=true;
            }
        }
        openPicker=()=>Show();
        box.GotFocus+=(_,_)=>{if(!box.IsSuggestionListOpen)Show();};
        box.LostFocus+=(_,_)=>{
            box.DispatcherQueue.TryEnqueue(()=>{
                if(Current()&&!HasInputFocus()&&!submitted)Dismiss();
            });
        };
        box.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler((_,_)=>{
            if(dismissed&&HasInputFocus())Show();
        }),true);
        box.TextChanged+=(_,args)=>{
            if(!Current()||args.Reason!=AutoSuggestionBoxTextChangeReason.UserInput)return;
            editingAddress=true;
            navigating=false;
            draftHost=box.Text;

            if(!HasInputFocus())return;
            dismissed=false;
            Populate();
        };
        // Replacing ItemsSource during arrow navigation loses the highlighted row.
        box.SuggestionChosen+=(_,_)=>navigating=true;
        box.PreviewKeyDown+=(_,e)=>{
            if(e.Key is VirtualKey.Up or VirtualKey.Down)navigating=true;
        };
        box.AddHandler(UIElement.KeyDownEvent,new KeyEventHandler((_,e)=>{
            if(e.Key!=VirtualKey.Escape||!Current())return;
            ResetInput();

        }),true);
        box.QuerySubmitted+=(_,args)=>{
            if(!Current()||submitted||busy)return;
            var chosen=(args.ChosenSuggestion as Grid)?.Tag as string;
            string host=chosen??Canonical(args.QueryText);
            if(!IsDeviceAddress(host)){
                result.Text="请输入 SSH 别名、主机名或 IP。";
                return;
            }
            if(host!=LocalKey&&!personal.hosts.Contains(host,StringComparer.OrdinalIgnoreCase)&&
                (chosen==null||!DevicesList().Contains(host,StringComparer.OrdinalIgnoreCase))){
                var previous=personal.hosts;
                personal.hosts=previous.Append(host).ToArray();
                if(!StoreUi()){personal.hosts=previous;return;}
            }
            submitted=true;
            var action=pendingAction;
            if(action==null)editingAddress=false;
            draftHost="";
            box.IsSuggestionListOpen=false;
            pendingAction=null;
            if(action==null)SelectTarget(host,true);
            else action(host);
        };
        // Focus moves before Click, which can already dismiss the popup.
        drop.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler((_,_)=>closeOnClick=box.IsSuggestionListOpen),true);
        drop.Click+=(_,_)=>{
            bool hide=closeOnClick||box.IsSuggestionListOpen;
            closeOnClick=false;
            if(hide)Dismiss();
            else FocusSetup();
        };
        refresh.Click+=(_,_)=>{
            CancelAction();
            box.Focus(FocusState.Programmatic);
            Show(true);
        };
        var actions=Row();
        actions.Spacing=6;
        {
            var host=device;
            void Option(string title,string glyph,Action action){
                var option=ActionLabel(Btn(title,()=>{if(Current()&&!busy)action();}),glyph);
                if(title=="读取工程通道")ToolTipService.SetToolTip(option,"读取这台电脑当前工程中已保存的通道、输入和输出");
                if(title=="检查机架环境")ToolTipService.SetToolTip(option,"检查 Studio One、StudioMute 后台、MIDI 服务和端口配置");
                actions.Children.Add(option);
            }
            if(!first){
                var status=ActionLabel(Btn("刷新静音状态",()=>{if(Current()&&!busy)_=RefreshStates();}),"\uE72C");
                ToolTipService.SetToolTip(status,"从后台读取所有已启用规则的静音反馈，不会切换声音");
                refreshers.Add(()=>{
                    status.Visibility=all.Any(r=>r.enabled)?Visibility.Visible:Visibility.Collapsed;
                    status.IsEnabled=!dirty&&loadError==null&&configVersion!=null;
                });
                actions.Children.Add(status);
            }
            void ForTarget(string task,Action<string> action){
                if(targetChosen&&!editingAddress){action(host);return;}
                pendingAction=action;
                box.PlaceholderText=$"选择要{task}的电脑";
                result.Text=$"请选择机架电脑以{task}，按 Esc 取消。";
                FocusSetup();
            }
            Option("读取工程通道","\uE8FD",()=>ForTarget("读取工程通道",h=>{editingAddress=false;SelectTarget(h,true);}));
            Option("检查机架环境","\uE9D9",()=>ForTarget("检查机架环境",h=>{
                if(!targetChosen||editingAddress){editingAddress=false;SelectTarget(h);}
                _=Run("probe",new Rule{host=h});
            }));
            if(targetChosen&&personal.hosts.Contains(host,StringComparer.OrdinalIgnoreCase)){
                Option("忘记设备","\uE74D",()=>{
                    var previous=personal.hosts;
                    personal.hosts=previous.Where(v=>!v.Equals(host,StringComparison.OrdinalIgnoreCase)).ToArray();
                    if(!StoreUi()){personal.hosts=previous;return;}
                    targetChosen=false;
                    editingAddress=false;
                    draftHost="";
                    device=first?LocalKey:ActiveRule.host;
                    projects.Remove(host);deviceInfo.Remove(host);Render();
                    result.Text="已从已保存的电脑中移除。SSH 配置和现有绑定仍然保留。";
                });
            }


        }
        var line=DetailActions(frame,actions,Math.Max(680,230+130*actions.Children.Count));
        line.ColumnSpacing=6;
        return line;
    }
}
