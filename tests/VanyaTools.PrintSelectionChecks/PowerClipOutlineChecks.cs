using System;
using System.Collections.Generic;
using System.Linq;
using VanyaTools.Native;

internal static class PowerClipOutlineChecks
{
    private static int checks;
    private static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
    internal static void Run()
    {
        foreach (int justification in new[] { 1, 2 }) foreach (bool behind in new[] { false, true })
        foreach (bool grouped in new[] { false, true })
        {
            var app = new ClipOutlineApp(); var page = new ClipOutlinePage(); var layer = page.Layers[0];
            var frame = Frame(justification); frame.Outline.BehindFill = behind;
            var content = frame.PowerClip.Shapes.Single();
            var roots = layer.Shapes;
            if (grouped) { var group = new ClipOutlineShape { Type = 7 }; roots.Add(group); roots = group.Shapes; }
            roots.Add(frame); frame.Parent = roots;
            var geometry = new[] { frame.X, frame.Y, frame.Width, frame.Height };
            Check(PrintPowerClipOutlines.Prepare(app, page) == 1, "Offset PowerClip outline not prepared");
            Check(frame.PowerClip.Shapes.Single() == content && content.Outline.Conversions == 0, "Clipped artwork changed");
            Check(geometry.SequenceEqual(new[] { frame.X, frame.Y, frame.Width, frame.Height }), "Frame moved or scaled");
            Check(frame.Outline.Type == 0 && frame.Outline.Conversions == 1, "Live outline remains for broken PDF conversion");
            Check(roots.Count == 2 && roots.IndexOf(frame) == (behind ? 1 : 0), "Native outline order overwritten");
            Check(PrintPowerClipOutlines.Prepare(app, page) == 0 && roots.Count == 2, "Preparation is not idempotent");
        }
        var nestedPage = new ClipOutlinePage(); var outer = Frame(2); var inner = Frame(1);
        nestedPage.Layers[0].Shapes.Add(outer); outer.Parent = nestedPage.Layers[0].Shapes;
        outer.PowerClip.Shapes.Add(inner); inner.Parent = outer.PowerClip.Shapes;
        Check(PrintPowerClipOutlines.Prepare(new ClipOutlineApp(), nestedPage) == 2, "Nested frames skipped or new siblings revisited");
        Check(outer.PowerClip.Shapes.Contains(inner) && inner.Outline.Conversions == 1, "Nested clipping context lost");

        foreach (string skip in new[] { "no-outline", "hairline", "centred", "spot", "transparent", "effect", "hidden-shape", "hidden-layer", "nonprinting-layer", "no-clip" })
        {
            var page = new ClipOutlinePage(); var frame = Frame(2); page.Layers[0].Shapes.Add(frame); frame.Parent = page.Layers[0].Shapes;
            if (skip == "no-outline") frame.Outline.Type = 0;
            if (skip == "hairline") frame.Outline.Width = 0;
            if (skip == "centred") frame.Outline.Justification = 0;
            if (skip == "spot") frame.Outline.Color.IsSpot = true;
            if (skip == "transparent") frame.Transparency.Type = 1;
            if (skip == "effect") frame.Effects.Count = 1;
            if (skip == "hidden-shape") frame.Visible = false;
            if (skip == "hidden-layer") page.Layers[0].Visible = false;
            if (skip == "nonprinting-layer") page.Layers[0].Printable = false;
            if (skip == "no-clip") frame.PowerClip = null;
            Check(PrintPowerClipOutlines.Prepare(new ClipOutlineApp(), page) == 0 && frame.Outline.Conversions == 0,
                "Unrelated artwork changed: " + skip);
        }
        foreach (string failure in new[] { "throw", "null", "original", "live-stroke", "lost-clip", "lost-child", "shift", "scale" })
        {
            var page = new ClipOutlinePage(); var frame = Frame(2); frame.Failure = failure;
            page.Layers[0].Shapes.Add(frame); frame.Parent = page.Layers[0].Shapes;
            bool failed = false;
            try { PrintPowerClipOutlines.Prepare(new ClipOutlineApp(), page); }
            catch (InvalidOperationException) { failed = true; }
            Check(failed, "Invalid native preparation accepted: " + failure);
        }
        // A shared reference or malformed native cycle must not loop forever.
        var cyclePage = new ClipOutlinePage(); var cycle = Frame(2); cycle.PowerClip.Shapes.Add(cycle);
        cycle.Parent = cyclePage.Layers[0].Shapes; cycle.Parent.Add(cycle);
        Check(PrintPowerClipOutlines.Prepare(new ClipOutlineApp(), cyclePage) == 1, "Native cycle not bounded");
        Console.WriteLine("PowerClip outline checks passed: " + checks + ". Native geometry adapter doubles; no customer artwork changed.");
    }

    private static ClipOutlineShape Frame(int justification)
    {
        var frame = new ClipOutlineShape { X = -20, Y = 40, Width = 300, Height = 225, PowerClip = new ClipOutlineClip() };
        frame.PowerClip.Shapes.Add(new ClipOutlineShape { Type = 5 });
        frame.Outline.Type = 1; frame.Outline.Width = 4; frame.Outline.Justification = justification;
        return frame;
    }
}

public sealed class ClipOutlineApp { public ClipOutlineRange CreateShapeRange() => new ClipOutlineRange(); }
public sealed class ClipOutlinePage { public List<ClipOutlineLayer> Layers = new List<ClipOutlineLayer> { new ClipOutlineLayer() }; }
public sealed class ClipOutlineLayer
{ public bool Visible = true, Printable = true; public List<ClipOutlineShape> Shapes = new List<ClipOutlineShape>(); }
public sealed class ClipOutlineClip { public List<ClipOutlineShape> Shapes = new List<ClipOutlineShape>(); }
public sealed class ClipOutlineColor { public bool IsSpot; }
public sealed class ClipOutlineTransparency { public int Type; }
public sealed class ClipOutlineEffects { public int Count; }
public sealed class ClipOutlineShape
{
    private static int next;
    public int StaticID { get; } = ++next;
    public int Type = 3;
    public bool Visible = true;
    public double X, Y, Width = 50, Height = 30;
    public string Failure;
    public ClipOutlineStroke Outline;
    public ClipOutlineClip PowerClip;
    public ClipOutlineTransparency Transparency = new ClipOutlineTransparency();
    public ClipOutlineEffects Effects = new ClipOutlineEffects();
    public List<ClipOutlineShape> Shapes = new List<ClipOutlineShape>(), Parent;
    public ClipOutlineShape() { Outline = new ClipOutlineStroke(this); }
    public void GetBoundingBox(out double x, out double y, out double w, out double h, bool outline)
    {
        double extra = outline && Outline.Type != 0 && Outline.Justification == 2 ? Outline.Width : 0;
        x = X - extra; y = Y - extra; w = Width + 2 * extra; h = Height + 2 * extra;
    }
}
public sealed class ClipOutlineStroke
{
    private readonly ClipOutlineShape owner;
    public int Type, Justification, Conversions;
    public double Width;
    public bool BehindFill;
    public ClipOutlineColor Color = new ClipOutlineColor();
    public ClipOutlineStroke(ClipOutlineShape owner) { this.owner = owner; }
    public ClipOutlineShape ConvertToObject()
    {
        Conversions++;
        if (owner.Failure == "throw") throw new InvalidOperationException("Synthetic native failure");
        if (owner.Failure == "null") return null;
        if (owner.Failure == "original") return owner;
        double x, y, w, h; owner.GetBoundingBox(out x, out y, out w, out h, true);
        var ring = new ClipOutlineShape { X = x, Y = y, Width = w, Height = h };
        if (owner.Failure != "live-stroke") Type = 0;
        if (owner.Failure == "lost-clip") owner.PowerClip = null;
        if (owner.Failure == "lost-child") owner.PowerClip.Shapes.Clear();
        if (owner.Failure == "shift") owner.X += 1;
        if (owner.Failure == "scale") ring.Width += 1;
        if (owner.Parent != null) owner.Parent.Insert(owner.Parent.IndexOf(owner) + (BehindFill ? 0 : 1), ring);
        return ring;
    }
}
public sealed class ClipOutlineRange
{
    private readonly List<ClipOutlineShape> items = new List<ClipOutlineShape>();
    public void Add(ClipOutlineShape shape) => items.Add(shape);
    public void GetBoundingBox(out double x, out double y, out double w, out double h, bool outline)
    {
        var bounds = items.Select(s => { double a,b,c,d;s.GetBoundingBox(out a,out b,out c,out d,outline);return new[]{a,b,c,d}; }).ToArray();
        x = bounds.Min(b => b[0]); y = bounds.Min(b => b[1]);
        w = bounds.Max(b => b[0] + b[2]) - x; h = bounds.Max(b => b[1] + b[3]) - y;
    }
}
