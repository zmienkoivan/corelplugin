using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using VanyaTools.FilmPdf;
using VanyaTools.Native;

internal static class Checks
{
    private static int _checks;
    private const string Paint = "0 0 0 1 k 10 10 20 20 re f\n";
    private const string Fonts = "/Font << /F1 5 0 R >>";
    private const string Live = "BT /F1 12 Tf 10 10 Td (Hello) Tj ET\n";
    private static void Check(bool value, string message) { _checks++; if (!value) throw new Exception(message); }
    private static int Helper(params string[] args)
    {
        var stderr = Console.Error;
        try
        {
            Console.SetError(new StringWriter());
            return (int)typeof(VanyaTools.FilmPdf.Program).GetMethod("Main", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { args });
        }
        finally { Console.SetError(stderr); }
    }
    private static string Stream(string content, string dictionary = "")
        => "<< " + dictionary + " /Length " + Encoding.ASCII.GetByteCount(content) + " >>\nstream\n" + content + "\nendstream";
    private static string Form(string content, string resources = Fonts)
        => Stream(content, "/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << " + resources + " >>");
    private static string Pdf(string root, string name, string content = Paint, string resources = Fonts,
        string annotation = "", params string[] extras)
    {
        var objects = new List<string> {
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 283.464566929 141.732283465] /Resources << " + resources +
                " >> /Contents 4 0 R " + annotation + " >>", Stream(content),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>" };
        objects.AddRange(extras);
        string path = Path.Combine(root, name + ".pdf");
        using (var output = File.Create(path))
        {
            Action<string> write = text => { byte[] bytes = Encoding.ASCII.GetBytes(text); output.Write(bytes, 0, bytes.Length); };
            write("%PDF-1.7\n"); var offsets = new List<long>();
            for (int i = 0; i < objects.Count; i++) { offsets.Add(output.Position); write((i + 1) + " 0 obj\n" + objects[i] + "\nendobj\n"); }
            long xref = output.Position; write("xref\n0 " + (objects.Count + 1) + "\n0000000000 65535 f \n");
            foreach (long offset in offsets) write(offset.ToString("0000000000", CultureInfo.InvariantCulture) + " 00000 n \n");
            write("trailer\n<< /Size " + (objects.Count + 1) + " /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
        }
        return path;
    }
    private static void Accept(string path, string context)
    {
        byte[] original = File.ReadAllBytes(path);
        using (var document = PdfReader.Open(path, PdfDocumentOpenMode.Import)) PdfTextCurvesGuard.Check(document);
        Check(Helper("--require-curves", path) == 0, "Standalone guard rejected " + context);
        Check(original.SequenceEqual(File.ReadAllBytes(path)), "Guard rewrote " + context);
    }
    private static void Reject(string path, string context)
    {
        byte[] original = File.ReadAllBytes(path); bool rejected = false;
        try { using (var document = PdfReader.Open(path, PdfDocumentOpenMode.Import)) PdfTextCurvesGuard.Check(document); }
        catch (PdfTextNotOutlinedException) { rejected = true; }
        Check(rejected && Helper("--require-curves", path) == 3, "Guard accepted " + context);
        Check(original.SequenceEqual(File.ReadAllBytes(path)), "Rejected input was changed: " + context);
    }
    private static string Icc(string root)
    {
        var data = new byte[152]; data[3] = 152; data[8] = 4;
        foreach (var item in new[] { Tuple.Create(12, "mntr"), Tuple.Create(16, "RGB "), Tuple.Create(20, "XYZ "), Tuple.Create(36, "acsp"), Tuple.Create(132, "desc"), Tuple.Create(144, "text") })
            Buffer.BlockCopy(Encoding.ASCII.GetBytes(item.Item2), 0, data, item.Item1, 4);
        data[131] = 1; data[139] = 144; data[143] = 8;
        string path = Path.Combine(root, "synthetic.icc"); File.WriteAllBytes(path, data); return path;
    }
    private static void MainSettings()
    {
        var settings = new GoodSettings(); PrintPdfText.RequireCurves(settings);
        Check(settings.TextAsCurves, "Publisher did not enable curves from disabled settings");
        bool failed = false;
        try { PrintPdfText.RequireCurves(new IgnoredSettings()); } catch (InvalidOperationException) { failed = true; }
        Check(failed, "Publisher accepted ignored TextAsCurves setter");
        failed = false;
        try { PrintPdfText.RequireCurves(new UnreadableSettings()); } catch (InvalidOperationException) { failed = true; }
        Check(failed, "Publisher accepted unreadable TextAsCurves value");
    }
    private static PdfItem Value(PdfItem item) => item is PdfReference reference ? reference.Value : item;
    private static void SpotOutput(string root, string profile)
    {
        const string resources = "/ColorSpace << /W [/Separation /WHITE /DeviceRGB 6 0 R] /C [/Separation /CLEAR /DeviceRGB 7 0 R] /Both [/DeviceN [/WHITE /CLEAR] /DeviceRGB 8 0 R] >> /ExtGState << /GS << /Type /ExtGState /op true /OP true /OPM 1 >> >>";
        const string content = "q 0 1 0 rg 10 10 20 20 re f /GS gs /W cs 1 scn 10.1 10.1 19.8 19.8 re f /C cs 1 scn 9.9 9.9 20.2 20.2 re f Q\n";
        string input = Pdf(root, "spot-plates", content, resources, "",
            "<< /FunctionType 2 /Domain [0 1] /C0 [1 1 1] /C1 [1 1 1] /N 1 >>",
            "<< /FunctionType 2 /Domain [0 1] /C0 [1 1 1] /C1 [0.4 1 1] /N 1 >>",
            Stream("{ pop 1 exch dup }", "/FunctionType 4 /Domain [0 1 0 1] /Range [0 1 0 1 0 1]"));
        string originalOperators;
        using (var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify))
            originalOperators = Encoding.ASCII.GetString(document.Pages[0].Contents.CreateSingleContent().Stream.UnfilteredValue);
        foreach (string mode in new[] { "preserve", "remove", "assign" })
        {
            string output = Path.Combine(root, "spots-" + mode + ".pdf");
            Check(Helper(input, output, "100", "50", mode, profile, "--plates", "WHITE,CLEAR") == 0, "Spot PDF rejected by " + mode);
            using (var document = PdfReader.Open(output, PdfDocumentOpenMode.Modify))
            {
                var page = document.Pages[0];
                var spaces = (PdfDictionary)Value(page.Resources.Elements["/ColorSpace"]);
                foreach (var ink in new[] { Tuple.Create("/W", "/WHITE"), Tuple.Create("/C", "/CLEAR") })
                {
                    var color = (PdfArray)Value(spaces.Elements[ink.Item1]);
                    Check(((PdfName)Value(color.Elements[0])).Value == "/Separation" && ((PdfName)Value(color.Elements[1])).Value == ink.Item2, "Spot name lost by " + mode);
                    var tint = (PdfDictionary)Value(color.Elements[3]);
                    Check(tint.Elements.GetInteger("/FunctionType") == 2 && tint.Elements.GetInteger("/N") == 1, "Spot tint transform changed by " + mode);
                }
                var deviceN = (PdfArray)Value(spaces.Elements["/Both"]);
                var names = (PdfArray)Value(deviceN.Elements[1]);
                Check(((PdfName)Value(deviceN.Elements[0])).Value == "/DeviceN" && names.Elements.Cast<PdfItem>().Select(v => ((PdfName)Value(v)).Value).SequenceEqual(new[] { "/WHITE", "/CLEAR" }), "DeviceN names lost by " + mode);
                var states = (PdfDictionary)Value(page.Resources.Elements["/ExtGState"]);
                var state = (PdfDictionary)Value(states.Elements["/GS"]);
                Check(state.Elements.GetBoolean("/op") && state.Elements.GetBoolean("/OP") && state.Elements.GetInteger("/OPM") == 1, "Spot overprint lost by " + mode);
                Check(Encoding.ASCII.GetString(page.Contents.CreateSingleContent().Stream.UnfilteredValue) == originalOperators, "Plate painting operators changed by " + mode);
            }
        }
    }
    private static void MixedProfiles(string root)
    {
        const string image = "/Type /XObject /Subtype /Image /Width 2 /Height 2 /BitsPerComponent 8 ";
        const string resources = "/XObject << /Red 6 0 R /Dark 7 0 R /Panel 12 0 R >> " +
            "/ColorSpace << /DefaultRGB [/ICCBased 8 0 R] /DefaultCMYK [/ICCBased 9 0 R] " +
            "/W [/Separation /WHITE [/ICCBased 9 0 R] 10 0 R] >> " +
            "/ExtGState << /Ink << /op true >> /Knock << /OP true /op false >> >>";
        const string white = "/W cs 0.8 scn 10 10 20 20 re f";
        const string paint = "q /Red Do /Dark Do /Panel Do Q /Ink gs q /Knock gs Q " + white + "\n";
        string Make(string name, string content) => Pdf(root, name, content, resources, "",
            Stream("abcdefghijkl", image + "/ColorSpace [/ICCBased 8 0 R] /SMask 11 0 R"),
            Stream("0123456789ABCDEF", image + "/ColorSpace [/ICCBased 9 0 R]"),
            Stream("rgb-source", "/N 3"), Stream("cmyk-source", "/N 4"),
            "<< /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [1 0 0 0] /N 1 >>",
            Stream("mask", image + "/ColorSpace /DeviceGray"),
            Form("/G cs 0.5 scn 0 0 10 10 re f\n", "/ColorSpace << /G [/ICCBased 13 0 R] >>"),
            Stream("gray-source", "/N 1"));
        string input = Make("collage", paint);
        byte[] before = File.ReadAllBytes(input);
        Check(Helper(input, "-", "100", "50", "verify", "-", "--plates", "WHITE") == 0 &&
            before.SequenceEqual(File.ReadAllBytes(input)), "Verify rejected or changed a valid plate");
        Check(Helper(input, "-", "100", "50", "verify", "-", "--plates", "WHITE,CLEAR") != 0, "Absent plate accepted");
        string Cut(string op) => Pdf(root, "cut", "/K CS 1 SCN 1 1 2 2 re " + op + "\n",
            "/ColorSpace << /K [/Separation /CutContour /DeviceCMYK 6 0 R] >>", "",
            "<< /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 1 0 0] /N 1 >>");
        Check(Helper(Cut("s"), "-", "100", "50", "verify", "-", "--plates", "CUT") == 0, "CUT stroke rejected");
        Check(Helper(Cut("f"), "-", "100", "50", "verify", "-", "--plates", "CUT") != 0, "Missing CUT stroke accepted");
        foreach (var bad in new[] { Paint, "/Knock gs " + white, "/Ink gs " + white.Replace("0.8", "0"), "q /Ink gs Q " + white })
            Check(Helper(Make("unused", bad), "-", "100", "50", "verify", "-", "--plates", "WHITE") != 0,
                "Unused, knocked-out or zero-tint WHITE accepted");
        foreach (bool remove in new[] { false, true })
        {
            string path = Path.Combine(root, "mixed-" + remove + ".pdf");
            Check(Helper(input, path, "100", "50", remove ? "remove" : "preserve", "-", "--zip-images", "--plates", "WHITE") == 0,
                "Mixed print failed");
            using (var doc = PdfReader.Open(path, PdfDocumentOpenMode.Modify))
            {
                var page = doc.Pages[0];
                var images = (PdfDictionary)Value(page.Resources.Elements["/XObject"]);
                var rgb = (PdfDictionary)Value(images.Elements["/Red"]);
                var cmyk = (PdfDictionary)Value(images.Elements["/Dark"]);
                var form = (PdfDictionary)Value(images.Elements["/Panel"]);
                var nested = (PdfDictionary)Value(((PdfDictionary)Value(form.Elements["/Resources"])).Elements["/ColorSpace"]);
                var spaces = (PdfDictionary)Value(page.Resources.Elements["/ColorSpace"]);
                void Space(PdfItem item, string model)
                {
                    if (remove) Check((Value(item) as PdfName)?.Value == "/Device" + model, "Missing device space " + model);
                    else
                    {
                        var cs = (PdfArray)Value(item);
                        var profile = (PdfDictionary)Value(cs.Elements[1]);
                        Check(cs.Elements.GetName(0) == "/ICCBased" && Encoding.ASCII.GetString(profile.Stream.UnfilteredValue) ==
                            model.ToLowerInvariant() + "-source", "Profile replaced for " + model);
                    }
                }
                Space(rgb.Elements["/ColorSpace"], "RGB");
                Space(cmyk.Elements["/ColorSpace"], "CMYK");
                Space(nested.Elements["/G"], "Gray");
                Space(((PdfArray)Value(spaces.Elements["/W"])).Elements[2], "CMYK");
                Check(spaces.Elements.ContainsKey("/DefaultRGB") == !remove && spaces.Elements.ContainsKey("/DefaultCMYK") == !remove,
                    "Incorrect default ICC handling");
                Check(rgb.Elements.GetName("/Filter") == "/FlateDecode" &&
                    Encoding.ASCII.GetString(rgb.Stream.UnfilteredValue) == "abcdefghijkl" &&
                    Encoding.ASCII.GetString(cmyk.Stream.UnfilteredValue) == "0123456789ABCDEF" &&
                    Encoding.ASCII.GetString(((PdfDictionary)Value(rgb.Elements["/SMask"])).Stream.UnfilteredValue) == "mask",
                    "Compression changed pixels or alpha");
                Check(Encoding.ASCII.GetString(page.Contents.CreateSingleContent().Stream.UnfilteredValue).Trim() == paint.Trim(),
                    "ICC handling changed graphics operators");
            }
        }
    }

    private static void RasterSpotOutput(string root, string profile)
    {
        const string image = "/Type /XObject /Subtype /Image /Width 2 /Height 2 /BitsPerComponent 8 ";
        const string resources = "/ColorSpace << /W [/Separation /WHITE /DeviceRGB 6 0 R] >> /ExtGState << /Ink << /op true /OPM 1 >> >> /XObject << /Im10 7 0 R /Im11 8 0 R >>";
        const string spot = "/Ink gs /W cs 0.8 scn 10 10 5 5 re f";
        const string samples = "abcdefghijkl";
        string input = Pdf(root, "spot-raster", "q\n10 0 0 10 0 0 cm\n/Im10 Do\nQ\n" + spot + "\n", resources, "",
            "<< /FunctionType 2 /Domain [0 1] /C0 [1 1 1] /C1 [0 1 0] /N 1 >>",
            Stream(samples, image + "/ColorSpace /DeviceRGB /SMask 8 0 R"),
            Stream("MASK", image + "/ColorSpace /DeviceGray"));
        byte[] bytes = File.ReadAllBytes(input);
        int index = Encoding.ASCII.GetString(bytes).IndexOf("MASK", StringComparison.Ordinal);
        Array.Copy(new byte[]{255, 0, 127, 128}, 0, bytes, index, 4);
        File.WriteAllBytes(input, bytes);
        foreach (string mode in new[] { "preserve", "remove", "assign" })
        {
            string path = Path.Combine(root, "clip-" + mode + ".pdf");
            Check(Helper(input, path, "100", "50", mode, profile, "--clip-raster", "WHITE") == 0, "Raster clipping failed in " + mode);
            using (var doc = PdfReader.Open(path, PdfDocumentOpenMode.Modify))
            {
                var page = doc.Pages[0];
                var images = (PdfDictionary)Value(page.Resources.Elements["/XObject"]);
                var rgb = (PdfDictionary)Value(images.Elements["/Im10"]);
                Check(images.Elements.Count == 1 && !rgb.Elements.ContainsKey("/SMask") &&
                    Encoding.ASCII.GetString(rgb.Stream.UnfilteredValue) == samples, "Color samples changed or soft mask left behind");
                string content = Encoding.ASCII.GetString(page.Contents.CreateSingleContent().Stream.UnfilteredValue);
                Check(content.Contains("0 1 1 1 re\n1 0 1 1 re\nW n\n2 0 0 2 0 0 cm\n/Im10 Do\nQ") &&
                    content.Contains(spot), "Mask orientation, threshold, spot tint or graphics state changed");
                var states = (PdfDictionary)Value(page.Resources.Elements["/ExtGState"]);
                var state = (PdfDictionary)Value(states.Elements["/Ink"]);
                Check(state.Elements.GetBoolean("/op") && state.Elements.GetInteger("/OPM") == 1, "Overprint lost");
            }
        }
        Check(PdfRasterClip.Clip(new byte[]{128,255,255,128}, 2, 2).Contains("0 0 2 2 re\nW n"), "Identical spans not merged");
        string missing = Path.Combine(root, "missing-clear.pdf");
        Check(Helper(input, missing, "100", "50", "preserve", "-", "--clip-raster", "WHITE,CLEAR") != 0 &&
            !File.Exists(missing), "Missing CLEAR was ignored");
        Check(PdfRasterClip.HasSoftArea(Enumerable.Repeat((byte)64, 30).Concat(new byte[] { 255, 0, 0, 0, 0 }).ToArray(), 5, 7),
            "Lost a soft shadow next to an opaque object");
        for (int i = 0; i < 4; i++) bytes[index+i] = (byte)(56+i);
        File.WriteAllBytes(input, bytes);
        string soft = Path.Combine(root, "soft.pdf");
        Check(Helper(input, soft, "100", "50", "remove", "-", "--clip-raster", "WHITE", "--plates", "WHITE") == 0,
            "Fully translucent image failed");
        using (var doc = PdfReader.Open(soft, PdfDocumentOpenMode.Modify))
        {
            var images = (PdfDictionary)Value(doc.Pages[0].Resources.Elements["/XObject"]);
            var rgb = (PdfDictionary)Value(images.Elements["/Im10"]);
            Check(((PdfDictionary)Value(rgb.Elements["/SMask"])).Stream.UnfilteredValue.SequenceEqual(new byte[] {56,57,58,59}),
                "Tint or gradient clipped");
        }
        Array.Clear(bytes, index, 4);
        File.WriteAllBytes(input, bytes);
        string empty = Path.Combine(root, "empty-clip.pdf");
        Check(Helper(input, empty, "100", "50", "preserve", "-", "--clip-raster", "WHITE") != 0 && !File.Exists(empty), "Empty color mask accepted");
    }
    private static int Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "Vanya-PdfTextChecks-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            MainSettings();
            string clean = Pdf(root, "curves"); Accept(clean, "outlined paths with unused font resource");
            Accept(Pdf(root, "empty-text", Paint + "BT /F1 12 Tf () Tj [12 -7] TJ ET\n"), "empty text operators");
            string live = Pdf(root, "live", Live); Reject(live, "ordinary live text");
            Reject(Pdf(root, "array", "BT /F1 12 Tf [(H) -20 (i)] TJ ET\n"), "text array");
            Reject(Pdf(root, "single-quote", "BT /F1 12 Tf (Hello) ' ET\n"), "single-quote text operator");
            Reject(Pdf(root, "double-quote", "BT /F1 12 Tf 1 2 (Hello) \" ET\n"), "double-quote text operator");
            Reject(Pdf(root, "hidden", Paint + "BT /F1 12 Tf 3 Tr (hidden) Tj ET\n"), "invisible text behind painted path");
            Reject(Pdf(root, "text-clip", Paint + "BT /F1 12 Tf 7 Tr (clip) Tj ET\n"), "text clipping");
            Reject(Pdf(root, "form", "/Fm Do\n", "/XObject << /Fm 6 0 R >>", "", Form(Live)), "nested Form");
            Reject(Pdf(root, "deep-form", "/Fm Do\n", "/XObject << /Fm 6 0 R >>", "",
                Form("/Child Do\n", "/XObject << /Child 7 0 R >>"), Form(Live)), "nested Form resources");
            Reject(Pdf(root, "pattern", Paint, "/Pattern << /Pat 6 0 R >>", "",
                Stream(Live, "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 100 100] /XStep 100 /YStep 100 /Resources << " + Fonts + " >>")), "tiling pattern");
            Reject(Pdf(root, "soft-mask", Paint, "/ExtGState << /GS 6 0 R >>", "",
                "<< /Type /ExtGState /SMask << /S /Luminosity /G 7 0 R >> >>", Form(Live)), "soft-mask Form");
            Reject(Pdf(root, "annotation", Paint, Fonts, "/Annots [6 0 R]",
                "<< /Type /Annot /Subtype /Stamp /Rect [0 0 50 50] /P 3 0 R /AP << /N 7 0 R >> >>", Form(Live)), "annotation appearance");
            Accept(Pdf(root, "outlined-form", "/Fm Do\n", "/XObject << /Fm 6 0 R >>", "", Form(Paint)), "outlined Form");
            Accept(Pdf(root, "cycle", Paint, "/XObject << /Fm 6 0 R >>", "", Form(Paint, "/XObject << /Self 6 0 R >>")), "cyclic resource graph");
            Accept(Pdf(root, "image", "/Im Do\n", "/XObject << /Im 6 0 R >>", "",
                Stream("TjX", "/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8")), "RGB image with text-like sample bytes");
            string profile = Icc(root);
            SpotOutput(root, profile);
            RasterSpotOutput(root, profile);
            MixedProfiles(root);
            foreach (string mode in new[] { "preserve", "remove", "assign", "film" })
            {
                string output = Path.Combine(root, mode + "-ready.pdf");
                string[] args = mode == "film" ? new[] { clean, output, "100", "50" } : new[] { clean, output, "100", "50", mode, profile };
                Check(Helper(args) == 0 && File.Exists(output), "Outlined PDF rejected by " + mode);
                Accept(output, mode + " output");
                if (mode == "preserve") Check(File.ReadAllBytes(clean).SequenceEqual(File.ReadAllBytes(output)), "ICC preserve changed PDF bytes");
                string blocked = Path.Combine(root, mode + "-blocked.pdf"); args[0] = live; args[1] = blocked;
                Check(Helper(args) == 3 && !File.Exists(blocked), "Live text delivered by " + mode);
            }
            Console.WriteLine("Print PDF text checks passed: " + _checks + ". Real synthetic PDFs, native setting doubles; no Corel or customer files."); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
public sealed class GoodSettings { public bool TextAsCurves { get; set; } }
public sealed class IgnoredSettings { public bool TextAsCurves { get => false; set { } } }
public sealed class UnreadableSettings { public bool TextAsCurves { get => throw new InvalidOperationException("Synthetic read error"); set { } } }
