using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using VanyaTools.Native;

internal static class PowerClipVectorChecks
{
    private static int checks;
    private static void Check(bool value,string label){if(!value)throw new Exception(label);checks++;}
    private static void Reject(Action work,string label){try{work();}catch(InvalidOperationException){checks++;return;}throw new Exception(label);}
    internal static void Run()
    {
        foreach(bool separate in new[]{false,true})foreach(bool nested in new[]{false,true})foreach(bool behind in new[]{false,true})
        {
            var scene=new VectorScene{SeparateResult=separate};var frame=scene.Frame();frame.Outline.BehindFill=behind;
            if(nested){var inner=scene.Frame();scene.Attach(inner,frame);scene.ZeroNestedInk=true;}
            var original=scene.ExistingShapes().ToDictionary(s=>s.StaticID,s=>s.Geometry.ToArray());
            Check(SubPrintPowerClipVector.IsEligible(frame),"Ordinary outlined curve branch rejected");
            Check(PrintPowerClipRender.Prepare(scene.Page,300)==0,"Eligible branch composited");
            Check(scene.RasterCalls==0&&scene.Created==(nested?2:1)&&scene.Converted==scene.Created,"Unexpected native/raster work");
            Check(scene.CreatedCurves.All(c=>c.PowerClip==null),"CreateCurve copied bitmap/content children");
            Check(scene.Rings.All(r=>r.LastBehind==r.Source.Outline.BehindFill),"BehindFill placement changed");
            Check(scene.Rings.All(r=>!r.OverprintFill&&!r.OverprintOutline),"Default shape overprint leaked into the perimeter");
            Check(scene.Deleted==(separate?scene.Created:0),"In-place conversion was deleted, or empty ordinary curve leaked");
            foreach(var pair in original){var shape=scene.ById(pair.Key);Check(shape!=null&&shape.Geometry.SequenceEqual(pair.Value),"Original owned artwork geometry changed");}
            Check(frame.Outline.Type==0&&frame.PowerClip.Shapes.Count==(nested?3:1),"Control or clip contents were replaced");
        }
        var grouped=new VectorScene();var groupedFrame=grouped.Frame();var group=grouped.Group(groupedFrame);
        Check(PrintPowerClipRender.Prepare(grouped.Page,150)==0,"Explicit grouped branch composited");
        Check(grouped.Rings.Single().ParentGroup==group&&groupedFrame.ParentGroup==group,"Explicit group membership lost");
        var neutral=new VectorScene();var neutralFrame=neutral.Frame();neutralFrame.Outline.Type=0;
        Check(PrintPowerClipRender.Prepare(neutral.Page,300)==0&&neutral.Created==0&&neutral.RasterCalls==0,"Neutral clip did native/raster work");
        Check(neutral.Page.RootReads==1,"Unoutlined clip traversed the page twice");
        var locks=new VectorScene();var lockOuter=locks.Frame();var lockInner=locks.Frame();locks.Attach(lockInner,lockOuter);locks.Group(lockOuter);
        var lockGeometry=locks.ExistingShapes().ToDictionary(s=>s.StaticID,s=>s.Geometry.ToArray());
        PrintPowerClipRender.LockContents(locks.Page);
        Check(lockOuter.PowerClip.ContentsLocked&&lockInner.PowerClip.ContentsLocked,"Owned nested contents were not locked");
        Check(locks.Created==0&&locks.Converted==0&&locks.RasterCalls==0,"Locking created native render objects");
        Check(lockGeometry.All(p=>locks.ById(p.Key).Geometry.SequenceEqual(p.Value)),"Locking moved geometry");
        foreach(string unsafeCase in new[]{"effect","transparency","spot","overprint","open","filled","type","nested-effect","nested-outline-spot","group-transparency","bitmap-blend"})
        {
            var scene=new VectorScene();var frame=scene.Frame();
            switch(unsafeCase)
            {
                case "effect":frame.Effects.Add(new VectorEffect());break;
                case "transparency":frame.Transparency.Type=1;break;
                case "spot":frame.Outline.Color.IsSpot=true;frame.Outline.Color.SpotColorName="PANTONE";break;
                case "overprint":frame.OverprintOutline=true;break;
                case "open":frame.Closed=false;break;
                case "filled":frame.Fill.Type=1;break;
                case "type":frame.Type=1;break;
                case "nested-effect":frame.PowerClip.Shapes[0].Effects.Add(new VectorEffect());break;
                case "nested-outline-spot":var inner=scene.Frame();inner.Outline.Color.IsSpot=true;inner.Outline.Color.SpotColorName="PANTONE";scene.Attach(inner,frame);break;
                case "group-transparency":var child=frame.PowerClip.Shapes[0];var local=scene.Group(child);scene.Attach(local,frame);local.Transparency.Type=1;break;
                case "bitmap-blend":frame.PowerClip.Shapes[0].Type=5;frame.PowerClip.Shapes[0].Bitmap=new VectorBitmap();frame.PowerClip.Shapes[0].Transparency.Type=1;break;
            }
            Check(!SubPrintPowerClipVector.IsEligible(frame),"Unsafe branch accepted: "+unsafeCase);
            int composites = unsafeCase=="spot" || unsafeCase=="overprint" || unsafeCase=="nested-outline-spot" ? 0 : 1;
            Check(PrintPowerClipRender.Prepare(scene.Page,300)==composites,"Wrong process/spot routing: "+unsafeCase);
            Check(scene.Created==0&&scene.Converted==0&&scene.RasterCalls==composites,"Nested fallback started native edits: "+unsafeCase);
        }
        var alpha=new VectorScene();alpha.Frame().PowerClip.Shapes[0].Type=5;
        Check(PrintPowerClipRender.Prepare(alpha.Page,300)==0&&alpha.RasterCalls==0,"Pixel alpha was confused with object transparency");
        var inks=new VectorScene();inks.Frame();var technical=inks.Frame();technical.PowerClip.Shapes[0].Fill.Type=1;
        technical.PowerClip.Shapes[0].Fill.UniformColor.IsSpot=true;technical.PowerClip.Shapes[0].Fill.UniformColor.SpotColorName="WHITE";
        Reject(()=>PrintPowerClipRender.Prepare(inks.Page,300),"Technical ink inside a native branch accepted");
        Check(inks.Created==0&&inks.RasterCalls==0,"Technical ink rejected after edits");
        foreach(string failure in new[]{"alias","clip-children","parents","geometry","null-ring","existing-ring","child-geometry","child-ids"})
        {
            var scene=new VectorScene{Failure=failure};var frame=scene.Frame();if(failure=="parents")scene.Group(frame);
            Reject(()=>PrintPowerClipRender.Prepare(scene.Page,300),"Invalid native result accepted: "+failure);
            Check(scene.RasterCalls==0,"Native failure silently fell back after mutation: "+failure);
            Check(scene.Deleted==0,"Native failure deleted an existing control: "+failure);
        }
        foreach(bool separate in new[]{false,true})foreach(bool nested in new[]{false,true})
        {
            var scene=new VectorScene{Failure="ring-bounds",SeparateResult=separate};var frame=scene.Frame();scene.MismatchFrame=frame;
            VectorShape inner=null;if(nested){inner=scene.Frame();scene.Attach(inner,frame);}
            var ids=scene.ExistingShapes().Select(s=>s.StaticID).OrderBy(id=>id).ToArray();
            Check(PrintPowerClipRender.Prepare(scene.Page,300)==1,"Verified bounds rollback did not composite its outer branch");
            Check(scene.RasterCalls==1&&scene.AtRasterIds.SequenceEqual(ids),"Fallback retained a generated ring or lost original artwork");
            Check(frame.Outline.Type==1&&(!nested||inner.Outline.Type==1),"Fallback failed to restore all nested outline styles");
            Check(frame.PowerClip.Shapes.Count==(nested?2:1),"Fallback changed original clip child IDs");
            Check(scene.Restored==(nested?2:1),"Nested style transaction was not fully rolled back");
        }
        var mixed=new VectorScene{Failure="ring-bounds"};var good=mixed.Frame();var bad=mixed.Frame();mixed.MismatchFrame=bad;
        Check(PrintPowerClipRender.Prepare(mixed.Page,300)==1,"One nonstandard edge rasterized more than its outer branch");
        var goodRing=mixed.Rings.Single(r=>r.Source==good);
        Check(mixed.ById(goodRing.StaticID)!=null&&good.Outline.Type==0&&bad.Outline.Type==1,"Rollback deleted a previously committed neighboring vector branch");
        Check(mixed.Created==2&&mixed.RasterCalls==1,"Mixed native/fallback routing did unexpected work");
        var sheet=new VectorScene();
        for(int i=0;i<24;i++)sheet.Frame();
        Check(PrintPowerClipRender.Prepare(sheet.Page,300)==0 && sheet.Created==24,"Multi-piece sheet was flattened");
        Check(sheet.Page.RootReads==2,"Re-enumerated the entire sheet for each outline");
        var clash=new VectorScene{Failure="previous-ring"};clash.Frame();clash.Frame();
        Reject(()=>PrintPowerClipRender.Prepare(clash.Page,300),"Reused a previously committed ring as a fresh outline");
        var crossing=new VectorScene();crossing.Frame();crossing.Frame().Effects.Add(new VectorEffect());crossing.Frame();
        Check(PrintPowerClipRender.Prepare(crossing.Page,300)==1 && crossing.Created==2 && crossing.Page.RootReads==3,
            "Raster replacement must invalidate the vector ID set for subsequent branches");
        var symmetric=new VectorScene{Failure="symmetric-shrink"};symmetric.Frame();
        Check(PrintPowerClipRender.Prepare(symmetric.Page,300)==0&&symmetric.RasterCalls==0,"Each edge within .012 mm was rejected by the summed .024 mm width change");
        var edge=new VectorScene{Failure="one-edge"};edge.Frame();
        Check(PrintPowerClipRender.Prepare(edge.Page,300)==1&&edge.RasterCalls==1,"One physical edge moving .021 mm bypassed the .02 mm guard");
        foreach(string failure in new[]{"rollback-style","rollback-delete","rollback-width"})
        {
            var scene=new VectorScene{Failure=failure};scene.MismatchFrame=scene.Frame();
            Reject(()=>PrintPowerClipRender.Prepare(scene.Page,300),"Incomplete rollback allowed publication: "+failure);
            Check(scene.RasterCalls==0,"Incomplete rollback entered legacy raster fallback: "+failure);
        }
        Console.WriteLine("PowerClip vector preparation checks passed: "+checks+". Structural doubles; no Corel or customer artwork.");
    }
}
public sealed class VectorEffect{public int Type=1;}
public sealed class VectorTransparency{public int Type;}
public sealed class VectorColor{public int Type=5;public bool IsSpot;public string SpotColorName;}
public sealed class VectorFill{public int Type;public VectorColor UniformColor=new VectorColor();public void ApplyNoFill(){Type=0;}}
public sealed class VectorCurve
{
    public VectorShape Owner;public bool Closed=>Owner.Closed;
    public VectorCurve GetCopy()=>new VectorCurve{Owner=Owner};
}
public sealed class VectorOutline
{
    public VectorShape Owner;public int Type,Justification=2;public double Width=3;public bool BehindFill;public VectorColor Color=new VectorColor();
    public VectorOutline GetCopy()=>new VectorOutline{Type=Type,Width=Width,Justification=Justification,BehindFill=BehindFill,Color=Color};
    public void CopyAssign(VectorOutline source)
    {
        bool restore=Owner!=null&&Owner.Source==null&&Owner.PowerClip!=null;
        if(restore&&Owner.Scene.Failure=="rollback-style")throw new InvalidOperationException("Injected native style restore failure");
        Type=source.Type;Width=source.Width;Justification=source.Justification;BehindFill=source.BehindFill;Color=source.Color;
        if(restore){Owner.Scene.Restored++;if(Owner.Scene.Failure=="rollback-width")Width+=1;}
    }
    public void SetNoOutline(){Type=0;}
    public VectorShape ConvertToObject()
    {
        var scene=Owner.Scene;scene.Converted++;
        if(scene.Failure=="null-ring")return null;
        if(scene.Failure=="existing-ring")return Owner.Source;
        // Native curve conversion uses un-clipped stroke geometry even when
        // GetBoundingBox(true) of a nested leaf reports an empty visible box.
        var ink=Owner.Geometry.ToArray();if(Type!=0&&Justification==2){ink[0]-=Width;ink[1]-=Width;ink[2]+=Width*2;ink[3]+=Width*2;}VectorShape ring=Owner;
        if(scene.SeparateResult){ring=scene.New(3);ring.Source=Owner.Source;Owner.Outline.Type=0;}
        ring.Geometry=ink;ring.Fill.Type=1;ring.Outline.Type=0;ring.IsRing=true;
        if((scene.Failure=="ring-bounds" || (scene.Failure??"").StartsWith("rollback-"))&&(scene.MismatchFrame==null||scene.MismatchFrame==ring.Source))ring.Geometry[2]+=1;
        if(scene.Failure=="symmetric-shrink"){ring.Geometry[0]+=.012;ring.Geometry[1]+=.012;ring.Geometry[2]-=.024;ring.Geometry[3]-=.024;}
        if(scene.Failure=="one-edge"){ring.Geometry[0]+=.021;ring.Geometry[2]-=.021;}
        if(scene.Failure=="child-geometry")ring.Source.PowerClip.Shapes[0].Geometry[0]+=1;
        if(scene.Failure=="child-ids")
        {
            var child=ring.Source.PowerClip.Shapes[0];var replacement=scene.New(child.Type);replacement.Geometry=child.Geometry.ToArray();scene.Remove(child);scene.Attach(replacement,ring.Source);
        }
        scene.Rings.Add(ring);return ring;
    }
}
public sealed class VectorClip
{
    public List<VectorShape> Shapes=new List<VectorShape>();public VectorShape Implicit;public bool ContentsLocked;
}
public sealed class VectorImage{public double Width,Height;}
public sealed class VectorBitmap{public VectorImage Image;public bool Transparent=true;public int Mode=4;}
public sealed class VectorLayer
{
    public VectorScene Scene;public bool Visible=true,Printable=true;
    public VectorShape CreateCurve(VectorCurve curve)
    {
        Scene.Created++;
        if(Scene.Failure=="previous-ring" && Scene.Rings.Count>0)return Scene.Rings[0];
        if(Scene.Failure=="alias")return curve.Owner;
        var shape=Scene.New(3);shape.Source=curve.Owner;shape.Geometry=curve.Owner.Geometry.ToArray();shape.OverprintFill=true;shape.OverprintOutline=true;Scene.CreatedCurves.Add(shape);
        if(Scene.Failure=="clip-children"){shape.PowerClip=new VectorClip();shape.PowerClip.Shapes.Add(curve.Owner.PowerClip.Shapes[0]);}
        if(Scene.Failure=="geometry")shape.Geometry[2]+=1;
        return shape;
    }
}
public sealed class VectorApp{public VectorRange CreateShapeRange()=>new VectorRange();}
public sealed class VectorPage
{
    public int RootReads;
    public VectorScene Scene;public VectorApp Application=new VectorApp();public IEnumerable<VectorShape> Shapes{get{RootReads++;return Scene.Roots.ToArray();}}
}
public sealed class VectorRange:IEnumerable
{
    public List<VectorShape> Shapes=new List<VectorShape>();public void Add(VectorShape shape){Shapes.Add(shape);}
    public IEnumerator GetEnumerator()=>Shapes.GetEnumerator();
    public void GetBoundingBox(out double x,out double y,out double w,out double h,bool outline)
    {
        var boxes=Shapes.Select(s=>s.Bounds(outline)).ToArray();x=boxes.Min(b=>b[0]);y=boxes.Min(b=>b[1]);w=boxes.Max(b=>b[0]+b[2])-x;h=boxes.Max(b=>b[1]+b[3])-y;
    }
}
public sealed class VectorShape
{
    private static int next;public int StaticID=++next,Type;public VectorScene Scene;public VectorShape Source,ExplicitGroup,PowerClipParent;
    public bool Visible=true,OverprintFill,OverprintOutline,Closed=true,IsRing,LastBehind;public string Name="";
    public double[] Geometry={10,20,80,50};public List<VectorShape> Shapes=new List<VectorShape>();public VectorClip PowerClip;
    public readonly List<VectorEffect> Effects=new List<VectorEffect>();public VectorTransparency Transparency=new VectorTransparency();
    public VectorOutline Outline;public VectorFill Fill=new VectorFill();public VectorBitmap Bitmap;
    public VectorShape ParentGroup=>PowerClipParent?.PowerClip.Implicit??ExplicitGroup;
    public VectorLayer Layer=>Scene.Layer;public VectorCurve Curve=>new VectorCurve{Owner=this};public VectorCurve DisplayCurve=>Curve;
    public VectorShape(){Outline=new VectorOutline{Owner=this};}
    public double[] Bounds(bool outline)
    {
        if(outline&&Scene.ZeroNestedInk&&PowerClipParent!=null)return new[]{0d,0d,0d,0d};
        var b=Geometry.ToArray();if(outline&&Outline.Type!=0&&Outline.Justification==2){b[0]-=Outline.Width;b[1]-=Outline.Width;b[2]+=Outline.Width*2;b[3]+=Outline.Width*2;}return b;
    }
    public void GetBoundingBox(out double x,out double y,out double w,out double h,bool outline){var b=Bounds(outline);x=b[0];y=b[1];w=b[2];h=b[3];}
    public void OrderFrontOf(VectorShape frame){Place(frame,false);}public void OrderBackOf(VectorShape frame){Place(frame,true);}
    private void Place(VectorShape frame,bool behind)
    {
        LastBehind=behind;if(Scene.Failure=="parents")return;
        Scene.Remove(this);ExplicitGroup=frame.ExplicitGroup;PowerClipParent=frame.PowerClipParent;
        if(PowerClipParent!=null){PowerClipParent.PowerClip.Implicit=Scene.Descriptor();PowerClipParent.PowerClip.Shapes.Add(this);}
        else if(ExplicitGroup!=null)ExplicitGroup.Shapes.Add(this);else Scene.Roots.Add(this);
    }
    public void Delete(){if(IsRing&&Scene.Failure=="rollback-delete")throw new InvalidOperationException("Injected native curve delete failure");Scene.Deleted++;Scene.Remove(this);}
    public VectorShape ConvertToBitmapEx(int mode,bool dithered,bool transparent,int dpi,int aa,bool profile,bool overprint,int limit)
    {
        Scene.AtRasterIds=Scene.ExistingShapes().Select(s=>s.StaticID).OrderBy(id=>id).ToArray();Scene.RasterCalls++;var b=Bounds(true);var raster=Scene.New(5);raster.Geometry=b;
        raster.Bitmap=new VectorBitmap{Image=new VectorImage{Width=Math.Ceiling(b[2]*dpi/25.4),Height=Math.Ceiling(b[3]*dpi/25.4)}};return raster;
    }
    public void SetSize(double width,double height){Geometry[2]=width;Geometry[3]=height;}
    public void SetPositionEx(int anchor,double x,double y){Geometry[0]=x;Geometry[1]=y;}
}
public sealed class VectorScene
{
    public List<VectorShape> Roots=new List<VectorShape>(),CreatedCurves=new List<VectorShape>(),Rings=new List<VectorShape>();
    public VectorPage Page;public VectorLayer Layer;public bool SeparateResult,ZeroNestedInk;public string Failure;public int Created,Converted,Deleted,RasterCalls,Restored;public VectorShape MismatchFrame;public int[] AtRasterIds;
    public VectorScene(){Page=new VectorPage{Scene=this};Layer=new VectorLayer{Scene=this};}
    public VectorShape New(int type){var shape=new VectorShape{Scene=this,Type=type};Roots.Add(shape);return shape;}
    public VectorShape Descriptor()=>new VectorShape{Scene=this,Type=7};
    public VectorShape Frame()
    {
        var frame=New(3);frame.Outline.Type=1;frame.PowerClip=new VectorClip{Implicit=Descriptor()};
        var child=New(3);child.Geometry=new[]{20d,30d,10d,10d};child.Fill.Type=1;Attach(child,frame);return frame;
    }
    public void Attach(VectorShape shape,VectorShape frame){Remove(shape);shape.PowerClipParent=frame;shape.ExplicitGroup=null;frame.PowerClip.Shapes.Add(shape);}
    public VectorShape Group(VectorShape member){var group=New(7);Remove(member);group.Shapes.Add(member);member.ExplicitGroup=group;member.PowerClipParent=null;return group;}
    public void Remove(VectorShape shape)
    {
        Roots.Remove(shape);if(shape.PowerClipParent!=null)shape.PowerClipParent.PowerClip.Shapes.Remove(shape);if(shape.ExplicitGroup!=null)shape.ExplicitGroup.Shapes.Remove(shape);
    }
    public IEnumerable<VectorShape> ExistingShapes(){foreach(var root in Roots.ToArray())foreach(var shape in Descendants(root))yield return shape;}
    private IEnumerable<VectorShape> Descendants(VectorShape root){yield return root;foreach(var child in root.Shapes)foreach(var shape in Descendants(child))yield return shape;if(root.PowerClip!=null)foreach(var child in root.PowerClip.Shapes)foreach(var shape in Descendants(child))yield return shape;}
    public VectorShape ById(int id)=>ExistingShapes().FirstOrDefault(s=>s.StaticID==id);
}
