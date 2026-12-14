using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using VanyaTools.Native;

internal static class SourceRasterCleanupChecks
{
    private static int checks;
    private static void Check(bool value,string label){if(!value)throw new Exception(label);checks++;}
    private static Exception Failure(Action action)
    {try{action();}catch(Exception error){checks++;return error;}throw new Exception("Expected source raster preparation failure");}
    internal static void Run()
    {
        foreach(string placement in new[]{"group","powerclip","nested-powerclip"})
        {
            LayerCreationFailure(placement,false);LayerCreationFailure(placement,true);OriginalReturned(placement);PartialDuplicate(placement);
        }
        OriginalHiddenInNewWrapper();SelectedOutsidePageEnumeration();
        Console.WriteLine("SUB source snapshot cleanup checks passed: "+checks+". Structural doubles; no Corel or customer files.");
    }
    private static void LayerCreationFailure(string placement,bool subtree)
    {
        var fixture=new CleanupScene(placement){DuplicateMode=subtree?"new-subtree":"copy"};
        int[] before=fixture.OriginalIds();
        Exception error=Failure(()=>SubPrintSourceSnapshot.Prepare(fixture,fixture.Document,fixture.Page,fixture.Selection,Options(),null));
        Check(error is InvalidOperationException,"Synthetic CreateLayer failure was swallowed or obscured");
        Check(fixture.Page.CreateCalls==1,"Fixture did not fail before the layer-created callback");
        Check(fixture.OriginalIds().SequenceEqual(before)&&fixture.AllOriginals().All(s=>!s.Deleted),"Cleanup removed or replaced original Focus/group/PowerClip descendants");
        Check(fixture.NewObjects.All(s=>s.Deleted),"Duplicate under an original parent survived failed layer creation");
        Check(fixture.ExplicitDeletes.Count==1&&!fixture.ExplicitDeletes[0].Original,"Cleanup must delete only the highest new subtree");
        if(subtree)Check(fixture.ExplicitDeletes[0].Type==7&&fixture.ExplicitDeletes[0].Children.Count==1,"Cleanup individually deleted children of the owned duplicate group");
        Check(!fixture.Document.Dirty,"Fully cleaned preparation failure dirtied the source");
        Check(fixture.Document.Groups==0&&fixture.Document.Begins==1&&fixture.Document.Ends==1,"Source undo command group leaked");
        Check(fixture.Document.ActiveLayer==fixture.OldLayer&&fixture.OldLayer.Activations==1,"Original active layer was not restored");
        Check(fixture.Page.Layers.Count==2,"Failed CreateLayer retained a service layer");
    }
    private static void OriginalReturned(string placement)
    {
        var fixture=new CleanupScene(placement){DuplicateMode="original"};int[] before=fixture.OriginalIds();
        Failure(()=>SubPrintSourceSnapshot.Prepare(fixture,fixture.Document,fixture.Page,fixture.Selection,Options(),null));
        Check(fixture.Page.CreateCalls==0,"Returned original descendant reached layer mutation/rasterization");
        Check(fixture.ExplicitDeletes.Count==0&&fixture.AllOriginals().All(s=>!s.Deleted),"Original returned by Duplicate was deleted");
        Check(fixture.OriginalIds().SequenceEqual(before),"Original tree changed after ownership rejection");
        Check(!fixture.Document.Dirty&&fixture.Document.Groups==0&&fixture.Document.Ends==1,"Ownership rejection did not restore dirty/undo state");
        Check(fixture.Document.ActiveLayer==fixture.OldLayer,"Ownership rejection did not restore active layer");
    }
    private static void PartialDuplicate(string placement)
    {
        var fixture=new CleanupScene(placement){DuplicateMode="partial"};int[] before=fixture.OriginalIds();
        Exception error=Failure(()=>SubPrintSourceSnapshot.Prepare(fixture,fixture.Document,fixture.Page,fixture.Selection,Options(),null));
        Check(error is PrintTextCleanupException,"Partial native duplicate failure lost the cleanup warning");
        Check(fixture.NewObjects.Count==1&&fixture.NewObjects.All(s=>s.Deleted),"Partially created nested duplicate was not cleaned");
        Check(fixture.AllOriginals().All(s=>!s.Deleted)&&fixture.OriginalIds().SequenceEqual(before),"Partial duplicate cleanup touched original descendants");
        Check(fixture.Document.Dirty,"Partial native duplicate failure hid uncertainty by clearing Dirty");
        Check(fixture.Page.CreateCalls==0&&fixture.Document.Groups==0&&fixture.Document.Ends==1,"Partial failure reached rendering or leaked command group");
        Check(fixture.Document.ActiveLayer==fixture.OldLayer,"Partial duplicate failure did not restore active layer");
    }
    private static void OriginalHiddenInNewWrapper()
    {
        var fixture=new CleanupScene("group"){DuplicateMode="contains-original"};
        Failure(()=>SubPrintSourceSnapshot.Prepare(fixture,fixture.Document,fixture.Page,fixture.Selection,Options(),null));
        Check(fixture.Page.CreateCalls==0,"New duplicate wrapper containing an original descendant reached layer edits");
        Check(fixture.ExplicitDeletes.Count==0&&fixture.AllOriginals().All(s=>!s.Deleted),"Unsafe new wrapper was deleted together with an original child");
        Check(fixture.Document.Dirty&&fixture.Document.Groups==0&&fixture.Document.Ends==1,"Retained unsafe wrapper was hidden from source dirty state");
    }
    private static void SelectedOutsidePageEnumeration()
    {
        // A focused/native selection can expose a subtree absent from a page
        // roots snapshot. Its identities still belong to the source document.
        var fixture=new CleanupScene("group"){DuplicateMode="original"};fixture.OldLayer.Shapes.Clear();
        Failure(()=>SubPrintSourceSnapshot.Prepare(fixture,fixture.Document,fixture.Page,fixture.Selection,Options(),null));
        Check(fixture.Page.CreateCalls==0,"Selected original absent from page roots escaped identity guard");
        Check(!fixture.Selected.Deleted&&fixture.ExplicitDeletes.Count==0,"Ownership guard deleted selected original outside page enumeration");
        Check(!fixture.Document.Dirty&&fixture.Document.Groups==0&&fixture.Document.ActiveLayer==fixture.OldLayer,"Selected-subtree ownership failure did not restore source state");
    }
    private static SubPrintRasterOptions Options()=>new SubPrintRasterOptions{Enabled=true,Dpi=300};
}

public sealed class CleanupScene
{
    public readonly CleanupDocument Document;public readonly CleanupPage Page;public readonly CleanupLayer OldLayer,OtherLayer;
    public readonly CleanupRange Selection;public CleanupShape Selected;
    public string DuplicateMode;
    public readonly List<CleanupShape> NewObjects=new List<CleanupShape>(),ExplicitDeletes=new List<CleanupShape>();
    public CleanupScene(string placement)
    {
        Document=new CleanupDocument(this);Page=new CleanupPage(this);Document.ActivePage=Page;
        OldLayer=new CleanupLayer(this);OtherLayer=new CleanupLayer(this);Page.Layers.Add(OldLayer);Page.Layers.Add(OtherLayer);Document.ActiveLayer=OldLayer;
        var root=Original(7,OldLayer.Shapes);Selected=Original(3,placement=="group"?root.Children:null);
        if(placement!="group")
        {
            CleanupShape frame;
            if(placement=="powerclip"){root.Type=3;frame=root;}
            else frame=Original(3,root.Children);
            frame.PowerClip=new CleanupClip();Attach(Selected,frame.PowerClip.Shapes);
        }
        Original(3,Selected.Parent);Selection=new CleanupRange(this,new[]{Selected});
    }
    private CleanupShape Original(int type,List<CleanupShape> parent)
    {var shape=new CleanupShape(this){Original=true,Type=type,Layer=OldLayer};if(parent!=null)Attach(shape,parent);return shape;}
    internal static void Attach(CleanupShape shape,List<CleanupShape> parent){parent.Add(shape);shape.Parent=parent;}
    public IEnumerable<CleanupShape> AllOriginals()=>Page.Shapes.SelectMany(s=>s.All()).Where(s=>s.Original).Distinct();
    public int[] OriginalIds()=>AllOriginals().Select(s=>s.StaticID).OrderBy(id=>id).ToArray();
    public CleanupRange CreateShapeRange()=>new CleanupRange(this);
    public CleanupRange Duplicate(IEnumerable<CleanupShape> input)
    {
        Document.Dirty=true;Document.ActiveLayer=OtherLayer;
        if(DuplicateMode=="original")return new CleanupRange(this,input);
        var copies=new List<CleanupShape>();
        foreach(var source in input)
        {
            var copy=new CleanupShape(this){Layer=source.Layer};NewObjects.Add(copy);
            if(DuplicateMode=="new-subtree")
            {copy.Type=7;var child=new CleanupShape(this){Layer=source.Layer};NewObjects.Add(child);Attach(child,copy.Children);}
            if(DuplicateMode=="contains-original")
            {copy.Type=7;copy.Children.Add(source);}
            Attach(copy,source.Parent);copies.Add(copy);
            if(DuplicateMode=="partial")throw new InvalidOperationException("Synthetic native duplicate failure after insertion");
        }
        return new CleanupRange(this,copies);
    }
}
public sealed class CleanupDocument
{
    public readonly CleanupScene Scene;public CleanupPage ActivePage;public CleanupLayer ActiveLayer;
    public bool Dirty;public int Groups,Begins,Ends,Activations;
    public CleanupDocument(CleanupScene scene){Scene=scene;}
    public void BeginCommandGroup(string text){Groups++;Begins++;}
    public void EndCommandGroup(){Groups--;Ends++;}
    public void Activate(){Activations++;}
}
public sealed class CleanupPage
{
    private readonly CleanupScene scene;public readonly List<CleanupLayer> Layers=new List<CleanupLayer>();public int CreateCalls;
    public CleanupPage(CleanupScene scene){this.scene=scene;}
    public IEnumerable<CleanupShape> Shapes=>Layers.SelectMany(l=>l.Shapes).ToArray();
    public CleanupLayer CreateLayer(string name){CreateCalls++;scene.Document.ActiveLayer=scene.OtherLayer;throw new InvalidOperationException("Synthetic layer creation failure before callback");}
}
public sealed class CleanupLayer
{
    private readonly CleanupScene scene;public bool Visible=true,Printable=true,Editable=true;public int Activations;
    public readonly List<CleanupShape> Shapes=new List<CleanupShape>();
    public CleanupLayer(CleanupScene scene){this.scene=scene;}
    public void Activate(){Activations++;scene.Document.ActiveLayer=this;}
}
public sealed class CleanupRange : IEnumerable
{
    private readonly CleanupScene scene;public readonly List<CleanupShape> Items;public int Count=>Items.Count;
    public CleanupRange(CleanupScene scene,IEnumerable<CleanupShape> items=null){this.scene=scene;Items=new List<CleanupShape>(items??Enumerable.Empty<CleanupShape>());}
    public void Add(CleanupShape value){Items.Add(value);}
    public CleanupRange Duplicate(double x,double y){if(x!=0||y!=0)throw new Exception("Source duplicate must have zero offset");return scene.Duplicate(Items);}
    public void Delete(){foreach(var s in Items)s.Delete();}
    public IEnumerator GetEnumerator()=>Items.GetEnumerator();
}
public sealed class CleanupFill{public int Type;}
public sealed class CleanupOutline{public int Type;}
public sealed class CleanupClip{public List<CleanupShape> Shapes=new List<CleanupShape>();}
public sealed class CleanupShape
{
    private static int next;private readonly CleanupScene scene;
    public int StaticID=++next,Type=3;public bool Visible=true,Original,Deleted;
    public CleanupLayer Layer;public List<CleanupShape> Parent;
    public readonly List<CleanupShape> Children=new List<CleanupShape>();public List<CleanupShape> Shapes=>Children;
    public CleanupClip PowerClip;public CleanupFill Fill=new CleanupFill();public CleanupOutline Outline=new CleanupOutline();
    public object[] Effects=new object[0];
    public CleanupShape(CleanupScene scene){this.scene=scene;}
    public IEnumerable<CleanupShape> All()=>new[]{this}.Concat(Children.SelectMany(s=>s.All())).Concat(PowerClip?.Shapes.SelectMany(s=>s.All())??Enumerable.Empty<CleanupShape>());
    public void GetBoundingBox(out double x,out double y,out double w,out double h,bool outline){x=10;y=20;w=30;h=40;}
    public void Delete()
    {
        scene.ExplicitDeletes.Add(this);
        if(All().Any(s=>s.Original))throw new InvalidOperationException("A deletion candidate contains original artwork");
        foreach(var s in All())s.Deleted=true;Parent?.Remove(this);
    }
}
