using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace StudioMute;

sealed partial class SettingsWindow
{
    // A token belongs to one preview session, not to a rule. Delayed edits
    // from a second window must never resurrect a superseded preview.
    string? previewToken;
    Rule? previewRule;
    Button? previewButton;
    readonly DispatcherTimer previewExpiry = new(){Interval=TimeSpan.FromSeconds(5)};
    readonly DispatcherTimer previewChanges = new(){Interval=TimeSpan.FromMilliseconds(45)};
    readonly DispatcherTimer previewWatch = new(){Interval=TimeSpan.FromMilliseconds(500)};
    bool previewReading;
    int previewRevision;
    const string LivePreviewHint="正在预览。修改会实时更新，停止调整 5 秒后结束。";
    bool previewSending,previewPending;
    string? previewStart;

    sealed record DragPosition(string screen,string position,int x,int y);
    Rule? draggedRule;
    readonly DispatcherTimer dragWatch=new(){Interval=TimeSpan.FromMilliseconds(150)};
    void ReceiveDrag(){
        if(closing||previewToken==null||previewRule is not {} rule)return;
        var file=Path.Combine(Folder,"preview-"+previewToken+".json");
        try{
            if(!File.Exists(file))return;
            // Claim a completed write without deleting a newer drag.
            var claimed=file+".read";
            File.Move(file,claimed,true);
            DragPosition? pos;
            try{pos=System.Text.Json.JsonSerializer.Deserialize<DragPosition>(ReadJson(claimed)??"",fileJson);}
            finally{File.Delete(claimed);}
            if(pos==null||pos.position!="top-left"||pos.x is <0 or >8192||pos.y is <0 or >8192||
               pos.screen==null||pos.screen.Length>128||!rule.draggable||rule.through||
               (all.Count==1&&rule.style=="edge")||!all.Contains(rule))return;
            (rule.screen,rule.position,rule.x,rule.y)=(pos.screen,pos.position,pos.x,pos.y);
            draggedRule=rule;
            Mark();
            if(page==Overlay&&rule==OverlaySettings)Render();
            result.Text=OnlyDragChanges(rule)?"位置已更新，预览结束时自动保存。":"位置已更新，请保存更改。";
        }catch(Exception ex){
            App.Log(ex,"preview position");
            result.Text="未能读取拖动位置，请重新拖动。";
        }
    }

    bool OnlyDragChanges(Rule rule){
        if(loadError!=null||needsReload||!all.Contains(rule))return false;
        var prior=configVersion==null?[new Rule{enabled=false}]:ParseRules(configVersion);
        if(prior.Length!=all.Count||prior[0].advertise!=advertise)return false;
        prior[0].advertise=false;
        var old=prior[all.IndexOf(rule)];
        (old.screen,old.position,old.x,old.y,old.draggable,old.through)=
            (rule.screen,rule.position,rule.x,rule.y,rule.draggable,rule.through);
        Rule.ShareOverlay(prior);
        return System.Text.Json.JsonSerializer.Serialize(prior)==System.Text.Json.JsonSerializer.Serialize(all);
    }

    void InitPreview(){
        dragWatch.Tick+=(_,_)=>ReceiveDrag();
        previewWatch.Tick+=async (_,_)=>{
            if(closing||previewReading||previewSending||previewPending||previewToken==null)return;
            var token=previewToken;
            int revision=previewRevision;
            previewReading=true;
            try{
                bool active=stateReader.Connected&&await stateReader.PreviewActiveAsync(token);
                if(!active&&!closing&&revision==previewRevision&&token==previewToken)
                    EndPreview(false);
            }catch(Exception){/* The local expiry timer remains authoritative on disconnect. */}
            finally{previewReading=false;}
        };
        previewExpiry.Tick+=(_,_)=>EndPreview();
        previewChanges.Tick+=(_,_)=>{
            previewChanges.Stop();
            PumpPreview();
        };
    }

    void SyncPreviewButton(){
        if(previewButton==null)return;
        bool active=previewToken!=null;
        string title=active?"停止预览":"预览浮窗";
        previewButton.Content=Row(Icon(active?"\uE71A":"\uE768",13),Text(active?"停止":"预览"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(previewButton,title);
        ToolTipService.SetToolTip(previewButton,active?title:"预览 5 秒，调整时实时更新，不改变静音状态。");
    }
    Button PreviewButton(){
        previewButton=Btn("",()=>{
            if(previewToken==null)StartPreview();
            else{result.Text="已停止预览。";EndPreview();}
        },true);
        SyncPreviewButton();
        return previewButton;
    }

    void StartPreview(){
        if(closing||busy||page!=Overlay||loadError!=null)return;
        draggedRule=null;
        previewRule=OverlaySettings;
        dragWatch.Start();
        previewRevision++;
        previewToken??=Guid.NewGuid().ToString("N");
        previewStart=previewToken;
        previewExpiry.Stop();
        SyncPreviewButton();
        previewPending=true;
        PumpPreview();
    }

    void QueuePreviewUpdate(){
        if(previewToken==null||page!=Overlay||previewRule!=OverlaySettings)return;
        previewPending=true;
        if(!previewChanges.IsEnabled)previewChanges.Start();
    }

    void EndPreview(bool notify=true){
        dragWatch.Stop();
        ReceiveDrag();
        var moved=draggedRule;
        draggedRule=null;
        var token=previewToken;
        previewWatch.Stop();
        previewChanges.Stop();
        previewExpiry.Stop();
        previewPending=false;
        previewRule=null;
        previewStart=previewToken=null;
        if(!closing)SyncPreviewButton();
        if(!closing&&result.Text==LivePreviewHint)result.Text="预览已结束。";
        if(notify&&token!=null&&stateReader.Connected)_=StopPreviewAsync(token);
        if(moved!=null&&!closing&&!busy&&!confirming){
            if(OnlyDragChanges(moved))_=Run("save");
            else result.Text="已保留拖动位置，请点击「保存更改」一起保存。";
        }
    }

    async Task StopPreviewAsync(string token){
        try{await stateReader.PreviewAsync("preview-stop",token,null);}
        catch(Exception e){App.TraceEvent("preview stop",e.GetType().Name);}
    }

    async void PumpPreview(){
        if(previewSending||!previewPending||closing||previewToken==null||previewRule==null)return;
        string token=previewToken;
        bool start=previewStart==token;
        previewSending=true;
        previewPending=false;
        try{
            if(start&&!stateReader.Connected)await Call("ensure",previewRule);
            if(closing||token!=previewToken||previewRule==null)return;
            var demo=Preview(previewRule);
            foreach(var row in demo.rules.Prepend(demo))ValidateVisuals(row);
            if(start)previewStart=null;
            await stateReader.PreviewAsync(start?"preview":"preview-update",token,demo);
            if(closing||token!=previewToken)return;
            previewExpiry.Stop();
            previewExpiry.Start();
            if(!previewWatch.IsEnabled)previewWatch.Start();
            if(start)result.Text=LivePreviewHint;
        }catch(Exception ex){
            if(!closing&&token==previewToken){
                EndPreview();
                result.Text="预览已停止。"+ex.Message;
            }
        }finally{
            previewSending=false;
            if(!closing&&previewPending&&!previewChanges.IsEnabled)previewChanges.Start();
        }
    }
}
