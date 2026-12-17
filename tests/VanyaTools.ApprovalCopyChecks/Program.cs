using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VanyaTools.Native;

namespace VanyaTools.Native
{
    internal static class AiSelectionCapture
    {
        internal static string Capture(int width, int pixels, bool restore, bool refresh)
            => throw new InvalidOperationException("No Corel access in this test");
    }

    internal static class Log
    {
        internal static void Error(string message, Exception error) => throw new Exception(message, error);
    }
}

internal static class Program
{
    private static int checks;
    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
        checks++;
    }

    [STAThread]
    public static void Main()
    {
        string path = Path.Combine(Path.GetTempPath(), "vanya-approval-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            ApprovalCopyTool Open() => new ApprovalCopyTool((s, failed) => { if (failed) throw new Exception(s); }, path);
            Check(Open().IncludeCaption.IsChecked == true && !File.Exists(path), "Defaults wrote user settings");
            File.WriteAllText(path, "{\"caption\":\"Проверьте размер\"}");
            var tool = Open();
            Check(tool.CaptionForCopy() == "Проверьте размер", "Lost legacy caption");
            var editor = (TextBox)((StackPanel)((Expander)tool.SettingsView).Content).Children[0];
            editor.Text = " ";
            Click(tool.IncludeCaption, false);
            Check(tool.CaptionForCopy() == null, "Disabled caption still required text");
            tool = Open();
            Check(tool.IncludeCaption.IsChecked == false && tool.CaptionForCopy() == null, "Preference not saved");
            Click(tool.IncludeCaption, true);
            Check(tool.CaptionForCopy() == "Проверьте размер", "Disabling erased caption");
            editor = (TextBox)((StackPanel)((Expander)tool.SettingsView).Content).Children[0];
            editor.Text = "  Согласуйте макет  ";
            Check(tool.CaptionForCopy() == "Согласуйте макет" && Open().CaptionForCopy() == "Согласуйте макет",
                "Edited caption not saved");
            editor.Clear();
            bool rejected = false;
            try { tool.CaptionForCopy(); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "Blank caption accepted while enabled");
            foreach (byte value in new byte[] { 0, 128, 255 })
            {
                Verify(683, 440, value);
                Verify(480, 960, value);
                Verify(1280, 270, value);
            }
            Console.WriteLine($"Approval checks passed: {checks}. Synthetic images, temporary settings, no Corel or clipboard.");
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static void Click(CheckBox control, bool enabled)
    {
        control.IsChecked = enabled;
        control.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
    }

    private static byte[] Pixels(BitmapSource image)
    {
        var bytes = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(bytes, image.PixelWidth * 4, 0);
        return bytes;
    }

    private static void Verify(int w, int h, byte value)
    {
        var source = Enumerable.Repeat(value, w * h * 4).ToArray();
        for (int i = 3; i < source.Length; i += 4) source[i] = 255;
        BitmapSource artwork = BitmapSource.Create(w, h, 400, 400, PixelFormats.Bgra32, null, source, w * 4);
        var plain = ApprovalImage.Render(artwork, null);
        var signed = ApprovalImage.Render(artwork, "Проверьте макет");
        Check(plain.IsFrozen && signed.IsFrozen && Pixels(artwork).SequenceEqual(source), "Source mutated or render unfrozen");
        Check(plain.PixelWidth == w && plain.PixelHeight == h, "Unwanted caption padding");
        Check(signed.PixelHeight > h && signed.PixelWidth == Math.Max(1200, w), "Footer missing");
        var a = Pixels(plain);
        var b = Pixels(signed);
        int left = (signed.PixelWidth - w) / 2;
        int[] marked = new int[4];
        int unchanged = 0, red = 0, differences = 0;
        for (int y = 0; y < signed.PixelHeight; y++)
        for (int x = 0; x < signed.PixelWidth; x++)
        {
            int p = (y * signed.PixelWidth + x) * 4;
            if (y >= h)
            {
                // Allow small WPF antialiasing rounding on the red glyphs.
                if (b[p + 2] < 250) throw new Exception($"Stripes crossed into footer at {x},{y} ({w}x{h}) BGR {b[p]}/{b[p+1]}/{b[p+2]}");
                if (b[p] < 200) red++;
            }
            else if (x < left || x >= left + w)
            {
                if (b[p] < 254) throw new Exception("Stripes crossed into margins");
            }
            else
            {
                int i = (y * w + x - left) * 4;
                differences += Math.Abs(a[i] - b[p]);
                if (Math.Abs(a[i] - value) > 8) marked[(y >= h/2 ? 2 : 0) + (x-left >= w/2 ? 1 : 0)]++;
                if (a[i] == value) unchanged++;
            }
        }
        Check(differences < w*h/10, "Caption shifted watermark");
        Check(red > 100 && marked.All(n => n > 100), "Missing footer or watermark on tone " + value);
        Check(unchanged > w*h/3, "Watermark obscures too much artwork");
    }
}
