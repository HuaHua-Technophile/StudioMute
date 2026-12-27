using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace StudioMute;

sealed partial class SettingsWindow
{
    bool TargetBound(Rule r)=>r.trackId.Length!=0||confirmedTargets.Contains(r);

    async Task VerifyShortcutTarget(Rule r){
        // Checking the saved draft must never send a MIDI command or enable a listener.
        if(!TargetBound(r))throw new InvalidOperationException("请先在控制面板选择通道或确认手动通道。");
        if(r.trackId.Length==0){
            var fields=(await Call("probe",r)).ToString().Split(" · ");
            if(fields.Length<4||!fields[1].StartsWith("Studio One ",StringComparison.Ordinal)||
               !fields[1].Contains(" 运行中",StringComparison.Ordinal))
                throw new InvalidOperationException("请先在目标电脑打开 Studio One。");
            if(r.host!=LocalKey&&!fields.Contains("已安装控制核心"))
                throw new InvalidOperationException("请在机架电脑安装 StudioMute 控制核心。");
            return;
        }
        var snapshot=(await Call("tracks",r)).Deserialize<Snapshot>(json)
            ??throw new InvalidOperationException("未读取到工程。");
        CheckSnapshot(snapshot);
        if(!snapshot.verified)
            throw new InvalidOperationException("无法确认当前工程。请打开已保存的工程，并在机架电脑上运行 StudioMute 后台。");
        if(snapshot.bankSize>8||snapshot.song!=r.song||
           !snapshot.tracks.Any(track=>track.index==r.track&&track.id==r.trackId))
            throw new InvalidOperationException("工程或通道已变化，请返回控制面板重新绑定。");
    }

    Rule? shortcutRule;
    FrameworkElement ConnectionAction(Rule rule){
        if(!TargetBound(rule))return Note("请先确认目标通道。");
        if(shortcutRule==rule)return new Border{Visibility=Visibility.Collapsed};
        var connect=Btn("连接并设置快捷键",()=>{
            selected=all.IndexOf(rule);
            shortcutRule=rule;
            device=rule.host;targetChosen=true;draftHost="";editingAddress=false;
            Render();
        });
        ToolTipService.SetToolTip(connect,"核对机架后，为该绑定设置快捷键。");
        return connect;
    }

    StackPanel ShortcutPanel(Rule rule){
        var panel=Col();
        if(shortcutRule!=rule||!TargetBound(rule)){
            panel.Visibility=Visibility.Collapsed;
            return panel;
        }
        var view=shortcutView;
        bool Current()=>!closing&&page==Desk&&view==shortcutView&&shortcutRule==rule;
        var message=Note($"正在核对 {HostName(rule.host)} 的 Studio One…");
        panel.Children.Add(message);
        async Task Check(){
            try{
                await VerifyShortcutTarget(rule);
                if(!Current())return;
                bool conflict=focusedConflict?.rule==rule;
                var editor=ShortcutEditor(rule);
                var fold=Foldout("快捷键（可选）",editor,conflict||(editingRule==rule?rule.Keys().Any(k=>k.Length>0):shortcutExpanded),
                    open=>shortcutExpanded=open,"快捷键 "+rule.label);
                panel.Children.Clear();
                panel.Children.Add(fold);
            }catch(Exception ex){
                if(!Current())return;
                message.Text=ex.Message;
                panel.Children.Add(Btn("重新连接",Render));
            }
        }
        _=Check();
        return panel;
    }
    bool shortcutExpanded=true;
    async Task VerifyEditedShortcuts(){
        var prior=configVersion==null?Array.Empty<Rule>():ParseRules(configVersion);
        for(int i=0;i<all.Count;i++){
            var rule=all[i];
            if(!rule.Keys().Any(k=>k.Length>0)&&(!rule.enabled||rule.trackId.Length==0))continue;
            var old=rule.id.Length==0?prior.ElementAtOrDefault(i):prior.FirstOrDefault(x=>x.id==rule.id);
            // Unrelated edits and disabling a rule must still work offline.
            if(old!=null&&old.Keys().SequenceEqual(rule.Keys())&&old.apps==rule.apps){
                bool sameTarget=old.host==rule.host&&old.track==rule.track&&old.song==rule.song&&
                    old.trackId==rule.trackId&&old.group==rule.group&&old.tracks.SequenceEqual(rule.tracks);
                if(!rule.enabled||old.enabled&&sameTarget)continue;
            }
            try{await VerifyShortcutTarget(rule);}
            catch(Exception ex){shortcutRule=rule;throw new RuleIssue(i,Desk,$"「{rule.label}」未保存。{ex.Message}");}
        }
    }
}
