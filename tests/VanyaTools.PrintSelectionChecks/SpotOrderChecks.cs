using System;
using System.Collections.Generic;
using System.Linq;
using VanyaTools.Native;

internal static class SpotOrderChecks
{
    private static int checks;
    private static void Check(bool condition, string message) { checks++; if (!condition) throw new Exception(message); }
    private static void Reject(Action action, string message)
    { try { action(); } catch (InvalidOperationException) { checks++; return; } throw new Exception(message); }
    internal static void Run()
    {
        try
        {
            foreach (bool reverse in new[] { false, true }) foreach (int tint in new[] { 10, 80, 100 })
            {
                var app = new ExportApp { ReverseEnumeration = reverse };
                var page = new ExportPage(app); var baseLayer = page.CreateLayer("Art");
                var white = baseLayer.Add("WHITE", tint); var art = baseLayer.Add(null); var clear = baseLayer.Add("CLEAR", 37);
                // Reproduce the supplied button PDF: WHITE, opaque art, CLEAR.
                Check(page.PaintOrder().SequenceEqual(new[] { white, art, clear }), "Fixture does not reproduce knockout order");
                int count = PrintSpotPlateOrder.Prepare(app, page);
                Check(count == 2 && page.PaintOrder().SequenceEqual(new[] { art, white, clear }), "Technical inks remain under knockout artwork");
                Check(white.Fill.UniformColor.Tint == tint && clear.Fill.UniformColor.Tint == 37, "Spot density changed");
                Check(white.OverprintFill && clear.OverprintFill && !art.OverprintFill, "Plate preparation changed artwork overprint");
                Check(white.X == 10 && white.Y == 20 && white.Width == 30 && white.Height == 40, "Geometry moved");
                Check(white.Fill.UniformColor.IsSpot && white.Fill.UniformColor.SpotColorName == "WHITE", "WHITE turned into process colour");
            }
            foreach (string ink in new[] { "WHITE", "CLEAR" })
            {
                var app = new ExportApp(); var page = new ExportPage(app); var layer = page.CreateLayer("Art");
                var first = layer.Add(ink, 25); var art = layer.Add(null); var last = layer.Add(ink, 75);
                Check(PrintSpotPlateOrder.Prepare(app, page) == 2 && page.PaintOrder().Last() != art && layer.Shapes.SequenceEqual(new[] { art }), "Multiple plates or single-ink export lost objects");
                Check(first.Fill.UniformColor.Tint == 25 && last.Fill.UniformColor.Tint == 75, "Multiple densities merged");
            }
            foreach (string stroke in new[] { null, "CUT", "WHITE" })
            {
                var page = new ExportPage(new ExportApp()); var layer = page.CreateLayer("Art");
                var white = layer.Add("WHITE", 80); var art = layer.Add(null);
                white.Outline.Type = 1;
                white.Outline.Color = new ExportColor { IsSpot = stroke != null, SpotColorName = stroke };
                bool sorted = false;
                int count = PrintSpotPlateOrder.Prepare(page.App, page, () =>
                {
                    sorted = true;
                    Check(page.Layers.Count == 1 && (stroke != "CUT" || white.Fill.Type == 0), "CUT sorted before detaching its stroke or after moving inks");
                });
                var plate = page.PaintOrder().Last();
                Check(sorted && count == 1 && plate.OverprintFill && plate.Fill.UniformColor.Tint == 80, "Outlined plate lost its tint");
                if (stroke == "WHITE")
                    Check(plate == white && white.Outline.Type == 1 && white.OverprintOutline, "Same-ink outline lost");
                else
                    Check(plate != white && plate.Outline.Type == 0 && white.Fill.Type == 0 && white.Outline.Type == 1 &&
                        white.Outline.Color.SpotColorName == stroke && layer.Shapes.SequenceEqual(new[]{white, art}), "Original stroke lost or moved");
            }
            var ordinary = new ExportPage(new ExportApp()); var ordinaryLayer = ordinary.CreateLayer("Art");
            ordinaryLayer.Add("CUT"); ordinaryLayer.Add("white"); ordinaryLayer.Add(null);
            var unchanged = ordinary.PaintOrder().ToArray();
            Check(PrintSpotPlateOrder.Prepare(ordinary.App, ordinary) == 0 && ordinary.Layers.Count == 1 && ordinary.PaintOrder().SequenceEqual(unchanged), "Ordinary artwork or unrelated spots changed");
            var sub = new ExportPage(new ExportApp());
            var artwork = sub.CreateLayer("Art");
            var clip = artwork.Add(null);
            var bitmap = new ExportShape { Type = 5, Bitmap = new ExportBitmap { SizeWidth = 2000, SizeHeight = 4000 } };
            clip.PowerClip = new ExportClip { Shapes = new List<ExportShape>{ bitmap } };
            Check(!PrintSpotPlateOrder.NeedsTechnicalLayers(sub, out bool fast) && fast, "Small clipped image did not qualify for deferred ZIP");
            var speedSettings=PrintRasterResolution.Settings(300,true,fast).ToDictionary(x=>x.Key,x=>x.Value);
            var compactSettings=PrintRasterResolution.Settings(300,true).ToDictionary(x=>x.Key,x=>x.Value);
            Check((int)speedSettings["BitmapCompression"]==0 && (int)compactSettings["BitmapCompression"]==3 && compactSettings.Where(p=>p.Key!="BitmapCompression").All(p=>p.Value.Equals(speedSettings[p.Key])), "Deferred compression changed resolution or other output options");
            var photo=artwork.Add(null);photo.Type=5;photo.Bitmap=new ExportBitmap{SizeWidth=5000,SizeHeight=5000};
            Check(!PrintSpotPlateOrder.NeedsTechnicalLayers(sub,out fast) && !fast,"Outer photograph ignored by the bitmap budget");
            photo.Visible=false;
            bitmap.Bitmap.SizeWidth=0;
            Check(!PrintSpotPlateOrder.NeedsTechnicalLayers(sub,out fast) && !fast,"Unknown bitmap dimensions allowed deferred ZIP");
            bitmap.Bitmap=null;
            Check(!PrintSpotPlateOrder.NeedsTechnicalLayers(sub,out fast) && !fast,"Missing bitmap prevented the ZIP fallback");
            bitmap.Bitmap=new ExportBitmap{SizeWidth=8000,SizeHeight=4000};
            Check(!PrintSpotPlateOrder.NeedsTechnicalLayers(sub,out fast) && fast,"32 MP boundary excluded");
            bitmap.Bitmap.SizeWidth++;
            Check(!PrintSpotPlateOrder.NeedsTechnicalLayers(sub,out fast) && !fast,"Bitmap beyond the budget allowed deferred ZIP");
            bitmap.Bitmap.SizeWidth=2000;
            artwork.Add("CLEAR");
            Check(PrintSpotPlateOrder.NeedsTechnicalLayers(sub,out fast) && !fast && sub.Layers.Count==1, "Spot preflight changed a hidden document or enabled deferred ZIP");
            foreach (bool clipped in new[] { false, true })
            {
                var page = new ExportPage(new ExportApp()); var layer = page.CreateLayer("Art"); var child = layer.Add("WHITE");
                layer.Shapes.Remove(child); var root = layer.Add(null);
                if (clipped) root.PowerClip = new ExportClip { Shapes = new List<ExportShape> { child } };
                else { root.Type = 7; root.Shapes.Add(child);child.Parent=root; }
                if(clipped){Reject(() => PrintSpotPlateOrder.Prepare(page.App, page), "PowerClip context was discarded");Check(page.Layers.Count == 1 && layer.Shapes.Single() == root, "Rejected clipping partially changed output");}
                else{Check(PrintSpotPlateOrder.Prepare(page.App,page)==1,"Ordinary grouped plate was rejected");Check(child.Parent==null && child.Layer!=layer && root.Shapes.Count==0,"Grouped plate was not extracted to its print layer");}
            }
            foreach (string variant in new[] { "plain", "hidden", "transparency", "effect" })
            {
                var page = new ExportPage(new ExportApp()); var layer = page.CreateLayer("Art");
                var outer = layer.Add(null); outer.Type = 7;
                var inner = layer.Add(null); inner.Type = 7; layer.Shapes.Remove(inner); outer.Shapes.Add(inner); inner.Parent = outer;
                var white = layer.Add("WHITE", 80); var clear = layer.Add("CLEAR", 60); var art = layer.Add(null);
                foreach (var item in new[] { white, clear, art }) { layer.Shapes.Remove(item); inner.Shapes.Add(item); item.Parent = inner; }
                if (variant == "hidden") outer.Visible = false;
                if (variant == "transparency") outer.Transparency.Type = 1;
                if (variant == "effect") inner.Effects.Count = 1;
                if (variant == "plain")
                {
                    Check(PrintSpotPlateOrder.Prepare(page.App, page) == 2, "Deeply grouped technical inks rejected");
                    Check(inner.Shapes.SequenceEqual(new[] { art }) && art.Parent == inner, "Artwork grouping changed");
                    Check(white.Fill.UniformColor.Tint == 80 && clear.Fill.UniformColor.Tint == 60 && white.OverprintFill && clear.OverprintFill, "Nested plate density or overprint changed");
                }
                else if (variant == "hidden") Check(PrintSpotPlateOrder.Prepare(page.App, page) == 0 && page.Layers.Count == 1, "Hidden group became printable");
                else { Reject(() => PrintSpotPlateOrder.Prepare(page.App, page), "Inherited appearance discarded: " + variant); Check(page.Layers.Count == 1 && inner.Shapes.Count == 3, "Failed preflight partially moved nested plates"); }
            }
            foreach(int dpi in new[]{150,300})foreach(bool lossless in new[]{false,true})
            {
                var settings=PrintRasterResolution.Settings(dpi,lossless).ToDictionary(x=>x.Key,x=>x.Value);
                Check((bool)settings["DownsampleColor"] && (bool)settings["DownsampleGray"] && (int)settings["ColorResolution"]==dpi && (int)settings["GrayResolution"]==dpi,"Selected print DPI was disabled by lossless compression");
                Check((int)settings["BitmapCompression"]==(lossless?3:2) && (int)settings["MonoResolution"]==1200,"Compression or monochrome line-art quality changed");
            }
            foreach (string failure in new[] { "move", "geometry", "tint", "overprint", "printable" })
            {
                var page = new ExportPage(new ExportApp { Failure = failure }); var layer = page.CreateLayer("Art"); layer.Add("WHITE"); layer.Add(null);
                Reject(() => PrintSpotPlateOrder.Prepare(page.App, page), "Invalid plate move accepted: " + failure);
            }
            Console.WriteLine("Print spot-order checks passed: " + checks + ". Supplied PDF order reproduced with fake native objects; no source document modified.");
            return;
        }
        catch { throw; }
    }
}

public sealed class ExportApp
{
    public string Failure; public bool ReverseEnumeration;
    public ExportRange CreateShapeRange() => new ExportRange(this);
}
public sealed class ExportPage
{
    public readonly ExportApp App; public List<ExportLayer> Layers = new List<ExportLayer>();
    public ExportPage(ExportApp app) { App = app; }
    public ExportLayer CreateLayer(string name) { var layer = new ExportLayer(this, name); Layers.Add(layer); return layer; }
    public IEnumerable<ExportShape> PaintOrder() => Layers.SelectMany(l => l.Shapes);
}
public sealed class ExportLayer
{
    public readonly ExportPage Page; public string Name; public bool Visible = true, Editable = true;
    public bool Printable { get => Page.App.Failure != "printable" || Name == "Art"; set { } }
    public List<ExportShape> Shapes = new List<ExportShape>();
    public ExportLayer(ExportPage page, string name) { Page = page; Name = name; }
    public ExportShape Add(string ink, int tint = 100)
    {
        var shape = new ExportShape { Layer = this };
        if (ink != null) { shape.Fill.Type = 1; shape.Fill.UniformColor = new ExportColor { IsSpot = true, SpotColorName = ink, Tint = tint }; }
        Shapes.Add(shape); return shape;
    }
}
public sealed class ExportShape
{
    public ExportBitmap Bitmap;
    private static int next; public int StaticID = ++next, Type = 3;
    public ExportLayer Layer;public ExportShape Parent;public bool Visible=true;public ExportTransparency Transparency=new ExportTransparency();public ExportEffects Effects=new ExportEffects(); public ExportFill Fill = new ExportFill(); public ExportOutline Outline = new ExportOutline();
    public List<ExportShape> Shapes = new List<ExportShape>(); public ExportClip PowerClip;
    public double X = 10, Y = 20, Width = 30, Height = 40;
    private bool overprint;
    public bool OverprintOutline;
    public ExportShape Duplicate(double dx, double dy)
    {
        var copy = Layer.Add(Fill.UniformColor.SpotColorName, (int)Fill.UniformColor.Tint);
        copy.Outline.Type = Outline.Type; copy.Outline.Color = Outline.Color;
        copy.X = X + dx; copy.Y = Y + dy;
        return copy;
    }
    public bool OverprintFill { get => overprint; set { if (Layer.Page.App.Failure != "overprint") overprint = value; } }
    public void GetBoundingBox(out double x, out double y, out double w, out double h, bool outline)
    { x = X; y = Y; w = Width; h = Height; }
}
public sealed class ExportRange
{
    private readonly ExportApp app; private readonly List<ExportShape> items = new List<ExportShape>();
    public ExportRange(ExportApp app) { this.app = app; }
    public void Add(object shape) => items.Add((ExportShape)shape);
    public void MoveToLayer(ExportLayer target)
    {
        if (app.Failure == "move") return;
        foreach (var shape in app.ReverseEnumeration ? items.AsEnumerable().Reverse() : items)
        {
            if(shape.Parent!=null){shape.Parent.Shapes.Remove(shape);shape.Parent=null;}
            shape.Layer.Shapes.Remove(shape); shape.Layer = target; target.Shapes.Add(shape);
            if (app.Failure == "geometry") shape.X++;
            if (app.Failure == "tint") shape.Fill.UniformColor.Tint = 1;
        }
    }
}
public sealed class ExportFill { public int Type; public ExportColor UniformColor = new ExportColor(); public void ApplyNoFill() => Type = 0; }
public sealed class ExportBitmap { public int SizeWidth, SizeHeight; }
public sealed class ExportColor { public bool IsSpot; public string SpotColorName; public double Tint; }
public sealed class ExportOutline { public int Type; public ExportColor Color; public void SetNoOutline() => Type = 0; }
public sealed class ExportClip { public List<ExportShape> Shapes; }
public sealed class ExportTransparency { public int Type; }
public sealed class ExportEffects { public int Count; }
