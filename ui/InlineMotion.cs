using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace StudioMute;

sealed partial class SettingsWindow
{
    // A refresh can replace the card while the old close callback is pending.
    readonly Dictionary<FrameworkElement,Action> editorMotions=[];

    void AnimateEditor(FrameworkElement body,bool opening,Action? completed=null){
        double fromHeight=body.ActualHeight,opacity=body.Opacity;
        bool reversing=editorMotions.TryGetValue(body,out var cancel);
        cancel?.Invoke();
        if(!body.IsLoaded||closing)return;
        if(!windowsUi.AnimationsEnabled||body.ActualWidth<=0||fromHeight<=0){
            completed?.Invoke();
            return;
        }

        double width=body.ActualWidth,height=fromHeight;
        if(reversing&&opening){
            body.Measure(new Size(width,double.PositiveInfinity));
            height=body.DesiredSize.Height;
        }
        var motion=new Storyboard();
        var duration=new Duration(TimeSpan.FromMilliseconds(opening?180:135));
        void Add(string property,double from,double to){
            var animation=new DoubleAnimation{
                From=from,To=to,Duration=duration,
                EnableDependentAnimation=property=="Height",
                EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}
            };
            Storyboard.SetTarget(animation,body);
            Storyboard.SetTargetProperty(animation,property);
            motion.Children.Add(animation);
        }
        Add("Height",opening&&!reversing?0:fromHeight,opening?height:0);
        Add("Opacity",opening&&!reversing?0:opacity,opening?1:0);

        var clip=new RectangleGeometry{Rect=new Rect(0,0,width,opening&&!reversing?0:fromHeight)};
        var originalClip=body.Clip;
        bool active=true,resizePending=false;
        void End(bool commit){
            if(!active)return;
            active=false;
            editorMotions.Remove(body);
            body.SizeChanged-=Resize;
            body.Unloaded-=Unload;
            motion.Stop();
            body.Clip=originalClip;
            if(commit&&body.IsLoaded&&!closing)completed?.Invoke();
        }
        void Unload(object sender,RoutedEventArgs args)=>End(false);
        void Resize(object sender,SizeChangedEventArgs args){
            var size=args.NewSize;
            clip.Rect=new Rect(0,0,size.Width,size.Height);
            // Settle to natural layout if the pane or window changed width.
            if(!resizePending&&Math.Abs(size.Width-width)>1)
                resizePending=DispatcherQueue.TryEnqueue(()=>End(true));
        }
        editorMotions[body]=()=>End(false);
        body.Clip=clip;
        body.Unloaded+=Unload;
        body.SizeChanged+=Resize;
        motion.Completed+=(_,_)=>End(true);
        try{motion.Begin();}
        catch(Exception ex){
            App.TraceEvent("editor motion",ex.HResult.ToString("X"));
            End(true);
        }
    }
}
