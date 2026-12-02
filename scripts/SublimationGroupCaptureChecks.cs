using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Only synthetic geometry belongs in this fixture. Customer examples stay outside source control.
public sealed class SublimationGroupCaptureChecks
{
    private Assembly assembly;
    private Type pointType, fragmentType, captureType, pieceType, templateType, markType;
    private int checks;
    private string root;
    private object New(Type type) { return Activator.CreateInstance(type, true); }
    private object Get(object obj, string field) { return obj.GetType().GetField(field).GetValue(obj); }
    private void Set(object obj, string field, object value) { obj.GetType().GetField(field).SetValue(obj, value); }
    private IList Items(object obj, string field) { return (IList)Get(obj, field); }
    private object Call(object obj, string method, params object[] args) { return obj.GetType().GetMethod(method).Invoke(obj, args); }
    private void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
    private void Near(double a, double b, double tolerance) { Check(Math.Abs(a - b) <= tolerance, "Expected " + b + ", got " + a); }
    private void Reject(Action work, string message) { bool rejected = false; try { work(); } catch (TargetInvocationException) { rejected = true; } Check(rejected, message); }
    private object Point(double x, double y) { return Activator.CreateInstance(pointType, new object[] { x, y }); }
    private IList List(Type type) { return (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type)); }
    private IList Points(params double[] xy) { var list = List(pointType); for (int i = 0; i < xy.Length; i += 2) list.Add(Point(xy[i], xy[i + 1])); return list; }
    private Rect Bounds(object points) { return ((Geometry)pieceType.GetMethod("GeometryFor").Invoke(null, new[] { points })).Bounds; }

    public static void Run(Assembly assembly, string root)
    {
        var t = new SublimationGroupCaptureChecks(); t.assembly = assembly; t.root = root;
        t.pointType = assembly.GetType("VanyaTools.Native.SublimationPoint", true);
        t.fragmentType = assembly.GetType("VanyaTools.Native.SublimationPatternFragment", true);
        t.captureType = assembly.GetType("VanyaTools.Native.SublimationPatternCapture", true);
        t.pieceType = assembly.GetType("VanyaTools.Native.SublimationPatternPiece", true);
        t.templateType = assembly.GetType("VanyaTools.Native.SublimationTemplate", true);
        t.markType = assembly.GetType("VanyaTools.Native.SublimationNotchMark", true);
        t.Topology(); t.NotchesAndTransforms(); t.Budgets(); t.CaptureAndOutput(); t.Preview();
        Console.WriteLine("Sublimation group capture: " + t.checks + " checks passed; synthetic fixtures only.");
    }

    private void Fragment(IList fragments, bool closed, params double[] xy)
    {
        object fragment = New(fragmentType); Set(fragment, "Closed", closed); Set(fragment, "Points", Points(xy));
        Set(fragment, "Source", "synthetic-" + fragments.Count); fragments.Add(fragment);
    }
    private void Rectangle(IList fragments, double x, double y, double w, double h)
    {
        Fragment(fragments, false, x, y, x + w, y); Fragment(fragments, false, x + w, y + h, x + w, y);
        Fragment(fragments, false, x + w, y + h, x, y + h); Fragment(fragments, false, x, y, x, y + h);
    }
    private IList Fixture()
    {
        var fragments = List(fragmentType); Rectangle(fragments, 0, 0, 100, 140); Rectangle(fragments, 7, 7, 86, 113);
        Fragment(fragments, false, 0, 0, -40, -40); // dangling construction guide
        Fragment(fragments, false, 40, 40, 40.8, 40); // sub-mm dash
        Fragment(fragments, true, 50, 50, 50.5, 50, 50.5, 50.5, 50, 50.5); // tiny control square
        Fragment(fragments, false, 0, 35, 3, 35); Fragment(fragments, false, 7, 35, 10, 35);
        Fragment(fragments, false, 0, 35, 3, 35); // duplicate source stroke, retained in provenance
        Fragment(fragments, false, 100, 80, 93, 80); Fragment(fragments, false, 93, 80, 86, 80); // 7-mm ticks
        return fragments;
    }
    private object Assemble(IList fragments, bool requireStitch)
    { return captureType.GetMethod("Assemble").Invoke(null, new object[] { fragments, requireStitch }); }
    private object Piece(object captured, string id)
    {
        object piece = New(pieceType); Set(piece, "Id", id); Set(piece, "Source", Get(captured, "Cut"));
        Set(piece, "SourceStitch", Get(captured, "Stitch")); Set(piece, "SourceNotches", Get(captured, "Notches"));
        Call(piece, "Rebuild"); return piece;
    }
    private object RectanglePiece(double width, double height)
    {
        object piece = New(pieceType); Set(piece, "Id", "front");
        Set(piece, "Source", Points(0, 0, width, 0, width, height, 0, height)); Call(piece, "Rebuild"); return piece;
    }
    private void Topology()
    {
        object captured = Assemble(Fixture(), true);
        Near(Bounds(Get(captured, "Cut")).Width, 100, .001); Near(Bounds(Get(captured, "Stitch")).Height, 113, .001);
        Check(Items(captured, "Notches").Count == 4, "3/7-mm ticks were not captured/deduplicated separately from guides");
        Check(Items(captured, "Notches").Cast<object>().Any(n => Items(n, "Sources").Count == 2), "Duplicate notch provenance was lost");
        Near((double)Get(captured, "MaximumJoinGap"), 0, .001);
        var disjoint = List(fragmentType); Rectangle(disjoint, 0, 0, 100, 100); Rectangle(disjoint, 130, 0, 100, 100);
        Reject(() => Assemble(disjoint, false), "Two external pieces were accepted");
        var branched = List(fragmentType); Rectangle(branched, 0, 0, 100, 100); Fragment(branched, false, 0, 0, 100, 100);
        Reject(() => Assemble(branched, false), "Ambiguous branched perimeter was accepted");
        var gap = List(fragmentType); Fragment(gap, false, 0, 0, 100, 0); Fragment(gap, false, 100, 0, 100, 100);
        Fragment(gap, false, 100, 100, 0, 100); Fragment(gap, false, 0, 100, 0, .3);
        Reject(() => Assemble(gap, false), "A gap over 0.25 mm was silently closed");
        Set(Items(gap[3], "Points")[1], "Y", .2); captured = Assemble(gap, false);
        Near((double)Get(captured, "MaximumJoinGap"), .2, .0001);
        var onlyCut = List(fragmentType); Rectangle(onlyCut, 0, 0, 100, 140);
        Reject(() => Assemble(onlyCut, true), "Explicit stitch mode accepted a missing inner contour");
    }
    private void NotchesAndTransforms()
    {
        object piece = Piece(Assemble(Fixture(), true), "front");
        Rect cut = Bounds(Get(piece, "Cut")), stitch = Bounds(Get(piece, "Stitch"));
        Near(stitch.Left - cut.Left, 7, .001); Near(cut.Bottom - stitch.Bottom, 20, .001);
        Check(Items(piece, "Notches").Count == 2, "Cut/stitch marks were not paired into physical locations");
        Check((double)Call(piece, "MaximumAllowance") >= 20, "Nonuniform hem allowance was truncated to scalar 7 mm");
        var notch = Items(piece, "Notches")[0]; string label = (string)Get(notch, "Label");
        object basePoint = Get(notch, "StitchBase");
        Check(Call(piece, "NotchNear", new Point((double)Get(basePoint, "X"), (double)Get(basePoint, "Y")), 1.0) != null, "Notch snapping missed anchor");
        Check(Call(piece, "NotchNear", new Point(-100, -100), 1.0) == null, "Notch snapping exceeded radius");
        Set(piece, "QuarterTurns", 1); Set(piece, "Mirror", true); Call(piece, "Rebuild");
        Near(Bounds(Get(piece, "Cut")).Width, 140, .001); Near(Bounds(Get(piece, "Stitch")).Width, 113, .001);
        Check(Items(piece, "Notches").Cast<object>().Any(n => (string)Get(n, "Label") == label), "Rotation/mirror changed stable notch labels");
        object model = New(templateType); Items(model, "Pieces").Add(piece); Call(model, "Validate", false);
        string json = (string)Call(model, "ToJson"); object reloaded = templateType.GetMethod("FromJson").Invoke(null, new object[] { json });
        Check((string)Call(reloaded, "ToJson") == json, "Explicit stitch/notch metadata changed on JSON round-trip");
        object bad = New(markType); Set(bad, "Boundary", "cut"); Set(bad, "Base", Point(0, 0)); Set(bad, "Tip", Point(Double.NaN, 0));
        Items(piece, "SourceNotches").Add(bad); Reject(() => Call(piece, "Rebuild"), "Nonfinite notch geometry was accepted");
    }
    private void Budgets()
    {
        object piece = RectanglePiece(650, 850); Near((int)Get(piece, "Width"), 710, 1); Near((int)Get(piece, "Height"), 910, 1);
        object model = New(templateType); Items(model, "Pieces").Add(piece); Call(model, "Validate", false);
        checks++; // Regression: 90-MP technical canvas around a 77-MP cut contour is valid.
        Reject(() => RectanglePiece(800, 800), "Cut contour above 80 MP was accepted");
        Set(piece, "Width", 1000); Set(piece, "Height", 1000);
        Reject(() => Call(model, "Validate", false), "Loaded canvas above 100 MP was accepted");
        Set(piece, "Width", 850); Set(piece, "Height", 840); Set(piece, "Cut", Points(30, 30, 830, 30, 830, 830, 30, 830));
        Reject(() => Call(model, "Validate", false), "Loaded cut bounds above 80 MP were accepted");
    }
    private void CaptureAndOutput()
    {
        var app = new GroupCaptureMockCorel();
        assembly.GetType("VanyaTools.Native.CorelApp").GetMethod("SetHostApplication").Invoke(null, new object[] { app });
        object captured = captureType.GetMethod("CaptureDetailed").Invoke(null, new object[] { true });
        Near(Bounds(Get(captured, "Cut")).Width, 100, .01); Near(Bounds(Get(captured, "Stitch")).Height, 113, .01);
        Check(app.ActiveDocument.Unit == 7 && app.Selected.Shapes.Count == 3 && !app.ActiveDocument.Dirty, "Read-only group capture changed source document");
        Check(Items(captured, "Notches").Count == 2, "Nested group notch strokes were lost");
        var outputApp = new TemplateMockCorel();
        assembly.GetType("VanyaTools.Native.CorelApp").GetMethod("SetHostApplication").Invoke(null, new object[] { outputApp });
        Type panelType = assembly.GetType("VanyaTools.Native.SublimationSetOutput+Panel", true);
        object panel = New(panelType); Set(panel, "Name", "Synthetic"); Set(panel, "Path", Path.Combine(root, "reference.png"));
        Set(panel, "Width", 160); Set(panel, "Height", 200); Set(panel, "Pattern", Piece(captured, "front"));
        var panels = Array.CreateInstance(panelType, 4); for (int i = 0; i < 4; i++) panels.SetValue(panel, i);
        assembly.GetType("VanyaTools.Native.SublimationSetOutput", true).GetMethod("OpenInCorel").Invoke(null, new object[] { panels });
        Check(!outputApp.ActiveDocument.Guides.Printable && outputApp.ActiveDocument.Art.Printable, "Notch guide layer can print");
        Check(outputApp.ActiveDocument.Art.Shapes.Count == 4, "Notch marks leaked onto printable art layer");
        Check(outputApp.ActiveDocument.Guides.Shapes.Count == 16, "Expected cut, stitch and two independent notch strokes per panel");
        Check(outputApp.ActiveDocument.Guides.Shapes.Count(s => s.Name.StartsWith("Надсечка")) == 8, "Exported notch labels were lost");
        Check(outputApp.ActiveDocument.Guides.Shapes.Where(s => s.Name.StartsWith("Надсечка")).All(s => !s.Curve.SubPaths[0].Closed), "Notch strokes were closed on export");
    }
    private void Preview()
    {
        object model = New(templateType); Items(model, "Pieces").Add(Piece(Assemble(Fixture(), true), "front"));
        Type editor = assembly.GetType("VanyaTools.Native.SublimationTemplateEditor", true);
        var window = (Window)Activator.CreateInstance(editor, new object[] { model, null });
        var content = (FrameworkElement)window.Content; content.Measure(new Size(820, 740)); content.Arrange(new Rect(0, 0, 820, 740)); content.UpdateLayout();
        var mode = (ComboBox)editor.GetField("_contour", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        Check(mode.SelectedIndex == 2, "Explicit stitch group did not restore its capture mode");
        var bitmap = new RenderTargetBitmap(820, 740, 96, 96, PixelFormats.Pbgra32); bitmap.Render(content);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(root, "group-notch-editor.png"))) png.Save(stream);
        window.Close();
    }
}

public sealed class GroupCaptureMockCorel
{
    public GroupCaptureMockDocument ActiveDocument = new GroupCaptureMockDocument();
    public GroupCaptureMockShape Selected = new GroupCaptureMockShape { Type = 7 };
    public GroupCaptureMockRange ActiveSelectionRange;
    public GroupCaptureMockCorel()
    {
        AddRectangle(Selected, 0, 0, 100, 140); AddRectangle(Selected, 7, 7, 86, 113);
        var nested = new GroupCaptureMockShape { Type = 7 }; Selected.Shapes.Add(nested);
        AddPath(nested, false, 0, 35, 3, 35); AddPath(nested, false, 7, 35, 10, 35);
        ActiveSelectionRange = new GroupCaptureMockRange { Shapes = new List<GroupCaptureMockShape> { Selected } };
    }
    private void AddRectangle(GroupCaptureMockShape parent, double x, double y, double w, double h)
    { AddPath(parent, true, x, y, x + w, y, x + w, y + h, x, y + h); }
    private void AddPath(GroupCaptureMockShape parent, bool closed, params double[] xy)
    {
        var shape = new GroupCaptureMockShape { Type = 3 }; parent.Shapes.Add(shape);
        var path = new GroupCaptureMockPath { Closed = closed }; shape.Curve.SubPaths.Add(path);
        for (int i = 0; i < xy.Length; i += 2) path.Points.Add(new Point(xy[i], -xy[i + 1]));
    }
}
public sealed class GroupCaptureMockDocument { public int Unit = 7; public bool Dirty; }
public sealed class GroupCaptureMockRange { public List<GroupCaptureMockShape> Shapes; public int Count { get { return Shapes.Count; } } }
public sealed class GroupCaptureMockShape { public int Type; public int StaticID = 123; public List<GroupCaptureMockShape> Shapes = new List<GroupCaptureMockShape>(); public GroupCaptureMockCurve Curve = new GroupCaptureMockCurve(); }
public sealed class GroupCaptureMockCurve { public List<GroupCaptureMockPath> SubPaths = new List<GroupCaptureMockPath>(); }
public sealed class GroupCaptureMockPath
{
    public bool Closed; public List<Point> Points = new List<Point>();
    public List<TemplateMockSegment> Segments { get { return Enumerable.Range(0, Closed ? Points.Count : Points.Count - 1).Select(i => new TemplateMockSegment(Points[i], Points[(i + 1) % Points.Count])).ToList(); } }
}
