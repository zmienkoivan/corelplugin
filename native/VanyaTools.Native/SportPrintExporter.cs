using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace VanyaTools.Native
{
    internal static class SportPrintExporter
    {
        internal sealed class Result
        {
            public string Path, Warning;
            public double WidthMm, HeightMm;
            public long Bytes;
            public int SortedCutContours;
            internal string RasterInks;
            internal string ExpectedPlates;
            internal bool CompressOutsideCorel;
        }

        public static async Task<Result> ExportCurrentPage(string folder, int dpi, bool removeIcc = false)
        {
            if (String.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                throw new InvalidOperationException("Выберите доступную папку для листов печати.");
            folder = System.IO.Path.GetFullPath(folder);
            string workspace = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Vanya-sport-pdf-" + Guid.NewGuid().ToString("N"));
            Result result = null; string local = null, processed = null;
            try
            {
                Directory.CreateDirectory(workspace);
                result = Export(workspace, dpi, false, false, true); local = result.Path;
                // All Corel state has been restored before this first await.
                if (removeIcc || result.CompressOutsideCorel || !String.IsNullOrEmpty(result.RasterInks))
                    processed = Path.Combine(workspace, "processed.pdf");
                using (var locked = processed == null ? File.Open(local, FileMode.Open, FileAccess.Read, FileShare.Read) : null)
                {
                    await PrintJobExporter.ProcessPdf(result, processed, removeIcc ? PrintIccMode.Remove : PrintIccMode.Preserve, null);
                    result.Bytes = new FileInfo(processed ?? local).Length;
                    result.Path = await Task.Run(() =>
                    {
                        string ready = AvailablePath(folder, System.IO.Path.GetFileNameWithoutExtension(local));
                        string stage = System.IO.Path.Combine(folder, ".Vanya-print-" + Guid.NewGuid().ToString("N") + ".partial");
                        try { File.Copy(processed ?? local, stage); File.Move(stage, ready); return ready; }
                        finally { if (File.Exists(stage)) File.Delete(stage); }
                    });
                }
                return result;
            }
            finally
            {
                try
                {
                    if (processed != null) File.Delete(processed);
                    if (local != null) File.Delete(local);
                    Directory.Delete(workspace, false);
                }
                catch (Exception error) { Log.Error("Could not remove sport print validation workspace.", error); }
            }
        }

        // Shared PDF publisher: ordinary CDRs need no sport markers or page names.
        // DTF/UV deliberately have no fallback from an empty selection to a whole page.
        internal static Result Export(string folder, int dpi, bool selectionOrPage,
            bool selectionOnly, bool sportPage = false, string processName = "DTF", Func<string, bool> confirmPage = null,
            double selectionMarginMm = 0, bool sortCutContours = false, SubPrintRasterOptions subRaster = null)
        {
            if (dpi != 150 && dpi != 300)
                throw new InvalidOperationException("Выберите качество экспорта 150 или 300 DPI.");
            if (String.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                throw new InvalidOperationException("Выберите доступную папку для листов печати.");
            folder = System.IO.Path.GetFullPath(folder);
            dynamic app = CorelApp.Get(), document = app.ActiveDocument;
            if (document == null)
                throw new InvalidOperationException("Откройте документ CorelDRAW для печати.");
            dynamic page = document.ActivePage;
            dynamic selection = app.ActiveSelectionRange;
            bool selected = (selectionOrPage || selectionOnly) && selection != null && Convert.ToInt32(selection.Count) > 0;
            if (selectionOnly && !selected)
                throw new InvalidOperationException("Для " + processName + " выделите объекты, которые нужно напечатать. Целая страница без выделения не отправляется.");
            string pageName = Convert.ToString(page.Name) ?? "";
            if (selectionOrPage && !selected)
            {
                if (confirmPage == null)
                    throw new InvalidOperationException("Для печати целого листа без выделения нужно подтверждение.");
                string title = Convert.ToString(document.FileName) ?? "Документ";
                string question = "Нет выделения. Экспортировать активный лист целиком в PDF?\n\n" + title + "\nЛист " +
                    Convert.ToInt32(page.Index) + (String.IsNullOrWhiteSpace(pageName) ? "" : " · " + pageName);
                if (!confirmPage(question)) throw new OperationCanceledException("Печать активного листа отменена.");
                // Publish the page that was shown in the confirmation, even if
                // Corel activates another document while closing the dialog.
                document.Activate(); page.Activate();
            }
            bool printPage = pageName.StartsWith("Спортформа · ", StringComparison.OrdinalIgnoreCase) ||
                pageName.StartsWith("Допечатка · ", StringComparison.OrdinalIgnoreCase);
            int shapeCount = 0;
            if (!selected || sportPage) foreach (dynamic layer in page.Layers)
            {
                int count = Convert.ToInt32(layer.Shapes.Count);
                shapeCount += count;
                if (count > 0 && String.Equals(Convert.ToString(layer.Name), "Детали печати",
                    StringComparison.OrdinalIgnoreCase)) printPage = true;
            }
            if (sportPage && (!printPage || pageName.StartsWith("Резка спортформы · ", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Откройте страницу раскладки печати или допечатки после этапа 2.");
            if (!selected && shapeCount == 0) shapeCount = Convert.ToInt32(page.Shapes.Count); // includes shared masters
            if (!selected && shapeCount == 0) throw new InvalidOperationException("Лист печати пуст.");

            int oldUnit = Convert.ToInt32(document.Unit);
            bool oldDirty = Convert.ToBoolean(document.Dirty);
            bool oldOptimization = Convert.ToBoolean(app.Optimization);
            object settings = null;
            // Selected objects are exported from an ordinary, explicitly sized
            // temporary page. PDF's selection mode is unreliable in Focus mode.
            bool sub = String.Equals(processName, "SUB", StringComparison.OrdinalIgnoreCase);
            var rasterOptions=(subRaster??new SubPrintRasterOptions()).ForProcess(processName);
            rasterOptions.Validate();
            if(rasterOptions.Enabled)dpi=rasterOptions.Dpi;
            bool lossless = selectionOnly || sub || sportPage;
            var previous = new List<KeyValuePair<string, object>>();
            int applied = 0;
            string temporary = null;
            PrintSelectionWorkspace selectionWorkspace = null;
            var result = new Result();
            bool sourceCleanupFailed = false;
            try
            {
                document.Unit = CorelConstants.CdrMillimeter;
                dynamic publisher = document;
                if (selected)
                {
                    app.Optimization = true;
                    selectionWorkspace = PrintSelectionWorkspace.Create((object)app, (object)document, (object)page, (object)selection,
                        selectionMarginMm, sortCutContours,
                        renderPowerClips: true, renderDpi: dpi, subRaster:rasterOptions);
                    publisher = selectionWorkspace.Document;
                    result.WidthMm = selectionWorkspace.PageWidthMm;
                    result.HeightMm = selectionWorkspace.PageHeightMm;
                }
                else
                {
                    result.WidthMm = Convert.ToDouble(page.SizeWidth);
                    result.HeightMm = Convert.ToDouble(page.SizeHeight);
                    var inspection = rasterOptions.Enabled ? null : PrintTextSnapshot.Analyze((object)page.Shapes, printablePage: true);
                    if (rasterOptions.Enabled || inspection.NeedsPageCopy)
                    {
                        app.Optimization = true;
                        selectionWorkspace = PrintSelectionWorkspace.CreatePage((object)app, (object)document, (object)page, dpi,
                            rasterOptions, inspection, sportPage ? (object)selection : null);
                        publisher = selectionWorkspace.Document;
                    }
                }
                PrintExportBounds.RequirePage(result.WidthMm, result.HeightMm, selected ? "Выделение" : "Активная страница");
                // Only full documents can safely create technical layers.
                if (selectionWorkspace != null && !selectionWorkspace.Windowless)
                {
                    Action sort = null;
                    if (sortCutContours)
                        sort = () => result.SortedCutContours = UvCutContourOrder.Sort((object)app, selectionWorkspace.Page);
                    var inks = new HashSet<string>(StringComparer.Ordinal);
                    var source = selectionWorkspace.Inspection;
                    int plates = 0;
                    if (source == null || source.Plates || source.Symbols)
                        plates = PrintSpotPlateOrder.Prepare((object)app, selectionWorkspace.Page, sort, inks);
                    else
                        sort?.Invoke();
                    if (source != null && !source.PlateNames.IsSubsetOf(inks))
                        throw new InvalidOperationException("При переносе потеряна плашка WHITE или CLEAR. PDF не отправлен.");
                    if (result.SortedCutContours > 0) inks.Add("CUT");
                    result.ExpectedPlates = String.Join(",", inks);
                    result.RasterInks=selectionWorkspace.RasterInks;
                    if(selectionWorkspace.RasterPlateCount>0 && plates!=selectionWorkspace.RasterPlateCount)
                        throw new InvalidOperationException("Corel не перенёс все плашки в печатную копию.");
                }
                result.CompressOutsideCorel = lossless && selectionWorkspace?.CompressOutsideCorel == true;
                var values = Settings(dpi, false, lossless, result.CompressOutsideCorel);

                // Acquire settings only after Unit=mm and SetSize. A fresh CDR
                // initially has default paper dimensions, often A4.
                settings = (object)publisher.PDFSettings;
                // Snapshot everything before changing anything. PDF settings
                // belong to the document and must not affect the next export.
                if (selectionWorkspace == null) foreach (var value in values)
                    previous.Add(new KeyValuePair<string, object>(value.Key, Get(settings, value.Key)));
                foreach (var value in values)
                {
                    Set(settings, value.Key, value.Value);
                    applied++;
                }
                PrintPdfSpotSettings.Require(settings);
                PrintPdfText.RequireCurves(settings);

                string documentName = System.IO.Path.GetFileNameWithoutExtension(Convert.ToString(document.FileName));
                string job = Guid.NewGuid().ToString("N");
                string prefix = SafeName(documentName) + (selectionOnly ? " - " + processName + " - " : " - печать - ") +
                    (selected ? "выделение - лист " : "лист ") +
                    Convert.ToInt32(page.Index).ToString("000", CultureInfo.InvariantCulture) + " - " +
                    DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + job.Substring(0, 8);
                string target = AvailablePath(folder, prefix);
                // Both callers supply a private local workspace. Rename the
                // checked file there. The delivery worker stages on the NAS.
                temporary = System.IO.Path.Combine(folder, "Vanya-print-" + job + ".pdf");
                Log.Info("Print PDF export: selection=" + selected + ", lossless=" + lossless + ", page=" + page.Index + ", " +
                    result.WidthMm.ToString("0.###", CultureInfo.InvariantCulture) + "x" +
                    result.HeightMm.ToString("0.###", CultureInfo.InvariantCulture) + " mm, " + dpi + " DPI, compression=" +
                    (result.CompressOutsideCorel ? "ZIP worker" : lossless ? "ZIP" : "JPEG") + ".");
                var publishTime = Stopwatch.StartNew();
                publisher.PublishToPDF(temporary);
                Log.Info("Print PDF native publication: elapsed_ms=" + publishTime.ElapsedMilliseconds);
                using (var stream = File.OpenRead(temporary))
                {
                    byte[] header = new byte[5];
                    if (stream.Read(header, 0, header.Length) != header.Length ||
                        Encoding.ASCII.GetString(header) != "%PDF-")
                        throw new InvalidDataException("CorelDRAW не создал корректный PDF.");
                }
                long bytes = new FileInfo(temporary).Length;
                File.Move(temporary, target);
                result.Path = target;
                result.Bytes = bytes;
                Log.Info("Sport print export complete: " + System.IO.Path.GetFileName(target) +
                    ", bytes=" + result.Bytes);
                return result;
            }
            catch (PrintTextCleanupException) { sourceCleanupFailed = true; throw; }
            finally
            {
                bool restoreFailed = false;
                Exception cleanupFailure = null;
                // Restore compatibility first, since changing it can reset or
                // constrain the remaining PDF options in Corel.
                for (int i = 0; i < applied && i < previous.Count; i++)
                    try { Set(settings, previous[i].Key, previous[i].Value); }
                    catch (Exception error)
                    { restoreFailed = true; Log.Error("Could not restore PDF setting " + previous[i].Key + ".", error); }
                try { selectionWorkspace?.Dispose(); }
                catch (PrintTextCleanupException error) { sourceCleanupFailed = true; cleanupFailure = error; }
                if (!String.IsNullOrWhiteSpace(selectionWorkspace?.Warning))
                    result.Warning = selectionWorkspace.Warning;
                try { document.Unit = oldUnit; }
                catch (Exception error)
                { restoreFailed = true; Log.Error("Could not restore document state after print export.", error); }
                try { document.Dirty = oldDirty || sourceCleanupFailed || selectionWorkspace?.SourceCleanupFailed == true; }
                catch (Exception error)
                { restoreFailed = true; Log.Error("Could not restore document dirty flag after print export.", error); }
                // Optimization is application-wide. Always restore it even if
                // the source document cannot restore a property or was closed.
                try { app.Optimization = oldOptimization; }
                catch (Exception error)
                { restoreFailed = true; Log.Error("Could not restore Corel optimization after print export.", error); }
                if (restoreFailed) result.Warning = (result.Warning == null ? "" : result.Warning + " ") +
                    "PDF сохранён, но не все прежние настройки экспорта Corel удалось восстановить.";
                if (temporary != null)
                    try { if (File.Exists(temporary)) File.Delete(temporary); }
                    catch (Exception error) { Log.Error("Could not remove incomplete print PDF.", error); }
                if (cleanupFailure != null) throw cleanupFailure;
            }
        }

        private static IList<KeyValuePair<string, object>> Settings(int dpi, bool selected, bool lossless, bool compressOutsideCorel)
        {
            // Values verified against CdrPDFVBALib in CorelDRAW 2026.
            // PDF 1.7 preserves transparency; only bitmap resolution is capped.
            var settings=new List<KeyValuePair<string, object>> {
                Pair("pdfVersion", 8), // pdfVersion17
                Pair("PublishRange", selected ? 2 : 1), // pdfSelection / pdfCurrentPage
                Pair("UsePageBoundingBox", !selected), // selection gets its own bounds, including outside the page
                Pair("TextAsCurves", true), Pair("CompressText", true),
                Pair("Encoding", 1), // pdfBinary
                Pair("ComplexFillsAsBitmaps", false),
                Pair("ColorMode", 3), // pdfNative: retain source RGB/CMYK colors
                // The legacy UseColorProfile setter is an E_NOTIMPL stub in
                // CorelDRAW 2026 even though its getter/type-library exist.
                // ColorMode=pdfNative is the supported color-mode control.
                Pair("OutputSpotColorsAs", 0), // pdfSpotAsSpot
                Pair("Overprints", true), // retain the document's fill/outline overprint attributes
                Pair("IncludeBleed", false), Pair("Bleed", 0),
                Pair("CropMarks", false), Pair("RegistrationMarks", false),
                Pair("DensitometerScales", false), Pair("FileInformation", false),
                Pair("Hyperlinks", false), Pair("Bookmarks", false), Pair("Thumbnails", false),
                Pair("EmbedFile", false), Pair("MaintainOPILinks", false),
                Pair("Linearize", false), Pair("EncryptType", 0),
                Pair("PrintPermissions", 2) // pdfPrintPermissionHighResolution
            };
            settings.InsertRange(3,PrintRasterResolution.Settings(dpi,lossless,compressOutsideCorel));
            return settings;
        }

        private static KeyValuePair<string, object> Pair(string name, object value) =>
            new KeyValuePair<string, object>(name, value);

        private static object Get(object settings, string name)
        {
            try { return settings.GetType().InvokeMember(name, BindingFlags.GetProperty, null, settings, null); }
            catch (Exception error)
            {
                Log.Error("Could not read PDF setting " + name + ".", error);
                throw new InvalidOperationException("Не удалось прочитать параметр PDF «" + name + "»: " +
                    error.GetBaseException().Message, error);
            }
        }

        private static void Set(object settings, string name, object value)
        {
            try { settings.GetType().InvokeMember(name, BindingFlags.SetProperty, null, settings, new[] { value }); }
            catch (Exception error)
            {
                Log.Error("Could not set PDF setting " + name + ".", error);
                throw new InvalidOperationException("Не удалось установить параметр PDF «" + name + "»: " +
                    error.GetBaseException().Message, error);
            }
        }

        internal static string SafeName(string name)
        {
            if (String.IsNullOrWhiteSpace(name)) name = "Документ";
            var invalid = System.IO.Path.GetInvalidFileNameChars();
            var result = new StringBuilder();
            foreach (char character in name)
            {
                result.Append(Array.IndexOf(invalid, character) < 0 ? character : '_');
                if (result.Length >= 100) break;
            }
            string safe = result.ToString().Trim().TrimEnd('.');
            return safe.Length == 0 ? "Документ" : safe;
        }

        private static string AvailablePath(string folder, string prefix)
        {
            string path = System.IO.Path.Combine(folder, prefix + ".pdf");
            for (int copy = 2; File.Exists(path); copy++)
                path = System.IO.Path.Combine(folder, prefix + " - " + copy + ".pdf");
            return path;
        }
    }
}
