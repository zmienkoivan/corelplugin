using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace VanyaTools.Native
{
    // Bind the shared selection capture code to the instance hosting this docker.
    internal static class CorelApp
    {
        private static object host;
        internal static void SetHost(object app) { if (app != null) host = app; }
        internal static dynamic Get()
        {
            if (host != null) return host;
            int current = Process.GetCurrentProcess().Id;
            string[] ids = { "CorelDRAW.Application", "CorelDRAW.Application.27", "CorelDRAW.Application.26",
                "CorelDRAW.Application.25", "CorelDRAW.Application.24", "CorelDRAW.Application.23",
                "CorelDRAW.Application.22", "CorelDRAW.Application.21", "CorelDRAW.Application.20" };
            foreach (string id in ids)
            {
                try
                {
                    dynamic app = Marshal.GetActiveObject(id);
                    uint pid;
                    GetWindowThreadProcessId(new IntPtr(Convert.ToInt64(app.AppWindow.Handle)), out pid);
                    if (pid != current) continue;
                    host = app;
                    return host;
                }
                catch (COMException) { }
                catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
            }
            throw new InvalidOperationException("Не удалось получить выделение в этом экземпляре CorelDRAW. Откройте панель заново.");
        }
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint id);
    }

    internal static class CanvasSelection
    {
        internal static string Capture(out double widthMm)
        {
            widthMm = 0;
            dynamic app = CorelApp.Get();
            dynamic doc = app.ActiveDocument;
            if (doc == null) throw new InvalidOperationException("Откройте документ CorelDRAW.");
            dynamic shapes = app.ActiveSelectionRange;
            if (shapes == null || Convert.ToInt32(shapes.Count) == 0)
                throw new InvalidOperationException("Выделите в CorelDRAW объекты, которые хотите добавить на лекало.");
            var path = Path.Combine(Path.GetTempPath(), "VanyaCanvas-" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                double w = Convert.ToDouble(app.ConvertUnits(shapes.SizeWidth, doc.Unit, CorelConstants.CdrMillimeter));
                if (w > 0 && !double.IsInfinity(w)) widthMm = w;
                double h = Convert.ToDouble(app.ConvertUnits(shapes.SizeHeight, doc.Unit, CorelConstants.CdrMillimeter));
                if (!(w > 0 && h > 0)) throw new InvalidOperationException("Пустая область выделения.");
                var dpi = (int)Math.Max(1, Math.Floor(Math.Min(400, Math.Min(
                    4095 * 25.4 / Math.Max(w,h), 25.4 * Math.Sqrt(7490000 / (w*h))))));
                dynamic filter = doc.ExportBitmap(path, CorelConstants.CdrPng, CorelConstants.CdrSelection,
                    CorelConstants.CdrRgbColorImage, 0, 0, dpi, dpi, CorelConstants.CdrNormalAntiAliasing,
                    false, true, true);
                filter.Finish();
                if (!File.Exists(path) || new FileInfo(path).Length == 0) throw new IOException("Пустой PNG.");
                return path;
            }
            catch
            {
                // Some Corel exports fail inside the filter. Reuse the main add-on's
                // tile reader, which rasterises a temporary duplicate on Corel's STA.
                if (File.Exists(path)) File.Delete(path);
                return AiSelectionCapture.Capture(4096, 7500000);
            }
        }
    }
}
