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

public sealed class SublimationKitChecks
{
    private Type tabType, analysisType, outputType;
    private string fixture, token = "offline-test-token";
    private bool missingBack = true, cancelTile = true, rejectImage;
    private int checks, captures, imported, importAttempts, analysisCalls;
    private string lastError;
    private readonly Dictionary<string, int> calls = new Dictionary<string, int>();
    private object importedPanels;
    private static readonly BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Run(Assembly assembly, string root)
    {
        Console.WriteLine("Sublimation test folder: " + root);
        var test = new SublimationKitChecks();
        test.tabType = assembly.GetType("VanyaTools.Native.SublimationKitTab", true);
        test.analysisType = assembly.GetType("VanyaTools.Native.SublimationReferenceAnalysis", true);
        test.outputType = assembly.GetType("VanyaTools.Native.SublimationSetOutput", true);
        test.fixture = Path.Combine(root, "reference.png");
        test.Fixture();
        test.Pipeline();
        test.AnalysisValidation();
        test.ImportPlacement(assembly);
        test.TerminalRejection(assembly);
        test.Preview(root);
        Console.WriteLine("Sublimation: " + test.checks + " checks passed; no network or CorelDRAW required.");
        Console.WriteLine("Fixtures and generated panels: " + root);
    }

    private object Field(object target, string name) { return tabType.GetField(name, Instance).GetValue(target); }
    private TextBox Text(object target, string name) { return (TextBox)Field(target, name); }
    private void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }
    private void Near(double a, double b) { Check(Math.Abs(a - b) < 0.02, "Expected " + b + ", got " + a); }
    private void Status(string message, bool error) { if (error) lastError = message; }
    private string Capture() { captures++; return fixture; }

    private object Tab()
    {
        var ctor = tabType.GetConstructors(Instance).Single(c => c.GetParameters().Length == 6);
        var importSet = Delegate.CreateDelegate(ctor.GetParameters()[5].ParameterType, this, GetType().GetMethod("ImportSet"));
        return ctor.Invoke(new object[] {
            new Func<string, string, string>((path, name) => { throw new Exception("Unexpected single-panel import"); }),
            new Action<string, bool>(Status), new Func<string>(Capture), new Func<string>(() => token),
            new Func<string, string, Dictionary<string, object>, string, CancellationToken, Task>(Predict), importSet });
    }

    private void Invoke(object tab, string method)
    {
        var task = (Task)tabType.GetMethod(method, Instance).Invoke(tab, null);
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() => frame.Continue = false)),
                TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);
        }
        task.GetAwaiter().GetResult();
    }

    private void Pipeline()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        object first = Tab();
        Check(((ComboBox)Field(first, "_part")).SelectedIndex == 0, "Set must be the default mode");
        Check(Convert.ToString(((Button)Field(first, "_run")).Content).Contains("комплект"), "No set button");
        Text(first, "_width").Text = "50"; Text(first, "_height").Text = "60";
        Text(first, "_sleeveWidth").Text = "-1"; Text(first, "_sleeveHeight").Text = "50";
        Invoke(first, "Start");
        Check(captures == 0 && calls.Count == 0, "Invalid sleeve size reached capture or API");
        Text(first, "_sleeveWidth").Text = "70";
        Invoke(first, "Start");
        string logPath = (string)tabType.Assembly.GetType("VanyaTools.Native.Log").GetField("LogPath", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        Check(analysisCalls == 1 && calls.Count == 1, "Missing-back check: analyses=" + analysisCalls + ", requests=" + calls.Count + ", error=" + lastError + "\n" + (File.Exists(logPath) ? File.ReadAllText(logPath) : logPath));
        Check(lastError != null && lastError.Contains("спинка"), "Missing back was not named");
        string directory = (string)Field(first, "_setDirectory");
        Check(!File.Exists(Path.Combine(directory, "set-analysis.txt")), "Invalid analysis would be reused forever");
        missingBack = false;
        Invoke(first, "Resume");
        Check(File.Exists(Path.Combine(directory, "front", "panel-300dpi.png")), "Front was not saved before cancellation");
        Check(File.Exists(Path.Combine(directory, "back", "panel-300dpi.png")), "Back was not saved before cancellation");
        Check(File.Exists(Path.Combine(directory, "right-sleeve", "upscale-1.png")), "Finished tile was lost");
        Check(!File.Exists(Path.Combine(directory, "left-sleeve", "generated.png")), "Cancellation did not stop the queue");
        Check(imported == 0, "Partial set was imported");

        // A new control simulates reopening the docker after a CorelDRAW restart.
        object restored = Tab();
        Check((string)Field(restored, "_setDirectory") == directory, "Set was not restored after restart");
        Check(Text(restored, "_width").Text == "50" && Text(restored, "_sleeveWidth").Text == "70", "Restored dimensions changed");
        Invoke(restored, "Resume");
        Check(importAttempts == 1 && imported == 0, "Import failure was not retained for retry");
        Check(!File.Exists(Path.Combine(directory, "completed.txt")), "Failed import marked completed");
        int callsBeforeImport = calls.Values.Sum();
        token = "";
        Invoke(restored, "Resume");
        Check(imported == 4 && importAttempts == 2, "Finished set was not imported on retry");
        Check(calls.Values.Sum() == callsBeforeImport, "Import retry repeated paid stages");
        Check(analysisCalls == 2, "Restart repeated successful analysis");
        foreach (var call in calls)
        {
            if (call.Key.EndsWith("set-analysis.txt")) Check(call.Value == 2, "Unexpected analysis count");
            else if (call.Key.EndsWith(Path.Combine("right-sleeve", "upscale-2.png"))) Check(call.Value == 2, "Cancelled tile was not retried");
            else Check(call.Value == 1, "Finished stage repeated: " + call.Key);
        }
        Check(File.Exists(Path.Combine(directory, "completed.txt")), "Completed set will be restored again");
        object finished = Tab();
        Check(Field(finished, "_set") == null, "Completed set restored as pending");
        var modes = (ComboBox)Field(finished, "_part");
        modes.SelectedIndex = 3;
        Check(Text(finished, "_width").Text == "450" && Text(finished, "_height").Text == "300", "Single sleeve dimensions regressed");
        Check(((StackPanel)Field(finished, "_sleeveDimensions")).Visibility == Visibility.Collapsed, "Set sizes shown for one part");
        modes.SelectedIndex = 2;
        Check(Text(finished, "_width").Text == "550" && Text(finished, "_height").Text == "750", "Single front dimensions regressed");
    }

    public void ImportSet(object raw)
    {
        importAttempts++;
        if (importAttempts == 1) throw new IOException("Simulated Corel import failure");
        importedPanels = raw;
        string[] names = { "Перед", "Спинка", "Правый рукав", "Левый рукав" };
        int index = 0;
        foreach (object panel in (IEnumerable)raw)
        {
            var type = panel.GetType();
            string path = (string)type.GetField("Path").GetValue(panel);
            Check((string)type.GetField("Name").GetValue(panel) == names[index], "Part order changed");
            BitmapSource bitmap = Read(path);
            int width = (int)type.GetField("Width").GetValue(panel), height = (int)type.GetField("Height").GetValue(panel);
            Check(bitmap.PixelWidth == (int)Math.Round(width * 300.0 / 25.4), "Wrong physical width");
            Check(bitmap.PixelHeight == (int)Math.Round(height * 300.0 / 25.4), "Wrong physical height");
            Near(bitmap.DpiX, 300); Near(bitmap.DpiY, 300);
            index++;
        }
        imported = index;
    }

    private Task Predict(string model, string key, Dictionary<string, object> input, string output, CancellationToken cancellation)
    {
        calls[output] = calls.ContainsKey(output) ? calls[output] + 1 : 1;
        if (output.EndsWith("set-analysis.txt"))
        {
            analysisCalls++; File.WriteAllText(output, Response(missingBack, false));
            return Task.FromResult(true);
        }
        if (rejectImage)
        {
            File.WriteAllText(output + ".prediction.json", "{\"status\":\"failed\",\"error\":\"E005: flagged as sensitive\"}");
            throw new InvalidOperationException("E005: flagged as sensitive");
        }
        if (cancelTile && output.EndsWith(Path.Combine("right-sleeve", "upscale-2.png")))
        {
            cancelTile = false; throw new OperationCanceledException("Simulated cancellation mid-upscale");
        }
        string data = input.ContainsKey("input_images") ? ((string[])input["input_images"])[0] : (string)input["image"];
        byte[] bytes = Convert.FromBase64String(data.Substring(data.IndexOf(',') + 1));
        File.WriteAllBytes(output, bytes);
        if (model.Contains("flux"))
        {
            BitmapSource bitmap = Read(output);
            Check(bitmap.PixelWidth == 256 && bitmap.PixelHeight == 256, "Generator received full mockup instead of a crop");
            var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            var pixel = new byte[4]; converted.CopyPixels(new Int32Rect(100, 100, 1, 1), pixel, 4, 0);
            string part = Path.GetFileName(Path.GetDirectoryName(output));
            var expected = new Dictionary<string, byte[]> { { "front", new byte[] { 0, 0, 255 } },
                { "back", new byte[] { 0, 255, 0 } }, { "right-sleeve", new byte[] { 255, 0, 0 } },
                { "left-sleeve", new byte[] { 0, 255, 255 } } }[part];
            Check(pixel.Take(3).SequenceEqual(expected), "Wrong reference crop for " + part);
        }
        return Task.FromResult(true);
    }

    private void TerminalRejection(Assembly assembly)
    {
        token = "offline-test-token"; rejectImage = true;
        object tab = Tab();
        Text(tab, "_width").Text = "50"; Text(tab, "_height").Text = "60";
        Text(tab, "_sleeveWidth").Text = "70"; Text(tab, "_sleeveHeight").Text = "50";
        Invoke(tab, "Start");
        Check(lastError != null && lastError.Contains("E005"), "Terminal provider rejection was not reported");
        string directory = (string)Field(tab, "_setDirectory");
        string metadata = Path.Combine(directory, "front", "job.json");
        var serializer = new JavaScriptSerializer();
        var details = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(metadata));
        Check(Convert.ToBoolean(details["provider_blocked"]), "Terminal rejection was not persisted");
        Check(((Button)Field(tab, "_retry")).Visibility == Visibility.Collapsed, "Terminal rejection offers a paid retry as continuation");
        int before = calls.Values.Sum(); rejectImage = false;
        Invoke(tab, "Resume"); Check(calls.Values.Sum() == before, "Resume repeated a rejected paid prediction");
        object restored = Tab(); Invoke(restored, "Resume");
        Check(calls.Values.Sum() == before, "Restart bypassed the terminal rejection flag");
        // A crash between receiving the rejection and saving job.json must also be safe.
        details["provider_blocked"] = false; File.WriteAllText(metadata, serializer.Serialize(details));
        restored = Tab(); Invoke(restored, "Resume");
        Check(calls.Values.Sum() == before, "Saved failed prediction state was ignored after restart");
        Check(((Button)Field(restored, "_retry")).Visibility == Visibility.Collapsed, "Rejected prediction state still offers continuation");
        // A manually recovered ready output may still be inserted without a token.
        var prepare = assembly.GetType("VanyaTools.Native.SublimationOutputProcessor").GetMethod("Prepare");
        foreach (object job in (IEnumerable)Field(restored, "_set"))
        {
            var type = job.GetType();
            string path = (string)type.GetProperty("FinalPath").GetValue(job, null);
            prepare.Invoke(null, new object[] { fixture, path, (int)type.GetField("Width").GetValue(job), (int)type.GetField("Height").GetValue(job), null });
        }
        token = ""; int previousImports = importAttempts; Invoke(restored, "Resume");
        Check(importAttempts == previousImports + 1 && Field(restored, "_job") == null, "Ready outputs were blocked by an old rejection flag");
        Check(calls.Values.Sum() == before, "Inserting recovered PNGs sent a paid request");
    }

    private static string Response(bool missing, bool duplicate)
    {
        var ids = new[] { "front", "back", "right-sleeve", "left-sleeve" };
        return new JavaScriptSerializer().Serialize(new { parts = ids.Select((id, i) => new {
            id, box = missing && id == "back" ? null : new int[] { duplicate ? 0 : (i % 2) * 256,
                duplicate ? 0 : (i / 2) * 256, duplicate ? 256 : (i % 2 + 1) * 256, duplicate ? 256 : (i / 2 + 1) * 256 },
            description = "Фактическое описание дизайна " + id }).ToArray() });
    }

    private void AnalysisValidation()
    {
        foreach (string response in new[] { Response(true, false), Response(false, true), "{}",
            Response(false, false).Replace("512", "513"), Response(false, false).Replace("\"back\"", "\"front\"") })
        {
            bool rejected = false;
            try { analysisType.GetMethod("Parse").Invoke(null, new object[] { response, 512, 512 }); }
            catch (TargetInvocationException) { rejected = true; }
            Check(rejected, "Invalid or ambiguous reference accepted");
        }
        object parsed = analysisType.GetMethod("Parse").Invoke(null, new object[] { "```json\n" + Response(false, false) + "\n```", 512, 512 });
        Check(((IDictionary)parsed).Count == 4, "Valid fenced JSON rejected");
    }

    private void ImportPlacement(Assembly assembly)
    {
        var corel = new SublimationMockCorel();
        assembly.GetType("VanyaTools.Native.CorelApp", true).GetMethod("SetHostApplication").Invoke(null, new object[] { corel });
        outputType.GetMethod("OpenInCorel").Invoke(null, new[] { importedPanels });
        Check(corel.Document.Shapes.Count == 4 && !corel.Document.Closed, "Full set not retained in new document");
        var shapes = corel.Document.Shapes;
        Near(shapes[0].Width, 50); Near(shapes[0].Height, 60);
        Near(shapes[2].Width, 70); Near(shapes[2].Height, 50);
        Check(shapes[1].LeftX >= shapes[0].LeftX + shapes[0].Width + 20, "Front and back overlap");
        Check(shapes[2].TopY <= shapes[0].TopY - shapes[0].Height - 20, "Sleeves overlap body row");
        Check(shapes[0].Name.Contains("Перед") && shapes[3].Name.Contains("Левый рукав"), "Object names lost");
        corel.FailAt = 3;
        bool failed = false;
        try { outputType.GetMethod("OpenInCorel").Invoke(null, new[] { importedPanels }); }
        catch (TargetInvocationException) { failed = true; }
        Check(failed && corel.Document.Closed && !corel.Document.Dirty, "Partial document was not discarded on import failure");
    }

    private void Fixture()
    {
        var pixels = new byte[512 * 512 * 4];
        byte[][] colors = { new byte[] { 0, 0, 255 }, new byte[] { 0, 255, 0 }, new byte[] { 255, 0, 0 }, new byte[] { 0, 255, 255 } };
        for (int y = 0; y < 512; y++) for (int x = 0; x < 512; x++)
        {
            int offset = (y * 512 + x) * 4;
            Array.Copy(colors[(y / 256) * 2 + x / 256], 0, pixels, offset, 3); pixels[offset + 3] = 255;
        }
        var bitmap = BitmapSource.Create(512, 512, 96, 96, PixelFormats.Bgra32, null, pixels, 512 * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(fixture)) encoder.Save(stream);
    }

    private void Preview(string root)
    {
        var tab = (UserControl)Tab();
        tab.Background = new SolidColorBrush(Color.FromRgb(236, 239, 241));
        tabType.Assembly.GetType("VanyaTools.Native.DockerTheme").GetMethod("Apply").Invoke(null, new object[] { tab });
        tab.Measure(new Size(330, 800)); tab.Arrange(new Rect(0, 0, 330, 800)); tab.UpdateLayout();
        var bitmap = new RenderTargetBitmap(330, 800, 96, 96, PixelFormats.Pbgra32); bitmap.Render(tab);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(root, "tab-preview.png"))) encoder.Save(stream);
    }

    private static BitmapSource Read(string path)
    {
        using (var stream = File.OpenRead(path))
            return BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
    }
}

public sealed class SublimationMockCorel
{
    public SublimationMockDocument Document;
    public SublimationMockShape ActiveShape;
    public int FailAt;
    public object CreateStructImportOptions() { return new object(); }
    public SublimationMockDocument CreateDocument() { Document = new SublimationMockDocument(this); return Document; }
    public SublimationMockWindow ActiveWindow { get { return new SublimationMockWindow(); } }
}
public sealed class SublimationMockWindow { public void Refresh() { } }
public sealed class SublimationMockDocument
{
    public int Unit;
    public bool Dirty = true, Closed;
    public readonly List<SublimationMockShape> Shapes = new List<SublimationMockShape>();
    public SublimationMockPage ActivePage = new SublimationMockPage();
    public SublimationMockLayer ActiveLayer;
    public SublimationMockDocument(SublimationMockCorel app) { ActiveLayer = new SublimationMockLayer(app, this); }
    public void Close() { Closed = true; }
}
public sealed class SublimationMockPage
{
    public double Width, Height;
    public void SetSize(double width, double height) { Width = width; Height = height; }
}
public sealed class SublimationMockLayer
{
    private readonly SublimationMockCorel app;
    private readonly SublimationMockDocument doc;
    public SublimationMockLayer(SublimationMockCorel app, SublimationMockDocument doc) { this.app = app; this.doc = doc; }
    public SublimationMockFilter ImportEx(BStrWrapper path, int format, object options)
    {
        if (app.FailAt == doc.Shapes.Count + 1) throw new IOException("Simulated native import failure");
        return new SublimationMockFilter(app, doc);
    }
}
public sealed class SublimationMockFilter
{
    private readonly SublimationMockCorel app;
    private readonly SublimationMockDocument doc;
    public SublimationMockFilter(SublimationMockCorel app, SublimationMockDocument doc) { this.app = app; this.doc = doc; }
    public void Finish() { var shape = new SublimationMockShape(); doc.Shapes.Add(shape); app.ActiveShape = shape; }
}
public sealed class SublimationMockShape
{
    public int Type = 5;
    public double Width, Height, LeftX = 0, TopY = 0;
    public string Name;
    public void SetSize(double width, double height) { Width = width; Height = height; }
    public void Move(double x, double y) { LeftX += x; TopY += y; }
}
