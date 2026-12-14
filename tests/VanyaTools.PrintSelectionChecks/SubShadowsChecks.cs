using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using VanyaTools.Native;

internal static class SubShadowsChecks
{
    private static int checks;
    private static void Check(bool value,string label){if(!value)throw new Exception(label);checks++;}
    private static void Near(double a,double b,string label)=>Check(Math.Abs(a-b)<.000001,label);
    private static void Reject(Action action,string label){try{action();}catch(InvalidOperationException){checks++;return;}throw new Exception(label);}
    internal static void Run()
    {
        IncludeAndDiscover();SeparateShadowOnly();NormalBlend();ControlWrapperGuard();Preflight();NativeFailures();
        Console.WriteLine("SUB shadow-only checks passed: "+checks+". Structural native doubles; no Corel or customer files.");
    }
    private static void IncludeAndDiscover()
    {
        var fixture=new ShadeFixture();var selected=new ShadeRange(fixture.Control);
        Check(SubPrintShadows.HasLive(selected),"Control-only selection did not discover live shadow");
        Check(fixture.Effect.Separations==0&&fixture.Scene.RenderCalls==0,"Shadow discovery changed the source");
        var ready=(ShadeRange)SubPrintShadows.IncludeCompanions(fixture.Scene,selected);
        Check(ready.Items.SequenceEqual(new[]{fixture.Control,fixture.Proxy}),"Control-only selection did not include its generated companion");
        Check(selected.Items.SequenceEqual(new[]{fixture.Control}),"Including companion modified source selection");
        var already=new ShadeRange(fixture.Proxy,fixture.Control);
        var dedup=(ShadeRange)SubPrintShadows.IncludeCompanions(fixture.Scene,already);
        Check(dedup.Items.Count==2&&dedup.Items.Count(s=>s==fixture.Proxy)==1,"Selected companion duplicated");
        var group=new ShadeShape(fixture.Scene){Type=7};group.Shapes.Add(fixture.Control);group.Shapes.Add(fixture.Proxy);
        var nested=new ShadeRange(group,fixture.Control);
        var nestedReady=(ShadeRange)SubPrintShadows.IncludeCompanions(fixture.Scene,nested);
        Check(nestedReady.Items.SequenceEqual(new[]{group,fixture.Control}),"Companion already present under a selected group was added as another root");
        Check(fixture.Proxy.ForbiddenReads==0,"Discovery queried unsupported generated companion properties");
        fixture.Control.Visible=false;
        Check(!SubPrintShadows.HasLive(new ShadeRange(fixture.Control,fixture.Proxy)),"Hidden control was treated as printable live shadow");
        var plain=new ShadeShape(fixture.Scene);plain.Effects.Add(new ShadeEffect{Type=4});
        Check(!SubPrintShadows.HasLive(new ShadeRange(plain)),"Unrelated live effect was classified as a shadow");
    }
    private static void SeparateShadowOnly()
    {
        foreach(int dpi in new[]{150,300,600})
        {
            var fixture=new ShadeFixture();fixture.Shadow.Transparency.MergeMode=12;fixture.Shadow.Transparency.Opacity=63;
            var vector=new ShadeShape(fixture.Scene){SpotName="WHITE",Left=71,Bottom=81,Width=11,Height=7};
            var source=new ShadeRange(fixture.Control,fixture.Proxy,vector);
            var before=new[]{fixture.Control.Left,fixture.Control.Bottom,fixture.Control.Width,fixture.Control.Height};
            Check(SubPrintShadows.Prepare(source,dpi)==1,"One live effect was not prepared exactly once");
            Check(fixture.Effect.Separations==1&&fixture.Scene.RenderCalls==1,"Control or neighboring art was rasterized with shadow");
            Check(fixture.Control.RenderCalls==0&&vector.RenderCalls==0&&fixture.Control.Type==6&&vector.Type==3&&vector.SpotName=="WHITE","Control/vector/spot artwork changed");
            Check(new[]{fixture.Control.Left,fixture.Control.Bottom,fixture.Control.Width,fixture.Control.Height}.SequenceEqual(before),"Shadow separation moved or scaled control");
            var bitmap=fixture.Scene.Bitmaps.Single();
            Check(bitmap.Type==5&&bitmap.Bitmap.Transparent,"Detached shadow is not a transparent bitmap");
            Check(fixture.Scene.Mode==4&&fixture.Scene.Transparent&&!fixture.Scene.Dithered&&fixture.Scene.Dpi==dpi&&fixture.Scene.AntiAliasing==1&&fixture.Scene.Profile&&!fixture.Scene.OverprintBlack,"Wrong native shadow conversion parameters");
            Check(fixture.Scene.MergeAtRender==0&&fixture.Scene.OpacityAtRender==63,"Merge was baked twice or shadow opacity was removed before rasterization");
            Check(bitmap.Transparency.MergeMode==12,"Shadow blend with surrounding vectors was lost");
            Check(bitmap.Transparency.Type!=0&&bitmap.Transparency.ApplyCalls==1,"Blend restoration did not initialize a Corel object-transparency effect");
            Check(bitmap.Transparency.Uniform==0&&bitmap.Transparency.Opacity==100&&bitmap.Transparency.UniformAssignments.All(v=>v==0),"Restored blend changed the already baked shadow opacity");
            Near(bitmap.Left,fixture.Shadow.Left,"Shadow x changed");Near(bitmap.Bottom,fixture.Shadow.Bottom,"Shadow y changed");
            Near(bitmap.Width,fixture.Shadow.Width,"Shadow width changed");Near(bitmap.Height,fixture.Shadow.Height,"Shadow height changed");
            Check(bitmap.Anchor==5&&bitmap.Resizes==1,"Pixel-rounded shadow geometry not restored 1:1");
            Check(!SubPrintShadows.HasLive(source),"Detached owned control still reports the original live effect");
            Check(fixture.Proxy.ForbiddenReads==0,"Preparing shadow queried companion fill/outline/Shapes");
        }
        var multiple=new ShadeFixture();var extra=new ShadeShape(multiple.Scene){Left=80,Bottom=2,Width=10,Height=15};
        extra.Transparency.Type=1;
        multiple.Effect.Returned.Add(extra);
        Check(SubPrintShadows.Prepare(new ShadeRange(multiple.Control),300)==1&&multiple.Scene.RenderCalls==2,"Multiple separated shadow parts were not rendered independently");
    }
    private static void NormalBlend()
    {
        var fixture=new ShadeFixture();
        Check(SubPrintShadows.Prepare(new ShadeRange(fixture.Control),300)==1,"Normal-blend shadow failed");
        var bitmap=fixture.Scene.Bitmaps.Single();
        Check(bitmap.Transparency.Type==0&&bitmap.Transparency.ApplyCalls==0&&bitmap.Transparency.MergeSetAttempts==0,"Normal blend tried setting MergeMode on a bitmap without object transparency");
        Check(bitmap.Bitmap.Transparent&&bitmap.Transparency.Opacity==100,"Normal-blend pixel alpha was changed by an extra object effect");
        var bare=new ShadeTransparency();
        Reject(()=>bare.MergeMode=12,"Fixture must reject MergeMode when Corel object transparency is absent");
    }
    private static void ControlWrapperGuard()
    {
        foreach(bool clipped in new[]{false,true})
        {
            var fixture=new ShadeFixture();var wrapper=new ShadeShape(fixture.Scene){Type=clipped?3:7};
            if(clipped)wrapper.PowerClip=new ShadeClip{Shapes=new List<ShadeShape>{fixture.Control}};
            else wrapper.Shapes.Add(fixture.Control);
            fixture.Effect.Returned=new List<ShadeShape>{wrapper};
            Reject(()=>SubPrintShadows.Prepare(new ShadeRange(fixture.Control),300),"Separated wrapper containing the control was rasterized");
            Check(fixture.Scene.RenderCalls==0&&fixture.Control.RenderCalls==0&&wrapper.Transparency.MergeSetAttempts==0,"Ownership check happened after raster/blend mutation");
        }
        var missing=new ShadeFixture();missing.Effect.Returned=new List<ShadeShape>{missing.Control};
        Reject(()=>SubPrintShadows.Prepare(new ShadeRange(missing.Control),300),"Separate returning only the control was accepted");
        Check(missing.Scene.RenderCalls==0,"Missing-shadow failure rendered the control");
    }
    private static void Preflight()
    {
        foreach(int dpi in new[]{150,300,600})
        {
            var fixture=new ShadeFixture();SubPrintShadows.Preflight(new ShadeRange(fixture.Control),dpi);
            Check(fixture.Effect.Separations==0&&fixture.Scene.RenderCalls==0,"Shadow preflight mutated artwork");
            Check(RasterCaptureMemory.LastPixels==(long)Math.Ceiling(fixture.Proxy.Width*dpi/25.4)*(long)Math.Ceiling(fixture.Proxy.Height*dpi/25.4),"Shadow-only budget included control or excluded shadow bounds");
        }
        var huge=new ShadeFixture();huge.Proxy.Width=5000;huge.Proxy.Height=5000;
        Reject(()=>SubPrintShadows.Preflight(new ShadeRange(huge.Control),600),"Huge shadow passed preflight");
        Check(huge.Effect.Separations==0&&huge.Scene.RenderCalls==0,"Pixel limit checked after separating source effects");
        var invalid=new ShadeFixture();Reject(()=>SubPrintShadows.Preflight(new ShadeRange(invalid.Control),72),"Unsupported shadow DPI accepted");
        Check(invalid.Effect.Separations==0,"Invalid DPI changed the live shadow");
    }
    private static void NativeFailures()
    {
        foreach(string failure in new[]{"null","type","opaque","image","pixels","geometry","position"})
        {
            var fixture=new ShadeFixture();fixture.Scene.Failure=failure;
            Reject(()=>SubPrintShadows.Prepare(new ShadeRange(fixture.Control),300),"Invalid native shadow bitmap accepted: "+failure);
            Check(fixture.Control.RenderCalls==0,"Shadow failure modified the control: "+failure);
        }
    }
}
public sealed class ShadeFixture
{
    public readonly ShadeScene Scene=new ShadeScene();public readonly ShadeShape Control,Proxy,Shadow;public readonly ShadeEffect Effect;
    public ShadeFixture()
    {
        Control=new ShadeShape(Scene){Type=6,Left=10,Bottom=20,Width=30,Height=40};
        Proxy=new ShadeShape(Scene){Type=16,Left=-5.3,Bottom=4.2,Width=50.8,Height=25.4};
        Shadow=new ShadeShape(Scene){Left=Proxy.Left,Bottom=Proxy.Bottom,Width=Proxy.Width,Height=Proxy.Height};
        Shadow.Transparency.Type=1; // separated mask has an object-transparency effect
        Effect=new ShadeEffect{Type=5,Control=Control,DropShadow=new ShadeDropShadow{ShadowGroup=Proxy},Returned=new List<ShadeShape>{Control,Shadow}};
        Control.Effects.Add(Effect);
    }
}
public sealed class ShadeScene
{
    public int RenderCalls,Mode,Dpi,AntiAliasing,MergeAtRender;public double OpacityAtRender;
    public bool Transparent,Dithered,Profile,OverprintBlack;public string Failure;
    public readonly List<ShadeShape> Bitmaps=new List<ShadeShape>();
    public ShadeRange CreateShapeRange()=>new ShadeRange();
}
public sealed class ShadeRange : IEnumerable
{
    public readonly List<ShadeShape> Items;public ShadeRange(params ShadeShape[] shapes){Items=shapes.ToList();}
    public void Add(ShadeShape shape){Items.Add(shape);}public IEnumerator GetEnumerator()=>Items.GetEnumerator();
}
public sealed class ShadeEffect
{
    public int Type,Separations;public ShadeShape Control;public ShadeDropShadow DropShadow;public List<ShadeShape> Returned;
    public ShadeRange Separate(){Separations++;Control.Effects.Remove(this);return new ShadeRange(Returned.ToArray());}
}
public sealed class ShadeDropShadow{public ShadeShape ShadowGroup;}
public sealed class ShadeClip{public List<ShadeShape> Shapes;}
public sealed class ShadeBitmap{public bool Transparent;public ShadeImage Image;}
public sealed class ShadeImage{public double Width,Height;}
public sealed class ShadeTransparency
{
    private int merge,uniform;public int Type,ApplyCalls,MergeSetAttempts;public double Opacity=100;
    public readonly List<int> Assignments=new List<int>(),UniformAssignments=new List<int>();
    public int MergeMode{get=>merge;set{MergeSetAttempts++;RequireEffect();merge=value;Assignments.Add(value);}}
    public int Uniform{get=>uniform;set{RequireEffect();uniform=value;UniformAssignments.Add(value);Opacity=100-value;}}
    public void ApplyUniformTransparency(int amount){ApplyCalls++;Type=1;Uniform=amount;}
    private void RequireEffect(){if(Type==0)throw new InvalidOperationException("Corel shape has no object transparency");}
}
public sealed class ShadeShape
{
    private static int next;private readonly ShadeScene scene;private readonly List<ShadeShape> shapes=new List<ShadeShape>();
    private readonly List<ShadeEffect> effects=new List<ShadeEffect>();
    public int StaticID=++next,Type=3,RenderCalls,ForbiddenReads,Anchor,Resizes;public bool Visible=true;
    public double Left,Bottom,Width=10,Height=20;public string SpotName;
    public ShadeClip PowerClip;public ShadeBitmap Bitmap;public readonly ShadeTransparency Transparency=new ShadeTransparency();
    public ShadeShape(ShadeScene scene){this.scene=scene;}
    private void CompanionGuard(){if(Type==16){ForbiddenReads++;throw new InvalidOperationException("Generated shadow companion is not ordinary artwork");}}
    public List<ShadeShape> Shapes{get{CompanionGuard();return shapes;}}
    public List<ShadeEffect> Effects{get{CompanionGuard();return effects;}}
    public void GetBoundingBox(out double x,out double y,out double w,out double h,bool outline)
    {if(!outline)throw new Exception("Shadow bounds excluded outlines");x=Left;y=Bottom;w=Width;h=Height;}
    public ShadeShape ConvertToBitmapEx(int mode,bool dithered,bool transparent,int dpi,int aa,bool profile,bool overprint,int limit)
    {
        RenderCalls++;scene.RenderCalls++;scene.Mode=mode;scene.Dpi=dpi;scene.Transparent=transparent;scene.Dithered=dithered;scene.AntiAliasing=aa;scene.Profile=profile;scene.OverprintBlack=overprint;
        scene.MergeAtRender=Transparency.MergeMode;scene.OpacityAtRender=Transparency.Opacity;
        if(scene.Failure=="null")return null;
        var bitmap=new ShadeShape(scene){Type=scene.Failure=="type"?3:5,Left=Left,Bottom=Bottom,Width=Width+.01,Height=Height+.01,
            Bitmap=new ShadeBitmap{Transparent=scene.Failure!="opaque",Image=scene.Failure=="image"?null:new ShadeImage{
                Width=Math.Ceiling(Width*dpi/25.4)+(scene.Failure=="pixels"?5:0),Height=Math.Ceiling(Height*dpi/25.4)}}};scene.Bitmaps.Add(bitmap);return bitmap;
    }
    public void SetSize(double width,double height){Resizes++;Width=width+(scene.Failure=="geometry"?.1:0);Height=height;}
    public void SetPositionEx(int anchor,double x,double y){Anchor=anchor;Left=x+(scene.Failure=="position"?.1:0);Bottom=y;}
}
