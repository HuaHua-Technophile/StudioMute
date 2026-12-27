using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace StudioMute;

sealed partial class SettingsWindow
{
    // A token belongs to one preview session, not to a rule. Delayed edits
    // from a second window must never resurrect a superseded preview.
    string? previewToken;
    Rule? previewRule;
    Button? stopPreviewButton;
    readonly DispatcherTimer previewExpiry = new(){Interval=TimeSpan.FromSeconds(5)};
    readonly DispatcherTimer previewChanges = new(){Interval=TimeSpan.FromMilliseconds(45)};
    readonly DispatcherTimer previewWatch = new(){Interval=TimeSpan.FromMilliseconds(500)};
    bool previewReading;
    int previewRevision;
    const string LivePreviewHint="正在预览。修改会实时更新，停止调整 5 秒后结束。";
    bool previewSending,previewPending;
    string? previewStart;

    void InitPreview(){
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

    FrameworkElement PreviewButtons(){
        stopPreviewButton=Btn("停止预览",()=>{EndPreview();result.Text="已停止预览。";});
        stopPreviewButton.Visibility=previewToken==null?Visibility.Collapsed:Visibility.Visible;
        var play=Btn("预览浮窗",StartPreview,true);
        ToolTipService.SetToolTip(play,"预览 5 秒。调整会实时更新，离开本页会停止，不会改变静音状态。");
        return Row(Btn("刷新显示器",()=>_=Discover()),stopPreviewButton,play);
    }

    void StartPreview(){
        if(closing||busy||page!=Overlay||loadError!=null)return;
        previewRule=ActiveRule;
        previewRevision++;
        previewToken??=Guid.NewGuid().ToString("N");
        previewStart=previewToken;
        previewExpiry.Stop();
        stopPreviewButton!.Visibility=Visibility.Visible;
        previewPending=true;
        PumpPreview();
    }

    void QueuePreviewUpdate(){
        if(previewToken==null||page!=Overlay||previewRule!=ActiveRule)return;
        previewPending=true;
        if(!previewChanges.IsEnabled)previewChanges.Start();
    }

    void EndPreview(bool notify=true){
        var token=previewToken;
        previewWatch.Stop();
        previewChanges.Stop();
        previewExpiry.Stop();
        previewPending=false;
        previewRule=null;
        previewStart=previewToken=null;
        if(!closing && stopPreviewButton!=null)stopPreviewButton.Visibility=Visibility.Collapsed;
        if(!closing&&result.Text==LivePreviewHint)result.Text="预览已结束。";
        if(notify&&token!=null&&stateReader.Connected)_=StopPreviewAsync(token);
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
