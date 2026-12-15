using System;
using System.Collections.Generic;
using System.Linq;
using VanyaTools.Native;

internal static class PowerClipRenderChecks
{
    private static int checks;
    private static void Check(bool value,string label){if(!value)throw new Exception(label);checks++;}
    private static void Reject(Action action,string label){try{action();}catch(InvalidOperationException){checks++;return;}throw new Exception(label);}
    internal static void Run()
    {
        foreach(int dpi in new[]{150,300})
        {
            var inner=Clip();var outer=Clip(inner);var group=new RenderShape{Type=7,Shapes=new List<RenderShape>{outer}};
            var page=Page(group);
            Check(PrintPowerClipRender.HasClips(page),"Nested clip not detected");
            Check(PrintPowerClipRender.Prepare(page,dpi)==1,"Outer PowerClip must composite its nested clip once");
            Check(outer.Calls==1&&inner.Calls==0&&group.Shapes[0]==outer,"Nested composition or stacking changed");
            Check(outer.Mode==4&&outer.Transparent&&!outer.Dithered&&outer.Profile&&!outer.Overprint&&outer.Dpi==dpi&&outer.AA==1,"Wrong native render parameters");
            Check(outer.Raster.Left==-19.17&&outer.Raster.Bottom==12.34&&outer.Raster.Width==88.03&&outer.Raster.Height==68.07,"Pixel rounding changed physical bounds");
            Check(outer.Raster.Anchor==5&&outer.Raster.Resizes==1,"Bitmap not anchored to original bottom-left");
            Check(RasterCaptureMemory.LastPixels==(long)Math.Ceiling(88.03*dpi/25.4)*(long)Math.Ceiling(68.07*dpi/25.4),"Wrong memory preflight dimensions");
        }
        var cyan = new RenderShape { Type = 5, Bitmap = new RenderBitmap { Mode = 5 } };
        var pure = Clip(cyan);
        Check(PrintPowerClipRender.Prepare(Page(pure),300)==1 && pure.Mode==5, "CMYK-only composite converted to RGB");
        var red = new RenderShape { Fill = new RenderFill { Type = 1 } };
        var mixed = Clip(cyan,red);
        Check(PrintPowerClipRender.Prepare(Page(mixed),300)==0 && mixed.Calls==0, "Mixed process models were flattened");
        red.OverprintFill = true;
        var overprint = Clip(red);
        Check(PrintPowerClipRender.Prepare(Page(overprint),300)==0 && overprint.Calls==0, "Overprint baked into process ink");
        var plain=new RenderShape();var hidden=Clip();hidden.Visible=false;
        var notPrinted=Clip();var page2=Page(plain,hidden);
        page2.Layers.Add(new RenderLayer{Printable=false,Shapes=new List<RenderShape>{notPrinted}});
        page2.Layers.Add(new RenderLayer{Visible=false,Shapes=new List<RenderShape>{Clip()}});
        Check(!PrintPowerClipRender.HasClips(page2)&&PrintPowerClipRender.Prepare(page2,300)==0,"Hidden/nonprinting/plain art rendered");
        var master=Clip();var masterPage=Page();masterPage.Master=new RenderLayer{Shapes=new List<RenderShape>{master}};
        Check(PrintPowerClipRender.HasClips(masterPage)&&PrintPowerClipRender.Prepare(masterPage,150)==1&&master.Calls==1,"Shared master PowerClip omitted");
        foreach(string ink in new[]{"WHITE","clear","CuT","CutContour"})foreach(bool outline in new[]{false,true})
        {
            var first=Clip();var technical=new RenderShape();
            var color=new RenderColor{IsSpot=true,SpotColorName=ink};
            if(outline){technical.Outline.Type=1;technical.Outline.Color=color;}else{technical.Fill.Type=1;technical.Fill.UniformColor=color;}
            var last=Clip(new RenderShape{Type=7,Shapes=new List<RenderShape>{technical}});
            Reject(()=>PrintPowerClipRender.Prepare(Page(first,last),300),"Technical separation silently flattened: "+ink);
            Check(first.Calls==0&&last.Calls==0,"Technical ink rejected after destructive work");
        }
        foreach(string failure in new[]{"null","type","pixels","geometry"})
        {
            var clip=Clip();clip.Failure=failure;
            Reject(()=>PrintPowerClipRender.Prepare(Page(clip),300),"Bad native bitmap accepted: "+failure);
        }
        var huge=Clip();huge.Width=5000;huge.Height=5000;
        Reject(()=>PrintPowerClipRender.Prepare(Page(huge),300),"Unbounded raster allocation accepted");
        Check(huge.Calls==0,"Oversized clip rendered before rejecting it");
        Reject(()=>PrintPowerClipRender.Prepare(Page(Clip()),72),"Unsupported DPI accepted");
        Console.WriteLine("PowerClip native render adapter checks passed: "+checks+".");
    }
    private static RenderShape Clip(params RenderShape[] children)=>new RenderShape{PowerClip=new RenderClip{Shapes=new List<RenderShape>(children.Length==0?new[]{new RenderShape()}:children)}};
    private static RenderPage Page(params RenderShape[] shapes)=>new RenderPage{Layers=new List<RenderLayer>{new RenderLayer{Shapes=new List<RenderShape>(shapes)}}};
}
public sealed class RenderPage
{
    public List<RenderLayer> Layers;public RenderLayer Master;
    public IEnumerable<RenderShape> Shapes {get{foreach(var layer in Layers.Concat(Master==null?new RenderLayer[0]:new[]{Master}))foreach(var s in layer.Shapes){s.Layer=layer;yield return s;}}}
}
public sealed class RenderLayer{public bool Visible=true,Printable=true;public List<RenderShape> Shapes;}
public sealed class RenderClip{public List<RenderShape> Shapes;public bool ContentsLocked;}
public sealed class RenderColor{public int Type=5;public bool IsSpot;public string SpotColorName;}
public sealed class RenderFill{public int Type;public RenderColor UniformColor=new RenderColor();}
public sealed class RenderOutline{public int Type;public RenderColor Color=new RenderColor();}
public sealed class RenderImage{public double Width,Height;}
public sealed class RenderBitmap{public RenderImage Image;public int Mode=4;}
public sealed class RenderEffect{public int Type=1;}
public sealed class RenderShape
{
    private static int next;public int StaticID=++next,Type=3,Calls,Mode,Dpi,AA,Anchor,Resizes;
    public bool Visible=true,Transparent,Dithered,Profile,Overprint,OverprintFill,OverprintOutline;public string Failure;public RenderLayer Layer;
    public double Left=-19.17,Bottom=12.34,Width=88.03,Height=68.07;
    public RenderClip PowerClip;public List<RenderShape> Shapes=new List<RenderShape>();
    public RenderFill Fill=new RenderFill();public RenderOutline Outline=new RenderOutline();
    // These are legacy-composite fixtures, not eligible plain native branches.
    public List<RenderEffect> Effects=new List<RenderEffect>{new RenderEffect()};
    public RenderShape Raster;public RenderBitmap Bitmap;
    public void GetBoundingBox(out double x,out double y,out double w,out double h,bool outline){if(!outline)throw new Exception("Outline omitted");x=Left;y=Bottom;w=Width;h=Height;}
    public RenderShape ConvertToBitmapEx(int mode,bool dithered,bool transparent,int dpi,int aa,bool profile,bool overprint,int limit)
    {
        Calls++;Mode=mode;Dithered=dithered;Transparent=transparent;Dpi=dpi;AA=aa;Profile=profile;Overprint=overprint;
        if(Failure=="null")return null;
        Raster=new RenderShape{Type=Failure=="type"?3:5,Width=Width+.01,Height=Height+.01,Failure=Failure,
            Bitmap=new RenderBitmap{Image=new RenderImage{Width=Math.Ceiling(Width*dpi/25.4)+(Failure=="pixels"?10:0),Height=Math.Ceiling(Height*dpi/25.4)}}};
        return Raster;
    }
    public void SetSize(double w,double h){Resizes++;Width=w+(Failure=="geometry"?1:0);Height=h;}
    public void SetPositionEx(int anchor,double x,double y){Anchor=anchor;Left=x;Bottom=y;}
}
