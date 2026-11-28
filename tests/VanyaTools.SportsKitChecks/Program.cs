using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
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
using VanyaTools.Updater;

internal static class Program
{
    private static int checks;
    private static readonly BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    private static string root,fixture;
    private static void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
    private static void Reject(Action action,string message){try{action();}catch(InvalidOperationException){checks++;return;}catch(InvalidDataException){checks++;return;}throw new Exception(message);}
    private static T Field<T>(object item,string name)=>(T)item.GetType().GetField(name,Private).GetValue(item);
    private static object Call(object item,string name,params object[] args)=>item.GetType().GetMethod(name,Private).Invoke(item,args);
    private static string PathFor(string name)=>Path.Combine(root,name);
    private static void Pump(Task task)
    {
        var until=DateTime.UtcNow.AddSeconds(15);
        while(!task.IsCompleted&&DateTime.UtcNow<until){var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));Dispatcher.PushFrame(frame);Thread.Sleep(1);}
        Check(task.IsCompleted,"UI task did not complete");task.GetAwaiter().GetResult();
    }
    [STAThread] private static int Main(string[] args)
    {
        root=Path.Combine(Path.GetTempPath(),"VanyaKit-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            var visual=new DrawingVisual();using(var dc=visual.RenderOpen()){dc.DrawRectangle(Brushes.Teal,null,new Rect(0,0,240,320));dc.DrawRectangle(Brushes.LimeGreen,null,new Rect(0,0,70,320));}
            var bmp=new RenderTargetBitmap(240,320,96,96,PixelFormats.Pbgra32);bmp.Render(visual);fixture=PathFor("reference.png");EmbroideryImages.Save(bmp,fixture);
            Models();ProjectsAndQueue();Receipts();Wire();CorelChecks();Ui(args.FirstOrDefault());
            Console.WriteLine("Sports kit checks passed: "+checks+". Local HTTP fixture only; no paid API or live Corel access.");return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
        finally{Directory.Delete(root,true);}
    }
    private static void Models()
    {
        for(int count=1;count<=4;count++){var options=new SportsKitOptions{Variants=count,ChangeColors=false};string prompt=options.DesignPrompt(1);Check(prompt.Contains("KEEP FIXED from the main reference: colour palette"),"Fixed palette lost");Check(prompt.Contains("MAY CHANGE: pattern motifs"),"Pattern flag ignored");Check(prompt.Contains("REMOVE ALL inherited text")&&!prompt.Contains(options.Surname),"Artwork must exclude personal text");}
        Reject(()=>new SportsKitOptions{Variants=5}.Validate(),"Too many variants accepted");Reject(()=>new SportsKitOptions{ChangeColors=false,ChangePattern=false}.DesignPrompt(1),"No variation accepted");
        foreach(int outfit in new[]{0,1,2})
        {
            var options=new SportsKitOptions{Outfit=outfit};var parts=SportsKitPart.Create(options);Check(parts.Count==new[]{8,6,14}[outfit],"Missing garment part");Check(parts.Select(p=>p.Id).Distinct().Count()==parts.Count,"Duplicate part");
            Check(parts.Count(p=>p.Id.Contains("short"))==(outfit==2?8:4),"Shorts need four separate panels");Check(!parts.Any(p=>p.Id.StartsWith("women")&&p.Id.Contains("sleeve")),"Sleeves on women's tank top");
            foreach(var part in parts){part.Validate();string prompt=part.Prompt(options);Check(prompt.Contains(part.Garment)&&prompt.Contains(part.Side)&&prompt.Contains("WEARER'S")&&prompt.Contains("NO TEXT, NUMBERS"),"Part direction or editable-overlay contract lost");}
        }
        foreach(int width in new[]{100,334,500,750,1000})foreach(int height in new[]{334,500,750,1000})
        {
            if(width/(double)height<1d/3||width/(double)height>3)continue;
            foreach(bool max in new[]{false,true})OpenAiImageWorker.Validate(new[]{fixture},SportsKitModels.Size(width,height,max),"high");checks++;
        }
        Reject(()=>OpenAiImageWorker.Validate(new[]{fixture},"4096x4096","high"),"Invalid OpenAI size accepted");Reject(()=>OpenAiImageWorker.Validate(new[]{fixture},"2048x1537","high"),"Invalid pixel multiple accepted");
        Check(SportsKitModels.All.Length==4&&SportsKitModels.OpenAi(SportsKitModels.Sunburst),"Provider choices missing");
    }
    private static void ProjectsAndQueue()
    {
        var store=new SportsKitStore(PathFor("projects"));var options=new SportsKitOptions{Variants=3,Team="Урал"};var project=store.Create(options,new[]{fixture});options.Team="Changed";Check(project.Options.Team=="Урал","Project must snapshot settings");
        int calls=0;bool fail=true;var references=new List<string[]>();
        SportsKitImageWorker worker=(run,refs,key,output,resume,progress,cancel)=>{calls++;references.Add(refs);Check(key=="openai-key","Wrong provider credential");if(run.Variant==1&&fail){Check(!resume,"First attempt considered continuation");fail=false;throw new IOException("offline fixture failure");}if(run.Variant==1)Check(resume,"Lost unfinished request marker");File.Copy(fixture,output);};
        try{SportsKitGeneration.Run(project,project.Batch(),"openai-key","replicate-key",null,CancellationToken.None,worker);}catch(IOException){}
        Check(calls==2&&File.Exists(project.Resolve(project.Variants[0].File))&&!File.Exists(project.Resolve(project.Variants[2].File)),"Queue must stop and retain earlier output");
        project=store.Last();SportsKitGeneration.Run(project,project.Batch(),"openai-key","replicate-key",null,CancellationToken.None,worker);Check(calls==4,"Continuation regenerated successful image");SportsKitGeneration.Run(project,project.Batch(),null,null,null,CancellationToken.None,worker);Check(calls==4,"Cached images need no key or API call");
        project.Approved=2;var rows=SportsKitPart.Create(project.Options);foreach(var row in rows)row.Selected=row.Id=="men-front"||row.Id=="men-short-front-left";
        var plans=project.PlanParts(rows,SportsKitModels.Sunburst,"high");Check(plans.Count==2,"Wrong selected-part count");Check(plans.All(r=>!r.Authorized),"Planning must not authorize payment");
        Reject(()=>SportsKitGeneration.Run(project,plans,"openai-key","",null,CancellationToken.None,worker),"Unconfirmed job ran");Check(project.Batch().All(r=>r.Part==null),"Declining part confirmation changed authorized queue");
        project.Authorize(plans);SportsKitGeneration.Run(project,project.Batch(),"openai-key","",null,CancellationToken.None,worker);Check(calls==6,"Batch must generate selected parts only");Check(references.Last().Length==1&&references.Last()[0]==project.Resolve(project.Variants[2].File),"Part used wrong approved proposal");
        var same=project.PlanParts(rows,SportsKitModels.Sunburst,"high");Check(same[0].File==plans[0].File,"Identical request not reused");SportsKitGeneration.Run(project,same,null,null,null,CancellationToken.None,worker);Check(calls==6,"Reused panels charged again");
        rows[0].Width+=10;var changed=project.PlanParts(rows,SportsKitModels.Sunburst,"high");Check(changed[0].File!=same[0].File&&changed[1].File==same[1].File,"Changing one panel should invalidate only that panel");
        project.Overlay.Surname="ИВАНОВ";project.Save();project=store.Last();Check(project.Options.Surname=="ФАМИЛИЯ"&&project.Overlay.Surname=="ИВАНОВ","Editable text overwrote generated design settings");Check(project.SelectedParts[0].Width==rows[0].Width,"Panel dimensions not persisted");Check(project.Batch().Count==2,"Authorized batch not restored");
        foreach(string bad in new[]{"../outside.png","..\\outside.png",@"C:\outside.png","."})Reject(()=>project.Resolve(bad),"Unsafe project path accepted");
        string valid=File.ReadAllText(project.Resolve("project.json"));var json=new JavaScriptSerializer();project.Overlay.TextColor="bad";project.Save();Reject(()=>store.Last(),"Invalid overlay settings loaded");File.WriteAllText(project.Resolve("project.json"),valid);
        var copied=PathFor("portable");Directory.CreateDirectory(copied);foreach(string file in Directory.GetFiles(project.DirectoryPath))File.Copy(file,Path.Combine(copied,Path.GetFileName(file)));var restored=store.Load(Path.Combine(copied,"project.json"));Check(restored.Batch().Count==2&&File.Exists(restored.Resolve(restored.Batch()[0].File)),"Portable project lost output or queue");Check(!valid.Contains("openai-key")&&!valid.Contains("replicate-key"),"Credentials leaked to project");
    }
    private static void Receipts()
    {
        string output=PathFor("paid.png"),hash=OpenAiImageReceipt.Hash("model","prompt","2048x1536","high",new[]{fixture});var receipt=OpenAiImageReceipt.Before(output,hash);Reject(()=>OpenAiImageReceipt.Before(output,hash),"Sending receipt allowed double billing");
        receipt.Status="unknown";receipt.Save(output);Reject(()=>OpenAiImageReceipt.Before(output,hash),"Unknown result allowed paid resubmission");receipt.Status="rejected";receipt.Save(output);receipt=OpenAiImageReceipt.Before(output,hash);Check(receipt.Status=="sending","Definite HTTP rejection cannot be retried");
        receipt.Status="complete";receipt.Save(output);Reject(()=>OpenAiImageReceipt.Before(output,hash),"Deleted completed result allowed silent re-billing");
        string replica=PathFor("replica.png");File.WriteAllText(replica+".started","started");Check(!SportsKitGeneration.ReplicateContinuation(replica),"Pre-network marker blocks an unsubmitted request");File.WriteAllText(replica+".submitted","sent");Check(SportsKitGeneration.ReplicateContinuation(replica),"Possibly billed submission not protected");File.Delete(replica+".submitted");File.WriteAllText(replica+".prediction.json","{}");Check(SportsKitGeneration.ReplicateContinuation(replica),"Saved prediction not resumed");
        Check(!OpenAiImageReceipt.Rejected(500)&&!OpenAiImageReceipt.Rejected(504)&&OpenAiImageReceipt.Rejected(429)&&OpenAiImageReceipt.Rejected(401),"Ambiguous provider errors considered safe retries");Check(hash!=OpenAiImageReceipt.Hash("model","other","2048x1536","high",new[]{fixture}),"Receipt ignored changed prompt");
    }
    private static void Wire()
    {
        using(var server=new OpenAiFixture())
        {
            var json=new JavaScriptSerializer();string second=PathFor("second.png");File.Copy(fixture,second);
            string output=PathFor("wire.png");var job=new Dictionary<string,object>{{"token","synthetic-test-key"},{"model","gpt-image-2.6-sunburst"},{"prompt","Форма Урал: только фон"},{"image_paths",new[]{fixture,second}},{"size","2048x1536"},{"quality","high"},{"output_path",output},{"cancel_path",output+".cancel"}};
            string lastReply=null;int Run()
            {
                var input=Console.In;var stdout=Console.Out;var stderr=Console.Error;var captured=new StringWriter();
                try{Console.SetOut(captured);Console.SetError(new StringWriter());int result=OpenAiImageWorker.Run(server.Request,new StringReader(Convert.ToBase64String(Encoding.UTF8.GetBytes(json.Serialize(job)))));lastReply=Encoding.UTF8.GetString(Convert.FromBase64String(captured.ToString().Trim()));return result;}
                finally{Console.SetIn(input);Console.SetOut(stdout);Console.SetError(stderr);}
            }
            server.Body=json.Serialize(new{data=new[]{new{b64_json=Convert.ToBase64String(File.ReadAllBytes(fixture))}}});Check(Run()==0&&server.Posts==1&&File.ReadAllBytes(output).SequenceEqual(File.ReadAllBytes(fixture)),"Image API reply not saved byte-for-byte: "+lastReply);
            Check(server.Multipart.Contains("name=\"image[]\"; filename=\"reference-1.png\"")&&server.Multipart.Contains("reference-2.png")&&server.Multipart.Contains("Форма Урал: только фон"),"Multi-reference UTF-8 multipart broken");Check(server.Multipart.Contains("name=\"size\"\r\n\r\n2048x1536")&&server.Multipart.Contains("name=\"output_format\"\r\n\r\npng"),"Image API size/PNG contract missing");Check(server.Auth=="Bearer synthetic-test-key","Missing bearer authorization");
            string receipt=File.ReadAllText(OpenAiImageReceipt.PathFor(output));Check(receipt.Contains("request-fixture")&&!receipt.Contains("synthetic-test-key"),"Receipt lost request ID or leaked key");Check(Run()==0&&server.Posts==1,"Cached Image API output sent new request");
            output=PathFor("wire-500.png");job["output_path"]=output;job["cancel_path"]=output+".cancel";server.Status=500;server.Body="{\"error\":{\"message\":\"fixture outage\"}}";Check(Run()==1&&server.Posts==2,"500 fixture did not fail");Check(Run()==1&&server.Posts==2,"Unknown 500 was resubmitted");
            output=PathFor("wire-401.png");job["output_path"]=output;job["cancel_path"]=output+".cancel";server.Status=401;Check(Run()==1&&server.Posts==3,"401 fixture did not fail");Check(Run()==1&&server.Posts==4,"Definite credential rejection could not retry");
            output=PathFor("wire-cancel.png");job["output_path"]=output;job["cancel_path"]=output+".cancel";File.WriteAllText(output+".cancel","stop");Check(Run()==1&&server.Posts==4&&!File.Exists(OpenAiImageReceipt.PathFor(output)),"Pre-send cancellation reached provider");
        }
    }
    private static void CorelChecks()
    {
        var project=new SportsKitProject{DirectoryPath=root,Options=new SportsKitOptions(),Overlay=new SportsKitOptions{Team="Урал",Surname="ИВАНОВ",Number="17"}};
        var front=new SportsKitRun{Part=SportsKitPart.Create(project.Options).First()};var items=SportsKitOverlays.Plan(project,front);Check(items.Any(i=>i.Text=="Урал")&&items.Any(i=>i.Text=="17"),"Front editable text missing");
        var back=new SportsKitRun{Part=SportsKitPart.Create(project.Options)[1]};Check(SportsKitOverlays.Plan(project,back).Any(i=>i.Text=="ИВАНОВ"),"Back surname missing");
        project.Options.MoveMarks=true;front.Variant=1;double moved=SportsKitOverlays.Plan(project,front).First(i=>i.Text=="Урал").X;front.Variant=0;Check(moved!=SportsKitOverlays.Plan(project,front).First(i=>i.Text=="Урал").X,"Allowed mark-placement variation ignored");project.Options.MoveMarks=false;
        var app=new FakeApp();var doc=new FakeDocument();var layer=(FakeLayer)SportsKitCorel.Apply(app,doc,project.Overlay,items,10,20,550,750);Check(doc.Unit==7&&doc.Begins==1&&doc.Ends==1,"Corel document state not restored");Check(layer.Shapes.Count==2&&layer.Shapes.Items.All(s=>s.LiveText),"Text rasterized or outlined");Check(layer.Shapes.Items.Any(s=>s.Value=="Урал"),"Cyrillic text not passed to Wide API");Check(layer.Shapes.Items.All(s=>s.Width<=550&&s.Height<=750),"Overlay exceeds garment bounds");
        Check(layer.Shapes.Items.All(s=>s.Text.Story.Bold&&s.Fill.Color!=null&&s.NoOutline),"Text style missing");Check(app.Refreshes==1&&layer.Printable,"Corel refresh or printable layer missing");
        string svg=PathFor("logo.svg");File.WriteAllText(svg,"<svg/>");var vector=new SportsKitOverlay{File=svg,Name="Original vector",X=.7,Y=.18,Height=.09,MaxWidth=.35};doc=new FakeDocument();layer=(FakeLayer)SportsKitCorel.Apply(app,doc,project.Overlay,new[]{vector},0,0,100,100);Check(layer.Shapes.Items.Single().Imported==svg&&!layer.Shapes.Items.Single().LiveText,"Original logo not imported intact");Check(doc.ActivePage.Layers.Last().Deleted,"Temporary import layer leaked");Check(layer.Shapes.Items.Single().Height<=9.001,"Logo physical size wrong");
        doc=new FakeDocument{FailText=true};Reject(()=>SportsKitCorel.Apply(app,doc,project.Overlay,items,0,0,100,100),"Failed overlay unexpectedly succeeded");Check(doc.ActivePage.Layers.Single().Deleted&&doc.Unit==7&&doc.Ends==1,"Failed insert must delete only owned layer and restore units");
        project.Marks.Add(new SportsKitMark{File="logo.svg",Name="Logo"});Check(SportsKitOverlays.Plan(project,front).Any(i=>i.File==svg)&&!SportsKitOverlays.Plan(project,front).Any(i=>i.Text=="Урал"),"Team text duplicated supplied vector");Check(SportsKitOverlays.Plan(project,new SportsKitRun{BakedMarks=true}).Count==0,"Imported mockup branding doubled");
        project.Options.Outfit=1;project.Overlay.SponsorLayout=3;project.Marks.Add(new SportsKitMark{File="logo.svg",Name="Sponsor",Sponsor=true});Check(SportsKitOverlays.Plan(project,new SportsKitRun()).Any(i=>i.Name=="Sponsor"),"Sleeveless sponsor omitted from proposal preview");
    }
    private static void Ui(string outputDirectory)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());int calls=0,inserts=0,confirms=0;bool accept=true;var store=new SportsKitStore(PathFor("ui"));
        SportsKitImageWorker worker=(run,refs,key,output,resume,progress,cancel)=>{Interlocked.Increment(ref calls);File.Copy(fixture,output);};
        var tab=new SportsKitTab(()=>throw new Exception("Live Corel forbidden"),()=>"replicate-key",()=>"openai-key",(message,error)=>{},store,worker,(p,r)=>inserts++,message=>{confirms++;return accept;});tab.GetType().GetField("_loaded",Private).SetValue(tab,true);Field<List<string>>(tab,"_references").Add(fixture);
        Check(Field<TabControl>(tab,"_steps").Items.Count==3,"Wizard steps missing");Check(Field<ComboBox>(tab,"_count").Items.Count==4,"Variant count control missing");
        using(var host=new HwndSource(new HwndSourceParameters("Offline sports kit UI"){Width=360,Height=1000,WindowStyle=unchecked((int)0x80000000)}))
        {
            DockerTheme.Apply(tab);host.RootVisual=tab;Render(tab,360,outputDirectory,"sports-kit-design.png");Pump((Task)Call(tab,"Generate"));Check(calls==2&&confirms==1,"One design batch requires one confirmation");
            var project=Field<SportsKitProject>(tab,"_project");Check(project.Variants.All(r=>File.Exists(project.Resolve(r.File))),"Generated variants not displayed");Check(Field<TabControl>(tab,"_steps").SelectedIndex==1,"Wizard did not advance to proposals");Render(tab,360,outputDirectory,"sports-kit-variants.png");
            Call(tab,"Approve",0);var rows=Field<List<SportsKitPart>>(tab,"_rows");foreach(var row in rows)row.Selected=row.Id=="men-front"||row.Id=="men-short-front-right";
            accept=false;Pump((Task)Call(tab,"Panels"));Check(calls==2,"Declined parts sent requests");Pump((Task)Call(tab,"Continue"));Check(calls==2,"Continue billed declined parts");
            accept=true;Pump((Task)Call(tab,"Panels"));Check(calls==4&&confirms==3,"Selected-part batch request count wrong");Call(tab,"InsertAll");Check(inserts==2&&calls==4,"Insert-all repeated generation or missed panels");
            Field<TextBox>(tab,"_surname").Text="ПЕТРОВ";Call(tab,"RefreshOverlays");Check(calls==4&&project.Overlay.Surname=="ПЕТРОВ","Editable overlay change invoked AI");Pump((Task)Call(tab,"Panels"));Check(calls==4&&confirms==3,"Cached panels required paid confirmation");Render(tab,360,outputDirectory,"sports-kit-parts.png");
            Call(tab,"Use",store.Last());Check(Field<List<SportsKitPart>>(tab,"_rows").Count(r=>r.Selected)==2,"Reopening project lost selected panels");Check(Field<TextBox>(tab,"_surname").Text=="ПЕТРОВ","Reopening lost editable text");Render(tab,450,outputDirectory,"sports-kit-parts-wide.png");host.RootVisual=null;
        }
    }
    private static void Render(FrameworkElement view,int width,string directory,string name)
    {
        view.Measure(new Size(width,1000));view.Arrange(new Rect(0,0,width,1000));view.UpdateLayout();Check(view.ActualWidth==width,"UI did not fit panel");
        if(directory==null)return;Directory.CreateDirectory(directory);var bitmap=new RenderTargetBitmap(width,1000,96,96,PixelFormats.Pbgra32);bitmap.Render(view);EmbroideryImages.Save(bitmap,Path.Combine(directory,name));
    }
}

internal sealed class OpenAiFixture:IDisposable
{
    private readonly TcpListener listener;private readonly Thread thread;private volatile bool stopped;internal int Posts,Status=200;internal string Body,Multipart,Auth;
    internal OpenAiFixture(){listener=new TcpListener(IPAddress.Loopback,0);listener.Start();thread=new Thread(Serve){IsBackground=true};thread.Start();}
    internal HttpWebRequest Request(){var request=(HttpWebRequest)WebRequest.Create("http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/v1/images/edits");request.Proxy=null;return request;}
    private void Serve()
    {
        while(!stopped)try
        {
            using(var client=listener.AcceptTcpClient())using(var stream=client.GetStream())
            {
                client.ReceiveTimeout=5000;var header=new List<byte>();while(true){int next=stream.ReadByte();if(next<0)throw new IOException("Missing fixture request");header.Add((byte)next);int n=header.Count;if(n>=4&&header[n-4]==13&&header[n-3]==10&&header[n-2]==13&&header[n-1]==10)break;if(n>65536)throw new IOException("Header too large");}
                var headers=Encoding.ASCII.GetString(header.ToArray()).Split(new[]{"\r\n"},StringSplitOptions.None);int length=Int32.Parse(headers.First(s=>s.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase)).Substring(15).Trim());
                if(headers.Any(s=>s.StartsWith("Expect:",StringComparison.OrdinalIgnoreCase))){var interim=Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");stream.Write(interim,0,interim.Length);}
                var content=new byte[length];int read=0;while(read<length){int n=stream.Read(content,read,length-read);if(n==0)throw new IOException("Short multipart");read+=n;}Multipart=Encoding.UTF8.GetString(content);Auth=headers.First(s=>s.StartsWith("Authorization:",StringComparison.OrdinalIgnoreCase)).Substring(14).Trim();Interlocked.Increment(ref Posts);
                var body=Encoding.UTF8.GetBytes(Body);var prefix=Encoding.ASCII.GetBytes("HTTP/1.1 "+Status+" "+(Status==200?"OK":"Error")+"\r\nContent-Type: application/json\r\nx-request-id: request-fixture\r\nContent-Length: "+body.Length+"\r\nConnection: close\r\n\r\n");stream.Write(prefix,0,prefix.Length);stream.Write(body,0,body.Length);
            }
        }
        catch(SocketException){if(stopped)return;}
        catch(Exception error){if(!stopped)Console.Error.WriteLine("HTTP fixture: "+error.Message);}
    }
    public void Dispose(){stopped=true;listener.Stop();thread.Join(2000);}
}

public sealed class FakeApp
{
    public int Refreshes;public object CreateRGBColor(int r,int g,int b)=>new[]{r,g,b};public object CreateStructImportOptions()=>new object();public void Refresh(){Refreshes++;}
}
public sealed class FakeDocument
{
    public int Unit{get;set;}=7;public int Begins,Ends;public bool FailText;public FakePage ActivePage{get;}
    public FakeDocument(){ActivePage=new FakePage(this);}public void BeginCommandGroup(string name){Begins++;}public void EndCommandGroup(){Ends++;}
}
public sealed class FakePage
{
    public readonly List<FakeLayer> Layers=new List<FakeLayer>();private readonly FakeDocument doc;public FakePage(FakeDocument d){doc=d;}public FakeLayer CreateLayer(string name){var layer=new FakeLayer(doc);Layers.Add(layer);return layer;}
}
public sealed class FakeLayer
{
    private readonly FakeDocument doc;public bool Visible{get;set;}public bool Editable{get;set;}public bool Printable{get;set;}public bool Deleted;public FakeShapes Shapes{get;}=new FakeShapes();
    public FakeLayer(FakeDocument d){doc=d;}
    public FakeShape CreateArtisticTextWide(double x,double y,string text,int language,int charset,string font,double size){if(doc.FailText)throw new InvalidOperationException("fixture insertion failure");var s=new FakeShape{Value=text,LiveText=true};Shapes.Items.Add(s);return s;}
    public object ImportEx(object file,int filter,object options){string path=file is System.Runtime.InteropServices.BStrWrapper wrapper?(string)wrapper.WrappedObject:(string)file;var shape=new FakeShape{Imported=path};Shapes.Items.Add(shape);return new FakeFilter();}
    public void Delete(){Deleted=true;}
}
public sealed class FakeFilter{public void Finish(){}}
public sealed class FakeShapes
{
    public readonly List<FakeShape> Items=new List<FakeShape>();public int Count=>Items.Count;public FakeShape this[int index]=>Items[index-1];public FakeShapes All()=>this;public FakeShape Group(){throw new Exception("Single vector must not be grouped");}
}
public sealed class FakeShape
{
    public bool LiveText,NoOutline;public string Value,Imported;public double X,Y,Width=20,Height=10;public string Name{get;set;}public FakeText Text{get;}=new FakeText();public FakeFill Fill{get;}=new FakeFill();public FakeOutline Outline{get;}
    public FakeShape(){Outline=new FakeOutline(this);}public void GetBoundingBox(out double x,out double y,out double w,out double h,bool outline){x=X;y=Y;w=Width;h=Height;}public void SetSize(double w,double h){Width=w;Height=h;}public void Move(double x,double y){X+=x;Y+=y;}public void MoveToLayer(FakeLayer layer){layer.Shapes.Items.Add(this);}
}
public sealed class FakeText{public FakeStory Story{get;}=new FakeStory();}
public sealed class FakeStory{public bool Bold{get;set;}}
public sealed class FakeFill{public object Color;public void ApplyUniformFill(object color){Color=color;}}
public sealed class FakeOutline{private readonly FakeShape shape;public FakeOutline(FakeShape s){shape=s;}public void SetNoOutline(){shape.NoOutline=true;}}
