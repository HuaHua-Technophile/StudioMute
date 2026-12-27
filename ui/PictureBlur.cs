using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.Imaging;

namespace StudioMute;

sealed partial class SettingsWindow
{
    const int MaxImageBlur=100;
    long pictureGeneration;
    bool pictureLoading;
    LoadedImageSurface? pictureSource;
    CompositionSurfaceBrush? pictureBrush;
    CompositionEffectBrush? pictureEffect;
    SpriteVisual? pictureVisual;
    Windows.Storage.Streams.IRandomAccessStream? pictureStream;

    void ReleasePicture(){
        pictureGeneration++;
        pictureLoading=false;
        if(pictureVisual!=null)ElementCompositionPreview.SetElementChildVisual(surface,null);
        pictureVisual?.Dispose();pictureVisual=null;
        pictureEffect?.Dispose();pictureEffect=null;
        pictureBrush?.Dispose();pictureBrush=null;
        pictureSource?.Dispose();pictureSource=null;
        pictureStream?.Dispose();pictureStream=null;
    }

    async void LoadGlassImage(string file){
        var version=++pictureGeneration;
        pictureLoading=true;
        bool Active()=>!closing&&!glassClosed&&version==pictureGeneration;
        Windows.Storage.Streams.IRandomAccessStream? pending=null;
        void Failed(){
            if(!Active())return;
            ReleasePicture();
            glassMessage=imageError="图片无法读取，已显示底色。请更换图片或切回桌面透视。";
        }
        try{
            if(!LocalImage(file))throw new IOException();
            using var input=File.OpenRead(file);
            if(input.Length is <=0 or >33554432)throw new IOException();
            var bytes=new byte[(int)input.Length];
            await input.ReadExactlyAsync(bytes);
            if(!Active())return;
            pending=new MemoryStream(bytes,false).AsRandomAccessStream();
            var decoder=await BitmapDecoder.CreateAsync(pending);
            if(!Active())return;
            if(!ValidDimensions(decoder.PixelWidth,decoder.PixelHeight))throw new IOException();
            pending.Seek(0);
            pictureStream=pending;
            pending=null;
            var source=pictureSource=LoadedImageSurface.StartLoadFromStream(pictureStream,new Windows.Foundation.Size(2560,2560));
            source.LoadCompleted+=(_,args)=>{
                if(!Active())return;
                if(args.Status!=LoadedImageSourceLoadStatus.Success){Failed();return;}
                try{
                    var compositor=ElementCompositionPreview.GetElementVisual(surface).Compositor;
                    pictureBrush=compositor.CreateSurfaceBrush(source);
                    pictureBrush.Stretch=CompositionStretch.UniformToFill;
                    pictureBrush.HorizontalAlignmentRatio=pictureBrush.VerticalAlignmentRatio=.5f;
                    pictureVisual=compositor.CreateSpriteVisual();
                    pictureVisual.RelativeSizeAdjustment=System.Numerics.Vector2.One;
                    pictureLoading=false;
                    ApplyPictureBlur();
                    if(windowsUi.AnimationsEnabled&&personal.opacity>0){
                        using var fade=compositor.CreateScalarKeyFrameAnimation();
                        fade.InsertKeyFrame(0f,0f);
                        fade.InsertKeyFrame(1f,1f);
                        fade.Duration=TimeSpan.FromMilliseconds(180);
                        pictureVisual.StartAnimation("Opacity",fade);
                    }
                    ElementCompositionPreview.SetElementChildVisual(surface,pictureVisual);
                }catch(Exception ex){App.Log(ex,"picture surface");Failed();}
            };
        }catch(Exception){Failed();}
        finally{pending?.Dispose();}
    }

    void ApplyPictureBlur(){
        if(pictureVisual==null||pictureBrush==null)return;
        if(personal.imageBlur==0){
            pictureVisual.Brush=pictureBrush;
            imageError="";
            return;
        }
        try{
            if(pictureEffect==null){
                using var blur=new GaussianBlurEffect{
                    Name="Picture",BorderMode=EffectBorderMode.Hard,
                    Source=new CompositionEffectSourceParameter("source")
                };
                using var factory=pictureVisual.Compositor.CreateEffectFactory(blur,new[]{"Picture.BlurAmount"});
                pictureEffect=factory.CreateBrush();
                pictureEffect.SetSourceParameter("source",pictureBrush);
            }
            pictureEffect.Properties.InsertScalar("Picture.BlurAmount",personal.imageBlur);
            pictureVisual.Brush=pictureEffect;
            imageError="";
        }catch(Exception ex){
            App.Log(ex,"picture blur");
            pictureVisual.Brush=pictureBrush;
            glassMessage=imageError="当前图形设备无法模糊图片，已显示原图。";
        }
    }
}
