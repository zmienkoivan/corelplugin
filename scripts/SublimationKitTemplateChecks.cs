using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

public sealed class SublimationKitTemplateChecks
{
    private Assembly assembly;
    private Type modelType, pieceType, pointType, seamType, sideType, pathType, matcherType, tabType;
    private string root, reference, lastError;
    private int checks, requests, imports;
    private bool interrupt = true;
    private object template, received;
    private static readonly string[] Ids = { "front", "back", "right-sleeve", "left-sleeve" };
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private object New(Type type) { return Activator.CreateInstance(type, true); }
    private object Get(object obj, string name) { return obj.GetType().GetField(name).GetValue(obj); }
    private void Set(object obj, string name, object value) { obj.GetType().GetField(name).SetValue(obj, value); }
    private object Call(object obj, string name, params object[] args) { return obj.GetType().GetMethod(name).Invoke(obj, args); }
    private IList Items(object obj, string field) { return (IList)Get(obj, field); }
    private void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }
    private void Near(double a, double b, double tolerance) { Check(Math.Abs(a - b) <= tolerance, "Expected " + b + ", got " + a); }
    private void Reject(Action work, string message) { bool failed = false; try { work(); } catch (TargetInvocationException) { failed = true; } Check(failed, message); }

    public static void Run(Assembly assembly, string root)
    {
        var t = new SublimationKitTemplateChecks(); t.assembly = assembly; t.root = root;
        Func<string, Type> type = name => assembly.GetType("VanyaTools.Native." + name, true);
        t.modelType = type("SublimationTemplate"); t.pieceType = type("SublimationPatternPiece"); t.pointType = type("SublimationPoint");
        t.seamType = type("SublimationSeam"); t.sideType = type("SublimationSeamSide"); t.pathType = type("SublimationSeamPath");
        t.matcherType = type("SublimationSeamMatcher"); t.tabType = type("SublimationKitTab");
        t.template = t.Template(); t.GeometryAndStore(); t.Match(); t.CurvedSeams(); t.CaptureAndOutput(); t.Pipeline(); t.Preview();
        Console.WriteLine("Sublimation templates: " + t.checks + " checks passed; no network or CorelDRAW required.");
    }

    private object Piece(string id)
    {
        object p = New(pieceType); Set(p, "Id", id);
        foreach (var xy in new[] { new[] { 0.0, 0.0 }, new[] { 40.0, 0.0 }, new[] { 40.0, 60.0 }, new[] { 0.0, 60.0 } })
            Items(p, "Source").Add(Activator.CreateInstance(pointType, new object[] { xy[0], xy[1] }));
        Call(p, "Rebuild"); return p;
    }
    private double Nearest(object piece, double x, double y)
    { return (double)pathType.GetMethod("Nearest").Invoke(null, new object[] { Get(piece, "Stitch"), new Point(x, y) }); }
    private object Side(object piece, double x)
    {
        object s = New(sideType); Set(s, "Part", Get(piece, "Id"));
        Set(s, "Start", Nearest(piece, x, 37)); Set(s, "End", Nearest(piece, x, 83));
        double span = ((double)Get(s, "End") - (double)Get(s, "Start") + 1) % 1;
        Set(s, "Forward", span < 0.5); return s;
    }
    private object Seam(string name, object a, object b) { object s = New(seamType); Set(s, "Name", name); Set(s, "A", a); Set(s, "B", b); return s; }
    private object Template()
    {
        object t = New(modelType); Set(t, "Name", "Проверка лекал"); Set(t, "MatchBand", 6.0);
        var pieces = Ids.Select(Piece).ToArray(); foreach (object p in pieces) Items(t, "Pieces").Add(p);
        Items(t, "Seams").Add(Seam("Бок", Side(pieces[0], 63), Side(pieces[1], 37)));
        Items(t, "Seams").Add(Seam("Правый рукав", Side(pieces[1], 63), Side(pieces[2], 37)));
        Items(t, "Seams").Add(Seam("Левый рукав", Side(pieces[0], 37), Side(pieces[3], 37)));
        Call(t, "Validate", true); return t;
    }
    private object Clone(object t) { return modelType.GetMethod("FromJson").Invoke(null, new[] { Call(t, "ToJson") }); }

    private void GeometryAndStore()
    {
        object piece = Items(template, "Pieces")[0];
        Rect cut = Bounds(Get(piece, "Cut")), stitch = Bounds(Get(piece, "Stitch"));
        Near(cut.Width, 40, 0.1); Near(cut.Height, 60, 0.1); Near(stitch.Width, 26, 0.1); Near(stitch.Height, 46, 0.1);
        object expanded = Piece("front"); Set(expanded, "SourceIsStitch", true); Call(expanded, "Rebuild");
        Near(Bounds(Get(expanded, "Stitch")).Width, 40, 0.1); Near(Bounds(Get(expanded, "Cut")).Width, 54, 0.1);
        Set(expanded, "QuarterTurns", 1); Set(expanded, "Mirror", true); Call(expanded, "Rebuild");
        Near(Bounds(Get(expanded, "Stitch")).Width, 60, 0.1); Near(Bounds(Get(expanded, "Stitch")).Height, 40, 0.1);
        Set(expanded, "Allowance", 30.0); Set(expanded, "SourceIsStitch", false);
        Reject(() => Call(expanded, "Rebuild"), "Allowance that destroys a piece was accepted");
        object bad = Clone(template); Set(bad, "Schema", 9); Reject(() => Call(bad, "Validate", true), "Unknown template version accepted");
        bad = Clone(template); object seam = Items(bad, "Seams")[0]; Set(Get(seam, "B"), "End", Nearest(Items(bad, "Pieces")[1], 37, 57));
        Reject(() => Call(bad, "Validate", true), "Unequal seam lengths silently stretched");
        bad = Clone(template); Items(bad, "Seams").Add(Items(bad, "Seams")[0]);
        Reject(() => Call(bad, "Validate", true), "Receiving seam assigned twice");
        bad = Clone(template); Items(bad, "Seams").Add(Seam("Цикл", Side(Items(bad, "Pieces")[2], 63), Side(Items(bad, "Pieces")[0], 37)));
        Reject(() => Call(bad, "Validate", true), "Cyclic master/receiver relationships accepted");
        var store = assembly.GetType("VanyaTools.Native.SublimationTemplateStore", true);
        string folder = Path.Combine(root, "template-store"); store.GetMethod("Save").Invoke(null, new[] { template, folder });
        var loaded = (IList)store.GetMethod("List").Invoke(null, new object[] { folder });
        Check(loaded.Count == 1, "Template did not round-trip");
        Check((string)Call(loaded[0], "ToJson") == (string)Call(template, "ToJson"), "Geometry or seam mapping changed on reload");
        File.WriteAllText(Path.Combine(folder, "broken.json"), "{}");
        loaded = (IList)store.GetMethod("List").Invoke(null, new object[] { folder });
        Check(loaded.Count == 1, "Broken template blocked valid templates");
        matcherType.GetMethod("Guide").Invoke(null, new object[] { piece, Path.Combine(root, "pattern-guide.png") });
        Check(Read(Path.Combine(root, "pattern-guide.png")).PixelWidth <= 900, "Pattern guide exceeds input limit");
    }

    private Rect Bounds(object points)
    {
        return ((Geometry)pieceType.GetMethod("GeometryFor").Invoke(null, new[] { points })).Bounds;
    }
    private Dictionary<string, string> Raw()
    {
        var result = new Dictionary<string, string>();
        for (int i = 0; i < Ids.Length; i++)
        {
            object piece = Items(template, "Pieces")[i]; int mmW = (int)Get(piece, "Width"), mmH = (int)Get(piece, "Height");
            int width = (int)Math.Round(mmW * 300.0 / 25.4), height = (int)Math.Round(mmH * 300.0 / 25.4);
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
            {
                int k = (y * width + x) * 4;
                if (i == 0)
                {
                    double phase = ((y + 0.5) / height * mmH + (x + 0.5) / width * mmW * 0.7) / 5;
                    bool line = phase - Math.Floor(phase) < 0.28;
                    pixels[k] = line ? (byte)40 : (byte)190; pixels[k + 1] = line ? (byte)230 : (byte)80; pixels[k + 2] = line ? (byte)255 : (byte)20;
                }
                else { pixels[k] = 15; pixels[k + 1] = 20; pixels[k + 2] = 220; }
                pixels[k + 3] = 255;
            }
            string path = Path.Combine(root, "raw-" + Ids[i] + ".png");
            Save(BitmapSource.Create(width, height, 300, 300, PixelFormats.Bgra32, null, pixels, width * 4), path); result[Ids[i]] = path;
        }
        return result;
    }
    private void Match()
    {
        var raw = Raw(); string directory = Path.Combine(root, "matched");
        var signing = matcherType.GetMethod("Signature", BindingFlags.NonPublic | BindingFlags.Static);
        string beforeSignature = (string)signing.Invoke(null, new object[] { template, raw });
        string beforeJson = (string)Call(template, "ToJson");
        string secondJson = (string)Call(template, "ToJson");
        File.WriteAllText(Path.Combine(root, "sign-json-1.json"), beforeJson); File.WriteAllText(Path.Combine(root, "sign-json-2.json"), secondJson);
        Check(beforeJson == secondJson, "Template serialization is not deterministic");
        Check(beforeSignature == (string)signing.Invoke(null, new object[] { template, raw }), "Signature is not deterministic");
        object result = matcherType.GetMethod("Match").Invoke(null, new object[] { template, raw, directory, CancellationToken.None });
        Check(beforeJson == (string)Call(template, "ToJson"), "Matcher mutated template");
        Check(beforeSignature == (string)signing.Invoke(null, new object[] { template, raw }), "Matcher mutated source images");
        var panels = (Dictionary<string, string>)Get(result, "Panels");
        Check(panels.Count == 4 && panels.Values.All(File.Exists), "Missing matched print panels");
        foreach (string id in Ids)
        {
            var bitmap = Read(panels[id]); Near(bitmap.DpiX, 300, 0.1);
            byte[] alpha = Pixel(bitmap, 1, 1); Check(alpha[3] == 0, "Outside of cut piece was not transparent");
        }
        byte[] before = At(raw["back"], 37.5, 58), after = At(panels["back"], 37.5, 58), donor = At(raw["front"], 63.5, 58);
        Check(Enumerable.Range(0, 3).Sum(c => Math.Abs(before[c] - donor[c])) > 150, "Fixture has no seam mismatch");
        Check(Enumerable.Range(0, 3).All(c => Math.Abs(after[c] - donor[c]) < 12), "Seam strip does not continue donor artwork");
        Check(At(panels["back"], 50, 58).Take(3).SequenceEqual(At(raw["back"], 50, 58).Take(3)), "Artwork changed away from seam band");
        Check(At(panels["back"], 28, 58)[3] > 250 && At(panels["back"], 25, 58)[3] == 0, "Print bleed not measured from cut edge");
        Check(File.Exists((string)Get(result, "ProofPath")) && File.Exists((string)Get(result, "ReportPath")), "No seam inspection output");
        DateTime stamp = File.GetLastWriteTimeUtc(Path.Combine(directory, "matched-complete.txt"));
        string signature = File.ReadAllText(Path.Combine(directory, "matched-complete.txt"));
        object copy = Clone(template);
        File.WriteAllText(Path.Combine(root, "template-before.json"), (string)Call(template, "ToJson"));
        File.WriteAllText(Path.Combine(root, "template-clone.json"), (string)Call(copy, "ToJson"));
        Check((string)Call(template, "ToJson") == (string)Call(copy, "ToJson"), "Template clone changed serialized geometry after matching");
        matcherType.GetMethod("Match").Invoke(null, new object[] { copy, raw, directory, CancellationToken.None });
        Check(File.GetLastWriteTimeUtc(Path.Combine(directory, "matched-complete.txt")) == stamp, "Completed matching was repeated on import retry: " + signature + " / " + File.ReadAllText(Path.Combine(directory, "matched-complete.txt")));
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel(); Reject(() => matcherType.GetMethod("Match").Invoke(null, new object[] { template, raw, Path.Combine(root, "cancelled"), cancellation.Token }), "Matching ignored cancellation");
        }
        Check(!File.Exists(Path.Combine(root, "cancelled", "matched-complete.txt")), "Cancelled matching marked ready");
    }

    private void CaptureAndOutput()
    {
        var corel = new TemplateMockCorel();
        assembly.GetType("VanyaTools.Native.CorelApp").GetMethod("SetHostApplication").Invoke(null, new object[] { corel });
        var capture = assembly.GetType("VanyaTools.Native.SublimationPatternCapture").GetMethod("Capture");
        var points = (IList)capture.Invoke(null, null);
        Check(points.Count > 10 && corel.ActiveDocument.Unit == 7, "Capture did not restore document units");
        Check(corel.ActiveDocument.Art.Shapes.Count == 0, "Capture modified original artwork");
        corel.Selected.Type = 5; Reject(() => capture.Invoke(null, null), "Bitmap accepted as vector pattern"); corel.Selected.Type = 3;
        corel.Selected.Curve.SubPaths[0].Closed = false; Reject(() => capture.Invoke(null, null), "Open pattern accepted");
        Check(corel.ActiveDocument.Unit == 7, "Capture failure changed document units"); corel.Selected.Curve.SubPaths[0].Closed = true;
        Type panelType = assembly.GetType("VanyaTools.Native.SublimationSetOutput+Panel");
        Array panels = Array.CreateInstance(panelType, 4);
        for (int i = 0; i < 4; i++)
        {
            object panel = New(panelType), piece = Items(template, "Pieces")[i];
            Set(panel, "Path", Path.Combine(root, "matched", "print-" + Ids[i] + "-300dpi.png"));
            Set(panel, "Name", Ids[i]); Set(panel, "Width", Get(piece, "Width")); Set(panel, "Height", Get(piece, "Height")); Set(panel, "Pattern", piece); panels.SetValue(panel, i);
        }
        assembly.GetType("VanyaTools.Native.SublimationSetOutput").GetMethod("OpenInCorel").Invoke(null, new object[] { panels });
        Check(corel.ActiveDocument.Art.Shapes.Count == 4 && corel.ActiveDocument.Guides.Shapes.Count == 8, "Missing prints or pattern contours");
        Check(!corel.ActiveDocument.Guides.Printable && corel.ActiveDocument.Art.Printable, "Pattern guides can accidentally print");
        var first = corel.ActiveDocument.Guides.Shapes[0].Curve.SubPaths[0].Points[0];
        Check(first.X >= 45 && first.Y > 0, "Pattern guide was not placed relative to artwork");
    }

    private object Arc(string id, double start, double end)
    {
        object side = New(sideType); Set(side, "Part", id); Set(side, "Start", start); Set(side, "End", end); Set(side, "Forward", true); return side;
    }
    private void CurvedSeams()
    {
        object curved = New(modelType); Set(curved, "Name", "Криволинейные швы"); Set(curved, "MatchBand", 6.0);
        var files = new Dictionary<string, string>();
        foreach (string id in Ids)
        {
            object piece = New(pieceType); Set(piece, "Id", id); Set(piece, "SourceIsStitch", true); Set(piece, "Allowance", 3.0);
            for (int i = 0; i < 96; i++)
            {
                double angle = 2 * Math.PI * i / 96;
                Items(piece, "Source").Add(Activator.CreateInstance(pointType, new object[] { 18 * Math.Cos(angle), 24 * Math.Sin(angle) }));
            }
            Call(piece, "Rebuild"); Items(curved, "Pieces").Add(piece);
            int width = (int)Math.Round((int)Get(piece, "Width") * 300.0 / 25.4), height = (int)Math.Round((int)Get(piece, "Height") * 300.0 / 25.4);
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
            {
                int k = (y * width + x) * 4;
                pixels[k] = (byte)(id == "front" ? 60 + x * 140 / width : 15);
                pixels[k + 1] = (byte)(id == "front" ? 50 + y * 140 / height : 20); pixels[k + 2] = 180; pixels[k + 3] = 255;
            }
            string path = Path.Combine(root, "curved-" + id + ".png");
            Save(BitmapSource.Create(width, height, 300, 300, PixelFormats.Bgra32, null, pixels, width * 4), path); files[id] = path;
        }
        Items(curved, "Seams").Add(Seam("Дуга 1", Arc("front", 0.05, 0.30), Arc("back", 0.55, 0.80)));
        Items(curved, "Seams").Add(Seam("Дуга 2", Arc("back", 0.05, 0.30), Arc("right-sleeve", 0.55, 0.80)));
        Items(curved, "Seams").Add(Seam("Дуга 3", Arc("front", 0.30, 0.55), Arc("left-sleeve", 0.80, 0.05)));
        Call(curved, "Validate", true);
        object result = matcherType.GetMethod("Match").Invoke(null, new object[] { curved, files, Path.Combine(root, "curved-match"), CancellationToken.None });
        string report = File.ReadAllText((string)Get(result, "ReportPath"));
        Check(report.Contains("Дуга 1") && report.Contains("Дуга 3"), "Curved seams did not produce inspection strips");
        var output = (Dictionary<string, string>)Get(result, "Panels");
        object a = Items(curved, "Pieces")[0], b = Items(curved, "Pieces")[1], seam = Items(curved, "Seams")[0];
        foreach (double u in new[] { 0.15, 0.4, 0.65, 0.85 })
        {
            object aSample = Sample(a, Get(seam, "A"), u), bSample = Sample(b, Get(seam, "B"), u);
            Point ap = (Point)aSample.GetType().GetField("Position").GetValue(aSample), bp = (Point)bSample.GetType().GetField("Position").GetValue(bSample);
            Vector an = (Vector)aSample.GetType().GetField("Inward").GetValue(aSample), bn = (Vector)bSample.GetType().GetField("Inward").GetValue(bSample);
            byte[] expected = At(files["front"], ap.X - an.X, ap.Y - an.Y), actual = At(output["back"], bp.X + bn.X, bp.Y + bn.Y);
            Check(Enumerable.Range(0, 3).All(c => Math.Abs(expected[c] - actual[c]) < 8), "Curved seam lost orientation or normal direction");
        }
    }
    private object Sample(object piece, object side, double u)
    {
        double t = (double)pathType.GetMethod("Fraction").Invoke(null, new object[] { side, u });
        return pathType.GetMethod("At").Invoke(null, new object[] { Get(piece, "Stitch"), t });
    }

    private object Tab()
    {
        var ctor = tabType.GetConstructors(Private).Single(c => c.GetParameters().Length == 6);
        var importSet = Delegate.CreateDelegate(ctor.GetParameters()[5].ParameterType, this, GetType().GetMethod("ImportSet"));
        return ctor.Invoke(new object[] { new Func<string, string, string>((p, n) => ""),
            new Action<string, bool>((message, error) => { if (error) lastError = message; }), new Func<string>(() => reference), new Func<string>(() => "offline-key"),
            new Func<string, string, Dictionary<string, object>, string, CancellationToken, Task>(Predict), importSet });
    }
    private object Field(object tab, string name) { return tabType.GetField(name, Private).GetValue(tab); }
    private void Execute(object tab, string name)
    {
        var task = (Task)tabType.GetMethod(name, Private).Invoke(tab, null);
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame(); task.ContinueWith(_ => Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);
        }
        task.GetAwaiter().GetResult();
    }
    private void Pipeline()
    {
        reference = Path.Combine(root, "reference.png");
        object tab = Tab();
        ((ComboBox)Field(tab, "_part")).SelectedIndex = 0;
        SublimationKitChecks.SelectAnalysis((ComboBox)Field(tab, "_analysisModel"), SublimationKitChecks.Gpt);
        ((IList)Field(tab, "_templates")).Add(template); var choice = (ComboBox)Field(tab, "_template"); choice.Items.Add("Проверка лекал"); choice.SelectedIndex = choice.Items.Count - 1;
        ((CheckBox)Field(tab, "_upscale")).IsChecked = false;
        Execute(tab, "Start");
        string directory = (string)Field(tab, "_setDirectory");
        Check(File.Exists(Path.Combine(directory, "template.json")), "Job has no frozen template snapshot");
        Check(File.Exists(Path.Combine(directory, "front", "panel-300dpi.png")), "First template panel lost on interruption: " + lastError);
        Set(template, "Name", "Шаблон изменён после запуска");
        object restored = Tab();
        foreach (object job in (IEnumerable)Field(restored, "_set"))
            SublimationKitChecks.CheckSavedModel(job, SublimationKitChecks.Gpt);
        Check((string)Get(Field(restored, "_setTemplate"), "Name") == "Проверка лекал", "Resumed job picked edited template instead of snapshot");
        Execute(restored, "Resume");
        Check(imports == 1 && received != null, "Template pipeline failed: " + lastError);
        Check(File.Exists(Path.Combine(directory, "seam-proof.png")), "Template pipeline skipped seam matching");
        Check(requests == 6, "Successful paid generation repeated after restart: " + requests);
        Check(((Button)Field(restored, "_proof")).Visibility == Visibility.Visible, "No seam proof button after completion");
        object finished = Tab(); Check(Field(finished, "_setTemplate") == null && Field(finished, "_set") == null, "Completed template job restored again");
    }
    public void ImportSet(object panels)
    {
        foreach (object panel in (IEnumerable)panels)
        {
            Check(Get(panel, "Pattern") != null, "Template contour not passed to Corel output");
            Check(((string)Get(panel, "Path")).Contains("print-"), "Unmatched rectangle passed to Corel output");
        }
        imports++; received = panels;
    }
    private Task Predict(string model, string key, Dictionary<string, object> input, string output, CancellationToken cancellation)
    {
        requests++;
        if (output.EndsWith("set-analysis.txt"))
        {
            Check(model == SublimationKitChecks.Gpt, "Template set ignored selected analyser");
            SublimationKitChecks.CheckAnalysisRequest(model, input, 4096, "left-sleeve");
            var data = new { parts = Ids.Select((id, i) => new { id, box = new[] { (i % 2) * 256, (i / 2) * 256, (i % 2 + 1) * 256, (i / 2 + 1) * 256 }, description = "Фактическое описание узора " + id }).ToArray() };
            File.WriteAllText(output, new JavaScriptSerializer().Serialize(data)); return Task.FromResult(true);
        }
        if (interrupt && output.Contains("back")) { interrupt = false; throw new OperationCanceledException("Fixture interruption"); }
        string[] references = (string[])input["input_images"];
        Check(references.Length == 3, "Generator did not receive pattern guide and full mockup");
        string encoded = references[0]; File.WriteAllBytes(output, Convert.FromBase64String(encoded.Substring(encoded.IndexOf(',') + 1)));
        return Task.FromResult(true);
    }
    private void Preview()
    {
        Type editorType = assembly.GetType("VanyaTools.Native.SublimationTemplateEditor");
        var window = (Window)Activator.CreateInstance(editorType, new object[] { template, null });
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(820, 740)); content.Arrange(new Rect(0, 0, 820, 740)); content.UpdateLayout();
        Render(content, Path.Combine(root, "template-editor.png"), 820, 740);
        var tabs = (TabControl)((DockPanel)content).Children[2]; tabs.SelectedIndex = 1; content.UpdateLayout();
        Render(content, Path.Combine(root, "template-seams.png"), 820, 740); window.Close();
        var internalTemplate = editorType.GetField("_template", Private).GetValue(window);
        var allowance = (TextBox)editorType.GetField("_allowance", Private).GetValue(window); allowance.Text = "5";
        editorType.GetMethod("Apply", Private).Invoke(window, new object[] { false });
        Check(Items(internalTemplate, "Seams").Count == 1, "Changed allowance did not invalidate attached seam arcs");
        Check(Items(template, "Seams").Count == 3, "Editing window mutated saved template without saving");
    }
    private static void Render(FrameworkElement element, string path, int width, int height)
    { var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(element); Save(bitmap, path); }
    private static BitmapSource Read(string path)
    { using (var stream = File.OpenRead(path)) return BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0]; }
    private static byte[] Pixel(BitmapSource bitmap, int x, int y)
    { var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0); var pixel = new byte[4]; converted.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0); return pixel; }
    private static byte[] At(string path, double x, double y)
    { var bitmap = Read(path); return Pixel(bitmap, (int)Math.Round(x * 300 / 25.4 - 0.5), (int)Math.Round(y * 300 / 25.4 - 0.5)); }
    private static void Save(BitmapSource bitmap, string path)
    { var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using (var stream = File.Create(path)) encoder.Save(stream); }
}

public sealed class TemplateMockCorel
{
    public TemplateMockDocument ActiveDocument;
    public TemplateMockShape ActiveShape, Selected;
    public TemplateMockRange ActiveSelectionRange;
    public TemplateMockCorel()
    {
        ActiveDocument = new TemplateMockDocument(this); ActiveDocument.Unit = 7;
        Selected = new TemplateMockShape { Type = 3, Curve = new TemplateMockCurve() };
        var path = Selected.Curve.CreateSubPath(10, 20); path.AppendLineSegment(50, 20); path.AppendLineSegment(50, -40); path.AppendLineSegment(10, -40); path.Closed = true;
        ActiveSelectionRange = new TemplateMockRange { Shapes = new List<TemplateMockShape> { Selected } };
    }
    public object CreateStructImportOptions() { return new object(); }
    public TemplateMockDocument CreateDocument() { ActiveDocument = new TemplateMockDocument(this); return ActiveDocument; }
    public TemplateMockWindow ActiveWindow { get { return new TemplateMockWindow(); } }
}
public sealed class TemplateMockRange { public List<TemplateMockShape> Shapes; public int Count { get { return Shapes.Count; } } }
public sealed class TemplateMockWindow { public void Refresh() { } }
public sealed class TemplateMockDocument
{
    public int Unit; public bool Dirty, Closed;
    public TemplateMockLayer ActiveLayer, Art, Guides; public TemplateMockPage ActivePage;
    public TemplateMockDocument(TemplateMockCorel app) { ActiveLayer = Art = new TemplateMockLayer(app); ActivePage = new TemplateMockPage(this, app); }
    public TemplateMockCurve CreateCurve() { return new TemplateMockCurve(); }
    public void Close() { Closed = true; }
}
public sealed class TemplateMockPage
{
    private readonly TemplateMockDocument doc; private readonly TemplateMockCorel app;
    public TemplateMockPage(TemplateMockDocument doc, TemplateMockCorel app) { this.doc = doc; this.app = app; }
    public void SetSize(double width, double height) { }
    public TemplateMockLayer CreateLayer(string name) { doc.Guides = new TemplateMockLayer(app); doc.ActiveLayer = doc.Guides; return doc.Guides; }
}
public sealed class TemplateMockLayer
{
    private readonly TemplateMockCorel app; public bool Printable = true; public List<TemplateMockShape> Shapes = new List<TemplateMockShape>();
    public TemplateMockLayer(TemplateMockCorel app) { this.app = app; }
    public TemplateMockFilter ImportEx(BStrWrapper path, int format, object options) { return new TemplateMockFilter(this, app); }
    public TemplateMockShape CreateCurve(TemplateMockCurve curve) { var shape = new TemplateMockShape { Type = 3, Curve = curve }; Shapes.Add(shape); app.ActiveShape = shape; return shape; }
}
public sealed class TemplateMockFilter
{
    private readonly TemplateMockLayer layer; private readonly TemplateMockCorel app;
    public TemplateMockFilter(TemplateMockLayer layer, TemplateMockCorel app) { this.layer = layer; this.app = app; }
    public void Finish() { var shape = new TemplateMockShape(); layer.Shapes.Add(shape); app.ActiveShape = shape; }
}
public sealed class TemplateMockShape
{
    public int Type = 5; public string Name; public double LeftX, TopY; public TemplateMockCurve Curve;
    public TemplateMockFill Fill = new TemplateMockFill(); public TemplateMockOutline Outline = new TemplateMockOutline();
    public void Move(double x, double y) { LeftX += x; TopY += y; } public void SetSize(double w, double h) { }
}
public sealed class TemplateMockFill { public void ApplyNoFill() { } }
public sealed class TemplateMockOutline { public double Width; public TemplateMockColor Color = new TemplateMockColor(); }
public sealed class TemplateMockColor { public void RGBAssign(int r, int g, int b) { } }
public sealed class TemplateMockCurve
{
    public List<TemplateMockSubPath> SubPaths = new List<TemplateMockSubPath>();
    public TemplateMockSubPath CreateSubPath(double x, double y) { var p = new TemplateMockSubPath(); p.Points.Add(new Point(x, y)); SubPaths.Add(p); return p; }
}
public sealed class TemplateMockSubPath
{
    public bool Closed; public List<Point> Points = new List<Point>(); public void AppendLineSegment(double x, double y) { Points.Add(new Point(x, y)); }
    public List<TemplateMockSegment> Segments { get { return Enumerable.Range(0, Points.Count).Select(i => new TemplateMockSegment(Points[i], Points[(i + 1) % Points.Count])).ToList(); } }
}
public sealed class TemplateMockSegment
{
    private readonly Point a, b; public double Length { get { return (b - a).Length; } }
    public TemplateMockSegment(Point a, Point b) { this.a = a; this.b = b; }
    public void GetPointPositionAt(ref double x, ref double y, double t, int mode) { Point p = a + (b - a) * t; x = p.X; y = p.Y; }
}
