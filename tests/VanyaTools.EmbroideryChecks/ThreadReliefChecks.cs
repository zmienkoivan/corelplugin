using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VanyaTools.Native;

internal static class ThreadReliefChecks
{
    internal static void Run(string root,Action<bool,string> check)
    {
        var request=new EmbroideryRequest{OutputKind="uv-tpu",Description="Нашивка с машинной вышивкой"};string prompt=request.Prompt();
        check(new[]{"STITCH PLAN","staggered","local column","quarter-length","continuous positive support base","not luminance","not a blanket glossy"}.All(prompt.Contains),"Machine-stitch AI plan lacks local direction, endpoints or independent maps");
        var store=new EmbroideryStore(Path.Combine(root,"thread-projects"));var job=store.Create(request,null);
        string frozen=(string)job.Input(null)["prompt"];job.Request.Description="Different brief after creation";
        check((string)job.Input(null)["prompt"]==frozen,"Saved prompt changed across continuation");
        var json=new JavaScriptSerializer();var data=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(job.DirectoryPath,"job.json")));data.Remove("TpuStyleVersion");
        File.WriteAllText(Path.Combine(job.DirectoryPath,"job.json"),json.Serialize(data));File.Delete(Path.Combine(job.DirectoryPath,"prompt.txt"));var legacy=store.Last();
        check(legacy.Request.TpuStyleVersion==0&&((string)legacy.Input(null)["prompt"]).Contains("No real sewing"),"Old paid TPU job silently got a new prompt");
        check(new TpuReliefSettings().Texture==4,"New projects still default to global ribs");
        var src=Fixture(job);var settings=new TpuReliefSettings{HeightMm=.65,SmoothMm=0,EdgeBevelMm=0,FormRetention=0};
        var clock=Stopwatch.StartNew();var render=TpuReliefEngine.Render(src,settings,CancellationToken.None);clock.Stop();
        Console.WriteLine("AI-thread relief: "+src.Width+"x"+src.Height+", "+clock.ElapsedMilliseconds+" ms (synthetic height topology, no AI request).");
        check(render.PreviewColor!=null&&render.PreviewColor.IsFrozen&&render.PreviewNeutral.IsFrozen,"Full-detail thread preview missing");
        check(Bytes(render.Color).SequenceEqual(src.Color),"Preview lighting contaminated print colour");
        check(!Bytes(render.PreviewColor).SequenceEqual(Bytes(render.Color)),"Fine normals never reach 3D preview");
        var gloss=Bytes(render.Gloss);check(gloss[75*src.Width*4+70*4]==0,"Matte threads received a white specular brush");
        check(render.Height.All(v=>v>=0&&v<=settings.HeightMm+.000001&&!Single.IsNaN(v)),"Prepared stitch height outside bounds");
        check(render.Height.Where((v,i)=>src.White[i]<=5).All(v=>v==0),"Threads filled counters or background");
        double horizontal=Change(render,70,75,true),vertical=Change(render,70,75,false);
        check(vertical>horizontal*3,"AI local horizontal stitch direction replaced by a global field");
        horizontal=Change(render,340,75,true);vertical=Change(render,340,75,false);
        check(horizontal>vertical*2,"AI local vertical stitch direction lost");
        var original=(byte[])src.Color.Clone();for(int i=0;i<src.Color.Length;i+=4)src.Color[i]=src.Color[i+1]=src.Color[i+2]=0;
        var black=TpuReliefEngine.Render(src,settings,CancellationToken.None);src.Color=original;
        check(render.Height.SequenceEqual(black.Height),"Dark thread colour reduced geometric height");
        var deeper=settings.Copy();deeper.HeightMm*=2;var tall=TpuReliefEngine.Render(src,deeper,CancellationToken.None);
        check(render.Height.Zip(tall.Height,(a,b)=>Math.Abs(a*2-b)<1e-6).All(v=>v),"Maximum-height control not linear in millimetres");
        var without=settings.Copy();without.ThreadDepth=0;var body=TpuReliefEngine.Render(src,without,CancellationToken.None);
        check(body.Height.Where(v=>v>0).Select(v=>Math.Round(v,6)).Distinct().Count()==1,"Zero thread depth retained artificial waves");
        var rounded=settings.Copy();rounded.EdgeBevelMm=.3;var edge=TpuReliefEngine.Render(src,rounded,CancellationToken.None);
        check(edge.Height[60*src.Width+20]<render.Height[60*src.Width+20]&&edge.Height[60*src.Width+20]>0,"Edge bevel lost support or did not round the edge");
        var zeroClear=settings.Copy();zeroClear.ClearPercent=0;var noGloss=TpuReliefEngine.Render(src,zeroClear,CancellationToken.None);
        check(noGloss.Height.SequenceEqual(render.Height)&&Bytes(noGloss.Clear).All(v=>v==0),"CLEAR modified prepared thread heights");
        var flat=Fixture(job,true);var neutral=TpuReliefEngine.Render(flat,settings,CancellationToken.None);
        check(neutral.TextureNote.Contains("не различимы")&&neutral.Height.Where(v=>v>0).Select(v=>Math.Round(v,5)).Distinct().Count()==1,"Flat map hallucinated new stitches");
        var ramp=Fixture(job,true);for(int y=0;y<ramp.Height;y++)for(int x=0;x<ramp.Width;x++){int p=y*ramp.Width+x;if(ramp.White[p]>5)ramp.White[p]=(byte)(110+x*60/ramp.Width);}
        var corrected=TpuReliefEngine.Render(ramp,settings,CancellationToken.None);
        check(corrected.TextureNote.Contains("не различимы"),"Broad lighting ramp was amplified into thread texture");
        var halo=Fixture(job,true);halo.White[60*halo.Width+20]=6;var soft=TpuReliefEngine.Render(halo,settings,CancellationToken.None);
        check(soft.Height[60*halo.Width+20]<settings.HeightMm*.01,"Low-tone antialiasing inflated to a full-height rim");
        var retained=settings.Copy();retained.FormRetention=1;var macro=TpuReliefEngine.Render(ramp,retained,CancellationToken.None);
        check(macro.Height[70*ramp.Width+400]>macro.Height[70*ramp.Width+60],"Explicit macro-form retention did not restore the broad map");
        var mesh=TpuReliefMesh.Build(render);
        check(mesh.Top.Positions.Count<=321*321&&mesh.Top.IsFrozen&&mesh.Top.TriangleIndices.Count>0,"Fine texture caused unbounded preview mesh");
        using(var cancel=new CancellationTokenSource()){cancel.Cancel();bool stopped=false;try{TpuReliefMesh.Build(render,cancel.Token);}catch(OperationCanceledException){stopped=true;}check(stopped,"Mesh preparation ignored slider cancellation");}
        settings.Save(job);var saved=TpuReliefSettings.Load(job);check(saved.Texture==4&&saved.ThreadDepth==settings.ThreadDepth,"AI-thread parameters not restored");
        new TpuReliefSettings{Texture=1,Angle=76}.Save(job);check(TpuReliefSettings.Load(job).Texture==1,"Existing procedural project silently changed style");settings.Save(job);
        string export=Path.Combine(root,"thread-export");TpuReliefEngine.Export(render,export);var manifest=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(export,"relief.json")));
        check((bool)manifest["preview_lighting_in_print"]==false&&((string)manifest["texture_pipeline"]).Contains("AI stitch topology"),"Export lost geometric/preview separation");
        string output=Environment.GetEnvironmentVariable("VANYA_EMBROIDERY_RENDER");if(!String.IsNullOrEmpty(output))
        {
            Directory.CreateDirectory(output);EmbroideryImages.Save(render.PreviewColor,Path.Combine(output,"ai-thread-preview.png"));EmbroideryImages.Save(render.White8,Path.Combine(output,"ai-thread-height.png"));EmbroideryImages.Save(render.Color,Path.Combine(output,"ai-thread-print-colour.png"));
        }
        Ui(src,check,output);
    }
    private static void Ui(TpuReliefSource source,Action<bool,string> check,string output)
    {
        var window=new TpuReliefWindow(source);var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        T Field<T>(string name)=>(T)window.GetType().GetField(name,flags).GetValue(window);
        void Wait(Task task)
        {
            var deadline=DateTime.UtcNow.AddSeconds(20);while(!task.IsCompleted&&DateTime.UtcNow<deadline){var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));Dispatcher.PushFrame(frame);Thread.Sleep(2);}check(task.IsCompleted,"Thread UI render stalled");task.GetAwaiter().GetResult();
        }
        var content=(FrameworkElement)window.Content;
        using(var host=new HwndSource(new HwndSourceParameters("Offline machine-thread relief"){Width=1100,Height=820,WindowStyle=0}))
        try
        {
            host.RootVisual=content;content.Measure(new Size(1100,820));content.Arrange(new Rect(0,0,1100,820));content.UpdateLayout();Wait(window.Rebuild());Field<DispatcherTimer>("_timer").Stop();
            var first=Field<TpuReliefRender>("_ready");check(Field<ComboBox>("_texture").SelectedIndex==4&&first.PreviewColor!=null,"UI opened legacy ribs for new thread settings");
            check(window.Scene.ShowColor&&Field<CheckBox>("_colorView").IsChecked==true,"Colour view checkbox disagrees with material state");
            Field<Dictionary<string,Slider>>("_sliders")["ThreadDepth"].Value=.5;Field<DispatcherTimer>("_timer").Stop();Wait(window.Rebuild());var next=Field<TpuReliefRender>("_ready");
            check(next.Settings.ThreadDepth==.5&&!next.Height.SequenceEqual(first.Height),"Thread-depth slider has no geometric effect");
            var image=new RenderTargetBitmap(1100,820,96,96,PixelFormats.Pbgra32);var background=new DrawingVisual();using(var dc=background.RenderOpen())dc.DrawRectangle(Brushes.White,null,new Rect(0,0,1100,820));image.Render(background);image.Render(content);
            if(!String.IsNullOrEmpty(output))EmbroideryImages.Save(image,Path.Combine(output,"machine-thread-window.png"));
            var screen=Bytes(image);int blue=0,gold=0;for(int y=100;y<600;y++)for(int x=300;x<1080;x++){int p=(y*1100+x)*4;int b=screen[p],g=screen[p+1],r=screen[p+2];if(b>60&&b>r*1.4&&b>g*1.1)blue++;if(r>80&&r>b*1.4&&g>b*1.2)gold++;}
            check(blue>1000&&gold>1000,"3D material washed coloured thread previews to white: "+blue+" / "+gold);
        }
        finally{host.RootVisual=null;window.Close();}
    }
    private static double Change(TpuReliefRender render,int x,int y,bool alongX)
    {
        double sum=0;int w=render.Source.Width;for(int i=0;i<40;i++){int p=(y+(alongX?0:i))*w+x+(alongX?i:0);sum+=Math.Abs(render.Height[p+(alongX?1:w)]-render.Height[p]);}return sum;
    }
    private static byte[] Bytes(System.Windows.Media.Imaging.BitmapSource image){int stride=(image.PixelWidth*image.Format.BitsPerPixel+7)/8;var bytes=new byte[stride*image.PixelHeight];image.CopyPixels(bytes,stride,0);return bytes;}
    private static TpuReliefSource Fixture(EmbroideryJob job,bool flat=false)
    {
        int w=512,h=384;var src=new TpuReliefSource{Job=job,Width=w,Height=h,WidthMm=40,HeightMm=30,Registered=true,Alignment=1,Color=new byte[w*h*4],White=new byte[w*h],Clear=new byte[w*h]};
        for(int y=30;y<350;y++)for(int x=20;x<492;x++)
        {
            if(x>245&&x<276||x>=90&&x<150&&y>=140&&y<230)continue;
            int p=y*w+x;bool left=x<256;double across=(left?y:x)%6-2.5;
            double crown=Math.Sqrt(Math.Max(0,1-Math.Pow(across/2.7,2)));
            double end=left?1:1-.45*Math.Exp(-Math.Pow(((y+(x/6%4)*8)%32-16)/2d,2));
            src.White[p]=flat?(byte)150:(byte)(115+95*crown*end);
            src.Color[p*4]=(byte)(left?150:50);src.Color[p*4+1]=(byte)(left?85:180);src.Color[p*4+2]=(byte)(left?30:220);src.Color[p*4+3]=255;src.Clear[p]=left?(byte)0:(byte)100;
        }
        return src;
    }
}
