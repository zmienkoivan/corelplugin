using System;
using System.Collections.Generic;
using System.Linq;
using VanyaTools.Native;

internal static class SubRasterChecks
{
    private static int checks;
    private static void Check(bool value,string label){if(!value)throw new Exception(label);checks++;}
    private static void Near(double value,double expected,string label)=>Check(Math.Abs(value-expected)<.000001,label);
    private static void Reject(Action action,string label)
    {
        try{action();}catch(InvalidOperationException){checks++;return;}
        throw new Exception(label);
    }
    internal static void Run()
    {
        OptionChecks(); ModesAndShadow(); Filtering(); ShadowCompanions(); ClippedArtwork(); Crop(); Preflight(); NativeFailures(); TechnicalArtwork();
        Console.WriteLine("SUB full raster checks passed: "+checks+". Native adapter doubles; no Corel, AppData or customer files.");
    }
    private static SubPrintRasterOptions Options(int dpi=300,bool cmyk=false)=>new SubPrintRasterOptions{Enabled=true,Cmyk=cmyk,Dpi=dpi};
    private static void TechnicalArtwork()
    {
        foreach(bool cmyk in new[]{false,true})foreach(bool crop in new[]{false,true})
        {
            var scene=new SubRasterScene();
            var shapes=scene.CreateShapeRange();
            var art=scene.Add(0,0,20,10);shapes.Add(art);
            foreach(string ink in new[]{"WHITE","CLEAR"})
            {
                var plane=scene.Add(0,0,20,10);plane.Outline.SetNoOutline();
                plane.Fill.ApplyUniformFill(new SubRasterColor{IsSpot=true,SpotColorName=ink});shapes.Add(plane);
            }
            var plates=new List<object>();
            var cut=scene.Add(0,0,20,10);cut.Fill.ApplyNoFill();
            cut.Outline.Color=new SubRasterColor{IsSpot=true,SpotColorName=crop?"CutContour":"CUT"};shapes.Add(cut);
            var cuts=new List<object>();
            var inks=new HashSet<string>();
            var color=(SubRasterRange)SubPrintRaster.SeparatePlates(scene,shapes,plates,cuts,inks);
            Check(inks.SetEquals(new[]{"WHITE","CLEAR",crop?"CutContour":"CUT"}),"Wrong channels passed for PDF validation");
            Check(color.Items.SequenceEqual(new[]{art}) && plates.SequenceEqual(shapes.Items.Skip(1).Take(2)) && cuts.Single()==cut,"Spot and color planes were mixed");
            var print=Options(300,cmyk);
            var frame=crop?new PrintExportBounds{Width=30,Height=20}:null;
            SubPrintRaster.Preflight(color,print,frame);
            SubPrintRaster.Prepare(scene,scene.Page,print,frame,color,separatePlates:true);
            Check(scene.RenderCalls==1 && scene.Transparent && scene.Mode==(cmyk?5:4),"Missing alpha for the RIP clip");
            Check(scene.Moved.SequenceEqual(new[]{art}) && plates.Cast<SubRasterShape>().All(p=>p.Layer==scene.Initial),"Source plate moved or rasterized");
            Check(crop?scene.Paper.Fill.Type==0:scene.Paper==null,"Paper behind technical artwork");
        }
    }
    private static void OptionChecks()
    {
        var defaults=new SubPrintRasterOptions();
        Check(!defaults.Enabled&&!defaults.UvEnabled&&!defaults.Cmyk&&defaults.Dpi==300,"Unexpected new-install raster defaults");
        foreach(bool sub in new[]{true,false})foreach(bool uv in new[]{true,false})
        {
            var config=new SubPrintRasterOptions{Enabled=sub,UvEnabled=uv};
            Check(config.ForProcess("SUB").Enabled==sub && !config.ForProcess("SUB").UvEnabled &&
                config.ForProcess("UV").Enabled==uv && !config.ForProcess("DTF").Enabled, "Raster options leaked into another queue");
        }
        var saved=Options(600,true);var copy=saved.Copy();copy.Enabled=false;copy.Dpi=150;copy.Cmyk=false;
        Check(saved.Enabled&&saved.Cmyk&&saved.Dpi==600,"Raster option copy aliases the saved settings");
        foreach(int dpi in new[]{150,300,600}){Options(dpi).Validate();checks++;}
        foreach(int dpi in new[]{0,72,151,1200})Reject(()=>Options(dpi).Validate(),"Unsupported raster DPI accepted");
    }
    private static void ModesAndShadow()
    {
        foreach(bool cmyk in new[]{false,true})foreach(int dpi in new[]{150,300,600})
        {
            var scene=new SubRasterScene();var body=scene.Add(10,20,20,12);
            var shadow=new SubRasterShape(scene,-21,-17,80,74);
            body.Effects.Add(new SubRasterEffect{Type=5,DropShadow=new SubRasterDropShadow{ShadowGroup=shadow}});
            // An unrelated effect does not promise a DropShadow member.
            body.Effects.Add(new SubRasterEffect{Type=4});
            var result=(SubRasterShape)SubPrintRaster.Prepare(scene,scene.Page,Options(dpi,cmyk));
            Check(scene.RenderCalls==1,"Artwork/shadow must be composited into one bitmap");
            Check(scene.Mode==(cmyk?5:4)&&scene.Dpi==dpi,"RGB/CMYK or DPI not passed to Corel");
            Check(!scene.Transparent&&!scene.Dithered&&scene.AntiAliasing==1&&scene.Profile&&!scene.OverprintBlack,"Wrong opaque render parameters");
            Near(result.Left,-21,"Shadow left edge cropped");Near(result.Bottom,-17,"Shadow bottom edge cropped");
            Near(result.Width,80,"Shadow extent width lost");Near(result.Height,74,"Shadow extent height lost");
            Check(result.Anchor==5&&result.ResizeCalls==1,"Pixel-rounded bitmap was not restored to exact physical bounds");
            Check(!result.Bitmap.Transparent,"Alpha survived opaque raster preparation");
            Check(scene.Paper.Fill.Type==1&&scene.Paper.Fill.UniformColor.R==255&&scene.Paper.Fill.UniformColor.G==255&&scene.Paper.Fill.UniformColor.B==255,"Paper is not explicitly white");
            Check(scene.Paper.Outline.Type==0&&scene.Paper.BackCalls==1,"Paper has a printing outline or sits over the artwork");
            Check(scene.Composite.Type==7&&scene.Composite.Shapes[0]==scene.Paper,"Full composite did not retain white paper behind the design");
            Check(RasterCaptureMemory.LastPixels==(long)Math.Ceiling(80*dpi/25.4)*(long)Math.Ceiling(74*dpi/25.4),"Shadow allocation preflight used artwork-only bounds");
        }
    }
    private static void Filtering()
    {
        var scene=new SubRasterScene();var main=scene.Add(3,4,10,20);
        var hidden=scene.Add(-1000,-1000,2000,2000);hidden.Visible=false;
        var noPrint=scene.Add(-1000,-1000,2000,2000,new SubRasterLayer(scene){Printable=false});
        var noLayer=scene.Add(-1000,-1000,2000,2000,new SubRasterLayer(scene){Visible=false});
        var image=(SubRasterShape)SubPrintRaster.Prepare(scene,scene.Page,Options());
        Check(scene.Moved.SequenceEqual(new[]{main}),"Hidden or nonprinting artwork was moved into the raster layer");
        Check(scene.Composite.Shapes.Contains(main)&&!scene.Composite.Shapes.Contains(hidden)&&!scene.Composite.Shapes.Contains(noPrint)&&!scene.Composite.Shapes.Contains(noLayer),"Unprintable roots entered the composite");
        Near(image.Left,3,"Hidden root changed left extent");Near(image.Bottom,4,"Hidden root changed bottom extent");
        Near(image.Width,10,"Hidden root changed width");Near(image.Height,20,"Hidden root changed height");
        var empty=new SubRasterScene();empty.Add(0,0,10,10).Visible=false;
        Reject(()=>SubPrintRaster.Prepare(empty,empty.Page,Options()),"Empty visible set accepted");
        Check(empty.LayerCreates==0&&empty.RenderCalls==0,"Empty set mutated the export copy");
    }
    private static void ClippedArtwork()
    {
        var scene=new SubRasterScene();var frame=scene.Add(2,3,10,12);
        frame.PowerClip=new SubRasterClip();frame.PowerClip.Shapes.Add(new SubRasterShape(scene,-5000,-5000,10000,10000));
        var clippedProxy=new SubRasterShape(scene,-800,-900,3000,4000){Type=16};
        frame.PowerClip.Shapes.Add(clippedProxy);
        var image=(SubRasterShape)SubPrintRaster.Prepare(scene,scene.Page,Options());
        Near(image.Width,10,"Off-frame PowerClip contents expanded the raster");Near(image.Height,12,"Off-frame PowerClip contents expanded height");
        Check(clippedProxy.ForbiddenReads==0,"Clipped shadow companion queried unsupported style/children");
    }
    private static void ShadowCompanions()
    {
        var scene=new SubRasterScene();var control=scene.Add(10,20,5,5);var proxy=scene.Add(-4,-7,34,47);proxy.Type=16;
        proxy.Effect=new SubRasterEffect{Type=5,DropShadow=new SubRasterDropShadow{ShadowGroup=proxy}};
        control.Effects.Add(proxy.Effect);
        var hidden=scene.Add(-500,-600,3000,4000);hidden.Visible=false;
        var nonprinting=scene.Add(-800,-900,4000,4000,new SubRasterLayer(scene){Printable=false});
        var selected=new SubRasterRange(scene);selected.Add(control);selected.Add(proxy);selected.Add(hidden);selected.Add(nonprinting);
        var copyable=(SubRasterRange)SubPrintRaster.PrintableRange(scene,selected);
        Check(copyable.Items.SequenceEqual(new[]{control,proxy}),"Same-document snapshot lost the shadow companion or included unprintable roots");
        Check(selected.Items.Count==4&&selected.Items.Contains(proxy),"Copy preparation changed the source selection");
        var ink=SubPrintRaster.Measure(copyable);
        Near(ink.Left,-4,"Copyable control lost shadow left extent");Near(ink.Bottom,-7,"Copyable control lost shadow bottom extent");
        Near(ink.Width,34,"Copyable control lost shadow width");Near(ink.Height,47,"Copyable control lost shadow height");
        var explicitProxy=new SubRasterRange(scene);explicitProxy.Add(control);explicitProxy.Add(proxy);
        var withProxy=SubPrintRaster.Measure(explicitProxy);
        Near(withProxy.Left,-4,"Measuring a real SDK selection lost companion bounds");Near(withProxy.Width,34,"Companion was counted as independent artwork");
        Check(proxy.ForbiddenReads==0,"Shadow companion fill, outline or Shapes getter accessed during measure");
        var image=(SubRasterShape)SubPrintRaster.Prepare(scene,scene.Page,Options());
        Check(scene.Moved.SequenceEqual(new[]{control}),"Generated shadow companion was explicitly moved/grouped");
        Check(!scene.Composite.Shapes.Contains(proxy)&&scene.Composite.Shapes.Contains(control),"Raster composite contains the uncopiable shadow proxy");
        Near(image.Left,-4,"Rendered control cropped shadow left edge");Near(image.Bottom,-7,"Rendered control cropped shadow bottom edge");
        Near(image.Width,34,"Rendered control cropped shadow width");Near(image.Height,47,"Rendered control cropped shadow height");
        Check(proxy.ForbiddenReads==0,"Raster preparation queried companion style/children");
        var orphan=new SubRasterScene();var lone=orphan.Add(0,0,20,30);lone.Type=16;
        Reject(()=>SubPrintRaster.Prepare(orphan,orphan.Page,Options()),"Standalone generated shadow rendered without a control object");
        Check(orphan.LayerCreates==0&&lone.ForbiddenReads==0,"Standalone companion was read/mutated before rejection");
    }
    private static void Crop()
    {
        var scene=new SubRasterScene();scene.Add(-3000,-3000,5000,5000);
        var crop=new PrintExportBounds{Left=12,Bottom=23,Width=80,Height=60};
        var image=(SubRasterShape)SubPrintRaster.Prepare(scene,scene.Page,Options(600),crop);
        Near(image.Left,12,"Crop origin changed");Near(image.Bottom,23,"Crop origin bottom changed");
        Near(image.Width,80,"Page export was sized from desktop artwork");Near(image.Height,60,"Page crop height changed");
        Check(scene.Composite==scene.Paper&&scene.Paper.PowerClip!=null&&scene.Paper.PowerClip.Shapes.Count==1,"Page artwork was not clipped before bitmap allocation");
        Check(scene.ClipAdds==1&&scene.RenderCalls==1,"Page crop rendered an unclipped intermediate bitmap");
        Check(RasterCaptureMemory.LastPixels==(long)Math.Ceiling(80*600/25.4)*(long)Math.Ceiling(60*600/25.4),"Page crop budget used off-page artwork bounds");
    }
    private static void Preflight()
    {
        foreach(string ink in new[]{"WHITE"," clear ","CuT","CutContour"})foreach(string placement in new[]{"fill","outline","group","clip","nested-clip"})
        {
            var scene=new SubRasterScene();var root=scene.Add(0,0,20,20);var technical=root;
            if(placement=="group"){root.Type=7;technical=new SubRasterShape(scene,0,0,10,10);root.Shapes.Add(technical);}
            if(placement=="clip"||placement=="nested-clip")
            {
                root.PowerClip=new SubRasterClip();technical=new SubRasterShape(scene,0,0,10,10);root.PowerClip.Shapes.Add(technical);
                if(placement=="nested-clip"){technical.PowerClip=new SubRasterClip();var inner=new SubRasterShape(scene,0,0,10,10);technical.PowerClip.Shapes.Add(inner);technical=inner;}
            }
            var color=new SubRasterColor{IsSpot=true,SpotColorName=ink};
            if(placement=="outline"){technical.Outline.Type=1;technical.Outline.Color=color;}
            else{technical.Fill.Type=1;technical.Fill.UniformColor=color;}
            RasterCaptureMemory.LastPixels=-1;
            Reject(()=>SubPrintRaster.Prepare(scene,scene.Page,Options()),"Technical ink flattened: "+ink+" "+placement);
            Check(scene.LayerCreates==0&&scene.RangeCreates==0&&scene.RenderCalls==0&&RasterCaptureMemory.LastPixels==-1,"Technical ink rejected after mutation/allocation");
        }
        var huge=new SubRasterScene();huge.Add(0,0,5000,5000);RasterCaptureMemory.LastPixels=-1;
        Reject(()=>SubPrintRaster.Prepare(huge,huge.Page,Options(600)),"More than 100 MP allocated");
        Check(huge.LayerCreates==0&&huge.RenderCalls==0&&RasterCaptureMemory.LastPixels==-1,"Pixel limit checked after mutation/allocation");
        var invalid=new SubRasterScene();invalid.Add(0,0,10,10);
        Reject(()=>SubPrintRaster.Prepare(invalid,invalid.Page,Options(72)),"Invalid DPI reached native conversion");
        Check(invalid.LayerCreates==0&&invalid.RangeCreates==0,"Invalid DPI changed the export copy");
    }
    private static void NativeFailures()
    {
        foreach(string failure in new[]{"null","type","image","pixels","transparent","geometry","position"})
        {
            var scene=new SubRasterScene{Failure=failure};scene.Add(0,0,30,40);
            Reject(()=>SubPrintRaster.Prepare(scene,scene.Page,Options()),"Invalid native output accepted: "+failure);
            Check(scene.RenderCalls==1,"Native failure fixture never reached raster conversion: "+failure);
        }
    }
}

public sealed class SubRasterScene
{
    public readonly SubRasterPage Page;
    public readonly SubRasterLayer Initial;
    public string Failure;
    public int LayerCreates,RangeCreates,RenderCalls,ClipAdds,Mode,Dpi,AntiAliasing;
    public bool Transparent,Dithered,Profile,OverprintBlack;
    public SubRasterShape Paper,Composite;
    public readonly List<SubRasterShape> Moved=new List<SubRasterShape>();
    public SubRasterScene(){Page=new SubRasterPage(this);Initial=new SubRasterLayer(this);Page.Layers.Add(Initial);}
    public SubRasterShape Add(double x,double y,double w,double h,SubRasterLayer layer=null)
    {layer=layer??Initial;if(!Page.Layers.Contains(layer))Page.Layers.Add(layer);var shape=new SubRasterShape(this,x,y,w,h){Layer=layer};layer.Shapes.Add(shape);return shape;}
    public SubRasterRange CreateShapeRange(){RangeCreates++;return new SubRasterRange(this);}
    public SubRasterColor CreateRGBColor(int r,int g,int b)=>new SubRasterColor{R=r,G=g,B=b};
}
public sealed class SubRasterPage
{
    private readonly SubRasterScene scene;public readonly List<SubRasterLayer> Layers=new List<SubRasterLayer>();
    public SubRasterPage(SubRasterScene scene){this.scene=scene;}
    public IEnumerable<SubRasterShape> Shapes=>Layers.SelectMany(l=>l.Shapes).ToArray();
    public SubRasterLayer CreateLayer(string name){scene.LayerCreates++;var layer=new SubRasterLayer(scene);Layers.Add(layer);return layer;}
}
public sealed class SubRasterLayer
{
    private readonly SubRasterScene scene;public bool Visible=true,Printable=true,Editable;
    public readonly List<SubRasterShape> Shapes=new List<SubRasterShape>();
    public SubRasterLayer(SubRasterScene scene){this.scene=scene;}
    public SubRasterShape CreateRectangle2(double x,double y,double w,double h)
    {var paper=new SubRasterShape(scene,x,y,w,h){Layer=this};Shapes.Add(paper);scene.Paper=paper;return paper;}
}
public sealed class SubRasterRange : IEnumerable<SubRasterShape>
{
    private readonly SubRasterScene scene;public readonly List<SubRasterShape> Items=new List<SubRasterShape>();
    public SubRasterRange(SubRasterScene scene){this.scene=scene;}
    public IEnumerator<SubRasterShape> GetEnumerator()=>Items.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
    public void Add(SubRasterShape shape){Items.Add(shape);}
    public void MoveToLayer(SubRasterLayer layer)
    {foreach(var s in Items){if(s.Type==16)throw new InvalidOperationException("Corel cannot move a generated shadow proxy independently");scene.Moved.Add(s);s.Layer?.Shapes.Remove(s);s.Layer=layer;layer.Shapes.Add(s);}}
    public SubRasterShape Group()
    {
        var layer=Items[0].Layer;var ordered=Items.OrderBy(s=>layer.Shapes.IndexOf(s)).ToList();
        double x=Items.Min(s=>s.Left),y=Items.Min(s=>s.Bottom),right=Items.Max(s=>s.Left+s.Width),top=Items.Max(s=>s.Bottom+s.Height);
        var group=new SubRasterShape(scene,x,y,right-x,top-y){Type=7,Layer=layer,Shapes=ordered};
        foreach(var s in Items)layer.Shapes.Remove(s);layer.Shapes.Add(group);return group;
    }
}
public sealed class SubRasterColor{public int R,G,B;public bool IsSpot;public string SpotColorName;}
public sealed class SubRasterFill
{
    public int Type;public SubRasterColor UniformColor=new SubRasterColor();
    public void ApplyUniformFill(SubRasterColor color){Type=1;UniformColor=color;}
    public void ApplyNoFill(){Type=0;}
}
public sealed class SubRasterOutline
{
    public int Type=1;public SubRasterColor Color=new SubRasterColor();
    public void SetNoOutline(){Type=0;}
}
public sealed class SubRasterClip{public List<SubRasterShape> Shapes=new List<SubRasterShape>();}
public sealed class SubRasterEffect{public int Type;public SubRasterDropShadow DropShadow;}
public sealed class SubRasterDropShadow{public SubRasterShape ShadowGroup;}
public sealed class SubRasterBitmap{public bool Transparent;public SubRasterImage Image;}
public sealed class SubRasterImage{public double Width,Height;}
public sealed class SubRasterShape
{
    private static int next;private readonly SubRasterScene scene;
    public int StaticID=++next,Type=3,BackCalls,ResizeCalls,Anchor,ForbiddenReads;
    public bool Visible=true;public double Left,Bottom,Width,Height;
    private SubRasterFill fill=new SubRasterFill();private SubRasterOutline outline=new SubRasterOutline();
    private List<SubRasterShape> shapes=new List<SubRasterShape>();
    public SubRasterLayer Layer;
    public SubRasterFill Fill{get{CheckProxyProperty();return fill;}set{fill=value;}}
    public SubRasterOutline Outline{get{CheckProxyProperty();return outline;}set{outline=value;}}
    public List<SubRasterShape> Shapes{get{CheckProxyProperty();return shapes;}set{shapes=value;}}
    public List<SubRasterEffect> Effects=new List<SubRasterEffect>();public SubRasterEffect Effect;
    public SubRasterClip PowerClip;public SubRasterBitmap Bitmap;
    public SubRasterShape(SubRasterScene scene,double x,double y,double w,double h){this.scene=scene;Left=x;Bottom=y;Width=w;Height=h;}
    private void CheckProxyProperty(){if(Type==16){ForbiddenReads++;throw new InvalidOperationException("Generated shadow companion has no ordinary fill, outline or Shapes");}}
    public void GetBoundingBox(out double x,out double y,out double w,out double h,bool outline)
    {if(!outline)throw new Exception("SUB omitted outlines from bounds");x=Left;y=Bottom;w=Width;h=Height;}
    public void OrderToBack(){BackCalls++;Layer.Shapes.Remove(this);Layer.Shapes.Insert(0,this);}
    public void AddToPowerClip(SubRasterShape frame,int center)
    {scene.ClipAdds++;Layer.Shapes.Remove(this);frame.PowerClip=new SubRasterClip{Shapes=new List<SubRasterShape>{this}};}
    public SubRasterShape ConvertToBitmapEx(int mode,bool dithered,bool transparent,int dpi,int aa,bool profile,bool overprint,int limit)
    {
        scene.RenderCalls++;scene.Composite=this;scene.Mode=mode;scene.Dpi=dpi;scene.Transparent=transparent;scene.Dithered=dithered;scene.AntiAliasing=aa;scene.Profile=profile;scene.OverprintBlack=overprint;
        if(scene.Failure=="null")return null;
        return new SubRasterShape(scene,Left,Bottom,Width+.01,Height+.01){Type=scene.Failure=="type"?3:5,
            Bitmap=new SubRasterBitmap{Transparent=scene.Failure=="transparent"?!transparent:transparent,Image=scene.Failure=="image"?null:new SubRasterImage{
                Width=Math.Ceiling(Width*dpi/25.4)+(scene.Failure=="pixels"?5:0),Height=Math.Ceiling(Height*dpi/25.4)}}};
    }
    public void SetSize(double width,double height){ResizeCalls++;Width=width+(scene.Failure=="geometry"?.1:0);Height=height;}
    public void SetPositionEx(int anchor,double x,double y){Anchor=anchor;Left=x+(scene.Failure=="position"?.1:0);Bottom=y;}
}
