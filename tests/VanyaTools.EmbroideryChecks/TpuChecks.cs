using System;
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

internal static class TpuChecks
{
    private static Action<bool,string> Check;
    private static readonly BindingFlags Flags=BindingFlags.Instance|BindingFlags.NonPublic;
    private static T Field<T>(object value,string name)=>(T)value.GetType().GetField(name,Flags).GetValue(value);
    private static void Reject(Action action,string message){try{action();}catch(Exception e)when(e is ArgumentException||e is InvalidOperationException||e is IOException||e is InvalidDataException){Check(true,message);return;}throw new Exception(message);}
    internal static void Run(string root,Action<bool,string> check)
    {
        Check=check;
        Artwork(root);
        Patch();
        foreach(string model in new[]{"google/nano-banana-pro","google/nano-banana-2"})
        {
            var request=Request();request.Model=model;request.WidthMm=250;request.Validate(false);
            var input=request.Input(null);string prompt=(string)input["prompt"];
            Check(new[]{"TOP LEFT","TOP RIGHT","BOTTOM LEFT","BOTTOM RIGHT","NO MIRRORING","WHITE ink","GEOMETRIC HEIGHT DATA","CLEAR ACCENT MASK","CRITICAL REGISTRATION"}.All(prompt.Contains),"TPU prompt lacks data/registration contract");
            Check((string)input["resolution"]=="4K"&&input.Count==(model.EndsWith("pro")?5:4),"TPU creates extra analysis or wrong-size request");
            Check(!prompt.Contains("Actual hoop"),"Needle hoop restrictions leaked into direct TPU printing");
        }
        var store=new EmbroideryStore(Path.Combine(root,"tpu"));var job=store.Create(Request(),null);Sheet(job.RawPath);
        var result=EmbroideryService.Run(job,"",true,null,CancellationToken.None);
        var source=result.Relief;Check(source!=null&&source.Registered&&source.Alignment>.99,"Registered synthetic TPU sheet rejected");
        int sends=0;var generated=store.Create(Request(),null);
        EmbroideryWorker worker=(model,key,input,output,progress,cancel,resume)=>{sends++;Check(!resume&&((string)input["prompt"]).Contains("CRITICAL REGISTRATION"),"TPU worker received a second or wrong request");File.Copy(job.RawPath,output);};
        var produced=EmbroideryService.Run(generated,"synthetic",false,null,CancellationToken.None,worker);
        EmbroideryService.Run(generated,"",true,null,CancellationToken.None,worker);
        Check(sends==1&&produced.Relief.Registered,"TPU reuse sent an extra paid request");
        Check(result.Frames.Length==4&&result.Frames[0].CanInsert&&!result.Frames[1].CanInsert&&!result.Frames[2].CanInsert,"Data maps can be accidentally inserted as RGB technical inks");
        Check(result.Frames.Take(3).All(f=>Math.Abs(f.WidthMm-source.WidthMm)<.001&&Math.Abs(f.HeightMm-source.HeightMm)<.001),"Maps cropped or scaled independently");
        Check(result.Frames.Take(3).Select(f=>EmbroideryImages.Load(f.Path).PixelWidth).Distinct().Count()==1,"Registered frame pixel widths differ");
        Check(source.Color.Where((v,i)=>i%4==3).Count(v=>v==0)>0&&source.White.Any(v=>v==0),"Counters or outer margin lost");
        var settings=new TpuReliefSettings{Texture=0,HeightMm=.65,SmoothMm=0};var a=TpuReliefEngine.Render(source,settings,CancellationToken.None);
        settings.HeightMm=1.3;var b=TpuReliefEngine.Render(source,settings,CancellationToken.None);
        Check(a.Height.Zip(b.Height,(x,y)=>Math.Abs(x*2-y)<1e-6).All(v=>v),"Height slider does not change real mesh heights linearly");
        Check(a.Color.PixelWidth==a.White16.PixelWidth&&a.White16.PixelWidth==a.Clear.PixelWidth&&Math.Abs(a.Color.DpiX-a.White16.DpiX)<.01,"Export channel geometry differs");
        Check(a.White16.Format==PixelFormats.Gray16&&a.White8.Format==PixelFormats.Gray8,"Height master is not linear grayscale data");
        var originalColor=(byte[])source.Color.Clone();for(int i=0;i<source.Color.Length;i+=4)source.Color[i]=source.Color[i+1]=source.Color[i+2]=0;
        var black=TpuReliefEngine.Render(source,new TpuReliefSettings{Texture=0,HeightMm=.65,SmoothMm=0},CancellationToken.None);source.Color=originalColor;
        Check(a.Height.SequenceEqual(black.Height),"Black artwork becomes low relief through colour luminance");
        settings.ClearPercent=0;var c=TpuReliefEngine.Render(source,settings,CancellationToken.None);
        Check(c.Height.SequenceEqual(b.Height)&&Bytes(c.Clear).All(v=>v==0),"CLEAR changes relief geometry or does not disable accents");
        Check(Bytes(a.Clear).Where(v=>v>0).Any(),"CLEAR accents vanished");
        settings.Detail=0;var flat=TpuReliefEngine.Render(source,settings,CancellationToken.None);
        Check(flat.Height.Where(v=>v>0).Select(v=>Math.Round(v,5)).Distinct().Count()==1,"Detail slider does not flatten the data");
        foreach(int mode in new[]{1,2,3})
        {
            settings.Texture=mode;settings.Detail=1;settings.SmoothMm=.08;
            var render=TpuReliefEngine.Render(source,settings,CancellationToken.None);
            Check(render.Height.All(v=>!Single.IsNaN(v)&&v>=0&&v<=settings.HeightMm+.000001),"Procedural relief exceeds maximum height");
            Check(render.Height.Where((v,i)=>source.White[i]<=5).All(v=>v==0),"Generated fibres fill holes or outside area");
        }
        settings.Texture=1;settings.Angle=0;var before=TpuReliefEngine.Render(source,settings,CancellationToken.None);settings.Angle=75;var after=TpuReliefEngine.Render(source,settings,CancellationToken.None);
        Check(!before.Height.SequenceEqual(after.Height),"Thread direction does not affect geometry");
        var mesh=TpuReliefMesh.Build(after);
        Check(mesh.Top.IsFrozen&&mesh.Sides.IsFrozen&&mesh.Top.TriangleIndices.Count>0,"Native 3D surface missing or unsafe across threads");
        var ta=mesh.Top.Positions[mesh.Top.TriangleIndices[0]];var tb=mesh.Top.Positions[mesh.Top.TriangleIndices[1]];var tc=mesh.Top.Positions[mesh.Top.TriangleIndices[2]];
        Check(System.Windows.Media.Media3D.Vector3D.CrossProduct(tb-ta,tc-ta).Y>0,"Relief top face points down and hides selective varnish lighting");
        Check(mesh.Top.Positions.Count<=321*321&&mesh.Top.TriangleIndices.All(i=>i>=0&&i<mesh.Top.Positions.Count),"Native preview unbounded or has invalid indices");
        Check(mesh.Top.Positions.All(p=>!Double.IsNaN(p.X+p.Y+p.Z)&&!Double.IsInfinity(p.X+p.Y+p.Z)),"Mesh has non-finite vertices");
        settings.Save(job);Check(TpuReliefSettings.Load(job).Angle==75,"Local adjustments not restored");
        var badSetting=new TpuReliefSettings{HeightMm=Double.NaN};Reject(()=>badSetting.Validate(),"Non-finite print height accepted");
        using(var cancel=new CancellationTokenSource()){cancel.Cancel();try{TpuReliefEngine.Render(source,settings,cancel.Token);throw new Exception("Cancellation ignored");}catch(OperationCanceledException){Check(true,"Cancellation");}}
        string target=Path.Combine(root,"tpu-export");TpuReliefEngine.Export(after,target);
        Check(Directory.GetFiles(target).Length==6,"Registered export package incomplete");
        var metadata=new JavaScriptSerializer().DeserializeObject(File.ReadAllText(Path.Combine(target,"relief.json"))) as System.Collections.Generic.Dictionary<string,object>;
        Check(!(bool)metadata["printer_calibrated"]&&(string)metadata["workflow"]=="direct TPU, no mirror"&&Convert.ToDouble(metadata["relief_max_mm"])==settings.HeightMm,"Export pretends to have a calibrated printer profile or mirrors the artwork");
        using(var stream=File.OpenRead(Path.Combine(target,"01-WHITE-height-16bit.tif")))
        {
            var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
            Check(frame.Format==PixelFormats.Gray16&&frame.PixelWidth==source.Width&&frame.PixelHeight==source.Height,"16-bit TIFF dimensions or format changed");
            Check(Bytes(frame).SequenceEqual(Bytes(after.White16)),"TIFF encoder altered linear height values");
            Check(frame.ColorContexts==null||frame.ColorContexts.Count==0,"Height map received a colour-management profile");
        }
        Reject(()=>TpuReliefEngine.Export(after,target),"Export overwrote existing files");
        foreach(string failure in new[]{"shift","color","background","empty"})
        {
            var invalid=store.Create(Request(),null);Sheet(invalid.RawPath,failure);var bad=EmbroideryImages.Prepare(invalid,CancellationToken.None);
            Check(!bad.Relief.Registered&&!bad.Frames[0].CanInsert,"Unsafe AI map accepted: "+failure);
            Reject(()=>TpuReliefEngine.Render(bad.Relief,settings,CancellationToken.None),"Unregistered data reached export: "+failure);
            Check(File.Exists(invalid.RawPath),"Bad paid answer deleted");
        }
        Ui(source,root);
        var tab=new EmbroideryTab(()=>"forbidden",()=>throw new Exception("No Corel"),(_,__)=>{},_=>{},store,(_,__)=>false);
        Field<ComboBox>(tab,"_mode").SelectedIndex=1;Field<TextBox>(tab,"_description").Text="Нашивка TPU";
        Field<System.Collections.Generic.Dictionary<string,TextBox>>(tab,"_fields")["HoopWidthMm"].Text="";
        var requestRead=(EmbroideryRequest)tab.GetType().GetMethod("Read",Flags).Invoke(tab,null);
        Check(requestRead.OutputKind=="uv-tpu"&&Field<StackPanel>(tab,"_hoopSettings").Visibility==Visibility.Collapsed,"Hidden embroidery controls block TPU mode");
        tab.GetType().GetMethod("Show",Flags).Invoke(tab,new object[]{result});
        Check(Field<StackPanel>(tab,"_cards").Children.OfType<Button>().Any(button=>button.Name=="TpuReliefOpen"&&button.IsEnabled),"AI result has no native 3D entry");
    }
    private static void Patch()
    {
        var image=TpuReliefSample.Create();
        var tab=new TpuReliefTab(()=>throw new Exception("Unrequested capture"),(_,__)=>{});
        tab.LoadArtwork(image);
        var input=Field<BitmapSource>(tab,"_image");
        var width=Field<TextBox>(tab,"_width");
        Check(Field<Button>(tab,"_open").IsEnabled&&width.Text=="50","Independent patch tab cannot load local sample");
        width.Text="0";Check(!Field<Button>(tab,"_open").IsEnabled,"Invalid patch size accepted");width.Text="50";
        var source=TpuReliefArtwork.Prepare(input,50,5000);
        Check(source.WidthMm==50&&source.HeightMm==60,"Patch dimensions changed");
        Check(source.FieldColor==Color.FromRgb(15,48,70),"Patch field not detected");
        var settings=TpuReliefArtwork.Defaults(source);
        var raised=TpuReliefEngine.Render(source,settings,CancellationToken.None);
        byte At(BitmapSource map,int x,int y)
        {
            var data=new byte[1]; map.CopyPixels(new Int32Rect(x,y,1,1),data,1,0);return data[0];
        }
        Check(At(raised.White8,500,90)==51&&At(raised.Clear,500,90)==0,"Patch field isn't low and matte");
        Check(At(raised.White8,500,15)==255&&At(raised.Clear,500,15)==255,"Raised rim missing");
        Check(At(raised.White8,580,270)==255&&At(raised.Clear,580,270)==255,"Internal emblem missing");
        Check(At(raised.White8,0,0)==0&&At(raised.Clear,0,0)==0,"Ink outside patch");
        settings.AccentClear=false;
        var full=TpuReliefEngine.Render(source,settings,CancellationToken.None);
        Check(At(full.Clear,500,90)==255&&full.Height.SequenceEqual(raised.Height),"Varnish changed WHITE height");
        settings.RimMm=3;
        var wide=TpuReliefEngine.Render(source,settings,CancellationToken.None);
        Check(At(wide.White8,500,45)>At(raised.White8,500,45),"Wider patch rim had no effect");
    }
    private static void Artwork(string root)
    {
        int w=33,h=19;
        var raster=new byte[w*h*4];
        BitmapSource Image()=>BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,raster,w*4);
        Reject(()=>TpuReliefArtwork.Prepare(Image(),10,10),"Transparent input accepted");
        for(int p=0;p<w*h;p++)
        {
            int x=p%w;
            raster[p*4+3]=x==0?(byte)0:x==1?(byte)128:(byte)255;
            if(x>15)raster[p*4]=raster[p*4+1]=raster[p*4+2]=255;
        }
        Reject(()=>TpuReliefArtwork.Prepare(Image(),Double.NaN,10),"Invalid physical dimensions accepted");
        var source=TpuReliefArtwork.Prepare(Image(),3.3,3);
        Check(Math.Abs(source.HeightMm-1.9)<1e-8 && source.Width==w && !source.FullRectangle,"Incorrect artwork scale");
        var settings=TpuReliefArtwork.Defaults(source);
        settings.SmoothMm=0;settings.ArtworkMode=0;
        TpuReliefRender Render()=>TpuReliefEngine.Render(source,settings,CancellationToken.None);
        byte[] Bytes(BitmapSource bitmap)
        {
            byte[] data=new byte[w*h];bitmap.CopyPixels(data,w,0);return data;
        }
        var raised=Render();
        var mesh=TpuReliefMesh.Build(raised);
        Check(mesh.Top.Positions.First().Z<mesh.Top.Positions.Last().Z,"Artwork inverted in 3D");
        int row=9*w;
        byte[] white=Bytes(raised.White8),gloss=Bytes(raised.Clear);
        Check(white[row]==0&&gloss[row]==0&&gloss[row+1]==128,"Transparency lost or applied twice");
        Check(white[row+1]<white[row+2]&&white[row+2]<white[row+10]&&white[row+10]==255,"No convex edge in WHITE");
        settings.WhitePercent=60;
        var lower=Render();
        Check(Bytes(lower.White8)[row+10]==153&&Math.Abs(lower.Height[row+10]-.39)<.00001,"WHITE maximum only affects display");
        Check(Bytes(lower.Clear).SequenceEqual(gloss),"WHITE changed CLEAR");
        settings.ArtworkMode=1;
        byte[] light=Bytes(Render().White8);
        Check(light[row+6]==51&&light[row+20]==153,"Brightness or white floor wrong");
        settings.ArtworkMode=2;settings.ClearPercent=0;
        var dark=Render();
        Check(Bytes(dark.White8)[row+6]==153&&Bytes(dark.White8)[row+20]==51&&Bytes(dark.Clear).Max()==0,"Dark mode or clear limit ignored");
        settings.WhitePercent=0;
        Check(Bytes(Render().White8).Max()==0,"WHITE off leaves a forced base");
        string path=Path.Combine(root,"spot-proof.pdf");
        TpuReliefPdf.Save(raised,path);
        string pdf=System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path));
        Check(new[]{"/Separation /WHITE ","/Separation /CLEAR ","/op true","/OPM 1","/OCGs [5 0 R 6 0 R 7 0 R]","/Name (COLOR)","/Count 1","/SMask 9 0 R"}.All(pdf.Contains),"Missing PDF plates or overprint");
        Check(!pdf.Contains("/Multiply"),"Multiply corrupts the other plates");
        source.Registered=false;
        Reject(()=>TpuReliefPdf.Save(raised,path),"Misregistered plates written");
        source.Registered=true;
        var window=new TpuReliefWindow(source);
        try
        {
            Field<ComboBox>(window,"_texture").SelectedIndex=0;
            Field<DispatcherTimer>(window,"_timer").Stop();
            Wait(window.Rebuild());
            Check(Field<Button>(window,"_pdf").IsEnabled,"Local preview requires a paid job");
            Field<System.Collections.Generic.Dictionary<string,Slider>>(window,"_sliders")["WhitePercent"].Value=45;
            Check(!Field<Button>(window,"_pdf").IsEnabled,"Stale PDF can be exported");
            Field<DispatcherTimer>(window,"_timer").Stop();Wait(window.Rebuild());
            Check(Bytes(Field<TpuReliefRender>(window,"_ready").White8)[row+10]==115,"Window WHITE slider disconnected");
        }
        finally{window.Close();}
    }
    private static EmbroideryRequest Request()=>new EmbroideryRequest{OutputKind="uv-tpu",Description="Прямоугольный знак с отверстием",WidthMm=80,HeightMm=60};
    private static byte[] Bytes(BitmapSource image){int stride=(image.PixelWidth*image.Format.BitsPerPixel+7)/8;var data=new byte[stride*image.PixelHeight];image.CopyPixels(data,stride,0);return data;}
    private static void Sheet(string file,string failure=null)
    {
        int n=512;var visual=new DrawingVisual();using(var dc=visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(216,216,216)),null,new Rect(0,0,n,n));
            dc.DrawRectangle(Brushes.Red,null,new Rect(40,40,170,170));dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(216,216,216)),null,new Rect(80,90,40,45));
            dc.DrawRectangle(Brushes.Black,null,new Rect(256,0,256,256));
            if(failure!="empty")
            {
                int shift=failure=="shift"?80:0;Brush white=failure=="color"?Brushes.Green:failure=="background"?Brushes.White:new LinearGradientBrush(Colors.Gray,Colors.White,0);
                if(failure=="background")dc.DrawRectangle(Brushes.White,null,new Rect(256,0,256,256));
                dc.DrawRectangle(white,null,new Rect(296+shift,40,170,170));dc.DrawRectangle(Brushes.Black,null,new Rect(336+shift,90,40,45));
            }
            dc.DrawRectangle(Brushes.Black,null,new Rect(0,256,256,256));dc.DrawRectangle(Brushes.White,null,new Rect(150,296,30,35));
            dc.DrawRectangle(Brushes.Blue,null,new Rect(296,296,170,170));
        }
        var sheet=new RenderTargetBitmap(n,n,96,96,PixelFormats.Pbgra32);sheet.Render(visual);EmbroideryImages.Save(sheet,file);
    }
    private static void Ui(TpuReliefSource source,string root)
    {
        var window=new TpuReliefWindow(source);var content=(FrameworkElement)window.Content;
        using(var host=new HwndSource(new HwndSourceParameters("Offline TPU 3D checks"){Width=1100,Height=800,WindowStyle=0}))
        try
        {
            host.RootVisual=content;content.Measure(new Size(1100,800));content.Arrange(new Rect(0,0,1100,800));content.UpdateLayout();
            Wait(window.Rebuild());Field<DispatcherTimer>(window,"_timer").Stop();
            Check(Field<Button>(window,"_export").IsEnabled&&Field<TpuReliefRender>(window,"_ready")!=null,"TPU window cannot finish local rendering");
            Field<System.Collections.Generic.Dictionary<string,Slider>>(window,"_sliders")["HeightMm"].Value=.9;Field<DispatcherTimer>(window,"_timer").Stop();Wait(window.Rebuild());
            Check(Field<TpuReliefRender>(window,"_ready").Settings.HeightMm==.9,"Window height slider disconnected");
            string directory=Environment.GetEnvironmentVariable("VANYA_EMBROIDERY_RENDER");if(!String.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);content.UpdateLayout();var image=new RenderTargetBitmap(1100,800,96,96,PixelFormats.Pbgra32);var bg=new DrawingVisual();using(var dc=bg.RenderOpen())dc.DrawRectangle(Brushes.White,null,new Rect(0,0,1100,800));image.Render(bg);image.Render(content);EmbroideryImages.Save(image,Path.Combine(directory,"tpu-relief-window.png"));
            }
        }
        finally{host.RootVisual=null;window.Close();}
    }
    private static void Wait(Task task)
    {
        DateTime deadline=DateTime.UtcNow.AddSeconds(30);while(!task.IsCompleted&&DateTime.UtcNow<deadline){var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));Dispatcher.PushFrame(frame);Thread.Sleep(5);}Check(task.IsCompleted,"WPF TPU task timed out");task.GetAwaiter().GetResult();
    }
}
