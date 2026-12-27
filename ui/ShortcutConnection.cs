using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace StudioMute;

sealed partial class SettingsWindow
{
    async Task VerifyShortcutTarget(Rule r,Dictionary<string,Snapshot>? snapshots=null){
        if(!r.HasChannelIds())throw new InvalidOperationException("请从当前工程重新选择通道。");
        var snapshot=snapshots?.GetValueOrDefault(r.host);
        if(snapshot==null){
            snapshot=(await Call("tracks",new Rule{host=r.host})).Deserialize<Snapshot>(json)
                ??throw new InvalidOperationException("未读取到工程。");
            CheckSnapshot(snapshot);
            if(snapshots!=null)snapshots[r.host]=snapshot;
        }
        if(!snapshot.verified)
            throw new InvalidOperationException("无法确认当前工程。请打开已保存的工程，并在机架电脑上运行 StudioMute 后台。");
        if(snapshot.song!=r.song)
            throw new InvalidOperationException($"当前打开的是「{snapshot.song}」。请在 {HostName(r.host)} 打开「{r.song}」，再点「重新连接」。");
        if(snapshot.bankSize>8)
            throw new InvalidOperationException("当前控制器分组超过 8 路，请在 Studio One 调整分组后重新连接。");
        if(!r.MatchesChannels((index,id)=>snapshot.tracks.Any(track=>track.index==index&&track.id==id)))
            throw new InvalidOperationException("原位置上的通道已变化。请在 Studio One 保存工程，再点「更改通道」重新选择。");
    }


    StackPanel ShortcutPanel(Rule rule,double width){
        var panel=Col();
        if(editingRule!=rule||!rule.HasChannelIds()){
            panel.Visibility=Visibility.Collapsed;
            return panel;
        }
        var view=shortcutView;
        bool Current()=>!closing&&page==Desk&&view==shortcutView&&editingRule==rule;
        var message=Note("正在核对机架…");
        message.TextWrapping=TextWrapping.NoWrap;
        message.TextTrimming=TextTrimming.CharacterEllipsis;
        var retry=new Button{Content="重新连接",VerticalAlignment=VerticalAlignment.Bottom,CornerRadius=new CornerRadius(6)};
        retry.Visibility=Visibility.Collapsed;
        var header=Split(Split(Row(Icon("\uE765"),Text("快捷键（可选）",15,true)),message),retry);
        message.MaxWidth=180;
        header.MinHeight=32;

        var editor=ShortcutEditor(rule,width,out var focusAfterCheck);
        var gate=new ContentControl{Content=editor,IsEnabled=false,
            HorizontalContentAlignment=HorizontalAlignment.Stretch};
        panel.Children.Add(header);
        panel.Children.Add(gate);
        async Task Check(){
            retry.IsEnabled=false;
            message.Text="正在核对机架…";
            ToolTipService.SetToolTip(message,"正在确认工程和通道标识。");
            try{
                await VerifyShortcutTarget(rule);
                if(!Current())return;
                message.Text="机架已核对";
                retry.Visibility=Visibility.Collapsed;
                ToolTipService.SetToolTip(message,"工程和通道标识已确认。");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(message,"工程和通道标识已确认。");
                gate.IsEnabled=true;
                focusAfterCheck?.Invoke();
            }catch(Exception ex){
                if(!Current())return;
                message.Text="机架核对失败";
                ToolTipService.SetToolTip(message,ex.Message);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(message,ex.Message);
                result.Text=ex.Message;
                retry.Visibility=Visibility.Visible;
                gate.IsEnabled=false;
            }finally{
                if(Current())retry.IsEnabled=true;
            }
        }
        retry.Click+=(_,_)=>_=Check();
        _=Check();
        return panel;
    }

    async Task VerifyEditedShortcuts(){
        var prior=configVersion==null?Array.Empty<Rule>():ParseRules(configVersion);
        var snapshots=new Dictionary<string,Snapshot>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<all.Count;i++){
            var rule=all[i];
            if(!rule.HasChannelIds()&&!rule.enabled)continue;
            if(!rule.Keys().Any(k=>k.Length>0)&&!rule.enabled)continue;
            var old=rule.id.Length==0?prior.ElementAtOrDefault(i):prior.FirstOrDefault(x=>x.id==rule.id);
            // Unrelated edits and disabling a rule must still work offline.
            if(old!=null&&old.Keys().SequenceEqual(rule.Keys())&&old.apps==rule.apps){
                bool sameTarget=old.host==rule.host&&old.track==rule.track&&old.song==rule.song&&
                    old.trackId==rule.trackId&&old.trackIds.SequenceEqual(rule.trackIds)&&old.group==rule.group&&old.tracks.SequenceEqual(rule.tracks);
                if(!rule.enabled||old.enabled&&sameTarget)continue;
            }
            try{await VerifyShortcutTarget(rule,snapshots);}
            catch(Exception ex){throw new RuleIssue(i,Desk,$"「{rule.label}」未保存。{ex.Message}");}
        }
    }
}
