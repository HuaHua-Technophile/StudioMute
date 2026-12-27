using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace StudioMute;

sealed partial class SettingsWindow
{
    // Keep the full form measured at its final width. Only its viewport changes
    // height, so the fields never reflow as the card opens.
    sealed class EditorReveal
    {
        readonly FrameworkElement content;
        readonly FrameworkElement name;
        readonly TextBlock label;
        readonly Func<bool> animationsEnabled;
        readonly RectangleGeometry clip=new();
        readonly StackPanel viewport=new();
        Storyboard? motion;
        bool closing;
        internal FrameworkElement View=>viewport;

        internal EditorReveal(FrameworkElement content,FrameworkElement name,TextBlock label,bool animateOpening,Func<bool> animationsEnabled){
            this.content=content;
            this.name=name;
            this.label=label;
            this.animationsEnabled=animationsEnabled;
            viewport.Children.Add(content);
            if(animateOpening&&animationsEnabled()){
                viewport.Height=0;
                viewport.Opacity=name.Opacity=0;
                viewport.Clip=clip;
            }else label.Opacity=0;

            viewport.Loaded+=Loaded;
            viewport.Unloaded+=Unload;
        }

        // ActualHeight can report the full child size even at Height=0.
        // Follow the animated layout constraint instead of the measured content.
        void SyncClip(object? sender,object args){
            if(double.IsFinite(viewport.Height))
                clip.Rect=new Rect(0,0,viewport.ActualWidth,viewport.Height);
        }
        void Loaded(object sender,RoutedEventArgs args){
            viewport.Loaded-=Loaded;
            if(viewport.Height==0&&!closing)
                viewport.DispatcherQueue.TryEnqueue(()=>{
                    if(viewport.IsLoaded&&!closing)Play(true,null);
                });
        }
        void Unload(object sender,RoutedEventArgs args){
            motion?.Stop();
            motion=null;
            CompositionTarget.Rendering-=SyncClip;
            viewport.Unloaded-=Unload;
        }
        internal void Close(Action done){
            closing=true;
            Play(false,done);
        }

        void Play(bool open,Action? done){
            double start=open?0:double.IsFinite(viewport.Height)?viewport.Height:viewport.ActualHeight;
            double alpha=viewport.Opacity,field=name.Opacity,labelOpacity=label.Opacity;
            CompositionTarget.Rendering-=SyncClip;
            motion?.Stop();
            motion=null;
            void Settle(){
                CompositionTarget.Rendering-=SyncClip;
                viewport.Height=open?double.NaN:0;
                viewport.Opacity=name.Opacity=open?1:0;
                label.Opacity=open?0:1;
                viewport.Clip=null;
                done?.Invoke();
            }
            if(!animationsEnabled()||viewport.ActualWidth<=0){Settle();return;}
            content.Measure(new Size(viewport.ActualWidth,double.PositiveInfinity));
            double end=open?content.DesiredSize.Height:0;
            if(Math.Abs(start-end)<1){Settle();return;}
            viewport.Height=start;
            clip.Rect=new Rect(0,0,viewport.ActualWidth,start);
            viewport.Clip=clip;
            var board=motion=new Storyboard();
            void Add(DependencyObject element,string property,double from,double to,int ms){
                var animation=new DoubleAnimation{
                    From=from,To=to,Duration=new Duration(TimeSpan.FromMilliseconds(ms)),
                    EnableDependentAnimation=property=="Height",
                    EasingFunction=new CubicEase{EasingMode=EasingMode.EaseInOut}
                };
                Storyboard.SetTarget(animation,element);
                Storyboard.SetTargetProperty(animation,property);
                board.Children.Add(animation);
            }
            Add(viewport,"Height",start,end,open?245:185);
            Add(viewport,"Opacity",alpha,open?1:0,open?195:150);
            Add(name,"Opacity",field,open?1:0,155);
            Add(label,"Opacity",labelOpacity,open?0:1,155);
            board.Completed+=(_,_)=>{
                if(motion!=board)return;
                motion=null;
                board.Stop();
                Settle();
            };
            CompositionTarget.Rendering+=SyncClip;
            try{board.Begin();}
            catch(Exception ex){
                App.TraceEvent("editor motion",ex.HResult.ToString("X"));
                motion=null;
                board.Stop();
                Settle();
            }
        }
    }
}
