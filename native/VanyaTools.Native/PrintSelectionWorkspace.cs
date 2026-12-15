using System;
using System.Diagnostics;
using System.Globalization;

namespace VanyaTools.Native
{
    // A focused child can have valid selection bounds while Corel's PDF
    // selection publisher sees no printable objects. CreateDocumentFrom builds
    // an owned native document from that exact range, without Copy/Paste or the
    // shared Windows clipboard (which may be locked by svchost/clipboard sync).
    internal sealed class PrintSelectionWorkspace : IDisposable
    {
        private readonly object _source, _sourcePage, _selection;
        private object _document;
        private PrintTextSnapshot _textSnapshot;
        private SubPrintSourceSnapshot _rasterSnapshot;
        private bool _disposed;
        internal object Document => _document;
        internal object Page { get; private set; }
        internal PrintExportBounds Bounds { get; private set; }
        internal double PageWidthMm { get; private set; }
        internal double PageHeightMm { get; private set; }
        internal string Warning { get; private set; }
        internal bool Windowless { get; private set; }
        internal bool CompressOutsideCorel { get; private set; }
        internal PrintTextSnapshot.Features Inspection { get; private set; }
        internal int RasterPlateCount => _rasterSnapshot?.PlateCount ?? 0;
        internal string RasterInks => _rasterSnapshot?.Inks;
        internal bool SourceCleanupFailed => _textSnapshot?.CleanupFailed == true || _rasterSnapshot?.CleanupFailed == true;

        private PrintSelectionWorkspace(object source, object page, object selection)
        { _source = source; _sourcePage = page; _selection = selection; }

        internal static PrintSelectionWorkspace Create(object application, object source, object page, object selection,
            double safetyMarginMm = 0, bool sortCutContours = false, bool renderPowerClips = false, int renderDpi = 300,
            PrintExportBounds pageFrame = null, object restoreSelection = null, bool editableCopy = false,
            SubPrintRasterOptions subRaster = null, PrintTextSnapshot.Features inspection = null)
        {
            var phase = Stopwatch.StartNew();
            Log.Info("Print selection preparation started.");
            dynamic app = application;
            dynamic snapshot = app.CreateShapeRange();
            foreach (dynamic shape in (dynamic)selection) snapshot.Add(shape);
            if (Convert.ToInt32(snapshot.Count) == 0)
                throw new InvalidOperationException("Выделение для печати больше не содержит объектов. Выделите рисунок заново.");
            var workspace = new PrintSelectionWorkspace(source, page, restoreSelection ?? (object)snapshot);
            try
            {
                bool flatten = subRaster?.Enabled == true;
                var features = inspection ?? (!flatten && renderPowerClips ? PrintTextSnapshot.Analyze((object)snapshot) : null);
                workspace.Inspection = features;
                bool shadows = features?.Shadows == true;
                bool clips = features?.Clips == true || features?.Symbols == true;
                object printRange;
                if(flatten || shadows)
                {
                    workspace._rasterSnapshot=SubPrintSourceSnapshot.Prepare(application,source,page,(object)snapshot,subRaster,pageFrame,shadows,renderDpi);
                    printRange=workspace._rasterSnapshot.Range;
                }
                else
                {
                    workspace._textSnapshot = PrintTextSnapshot.Prepare(application, source, (object)snapshot, features);
                    printRange = workspace._textSnapshot.Range;
                }
                // Curve ink bounds can legitimately be tighter than a text
                // frame. Size/position the output from the prepared geometry.
                workspace.Bounds = ReadBounds(printRange);
                Log.Info("Print source ink bounds (including outlines): " + PrintExportBounds.Position(
                    workspace.Bounds.Left, workspace.Bounds.Bottom, workspace.Bounds.Width, workspace.Bounds.Height) +
                    "; transparent safety margin=" + safetyMarginMm.ToString("0.###", CultureInfo.InvariantCulture) + " mm.");
                Log.Info("Print selection source preparation: elapsed_ms=" + phase.ElapsedMilliseconds);
                phase.Restart();
                // This is the real native range, including focused children,
                // not its enclosing group or the current page. Layer creation
                // for CUT/WHITE/CLEAR needs a full SDK document, not its limited
                // temporary/rendering variant. Both copies are owned and closed.
                bool temporary = !editableCopy && !sortCutContours && workspace.RasterPlateCount == 0 && features?.Plates != true;
                var native = PrintNativeCopy.Create(source, printRange, temporary);
                workspace._document = native.Document;
                // Symbols can expand to plates not discoverable on the original
                // instance. Only this case needs a second inspection.
                if (temporary && features?.Symbols == true)
                {
                    if (PrintSpotPlateOrder.NeedsTechnicalLayers(native.Page, out _))
                    {
                        dynamic hidden = native.Document;
                        hidden.Dirty = false;
                        hidden.Close();
                        workspace._document = null;
                        temporary = false;
                        native = PrintNativeCopy.Create(source, printRange, temporary);
                        workspace._document = native.Document;
                    }
                }
                workspace.CompressOutsideCorel = features != null && !shadows && !features.Symbols &&
                    !features.Plates && features.Bitmaps.CanDeferCompression;
                workspace.Windowless = temporary;
                dynamic targetPage = native.Page, copied = native.Shapes;
                workspace.Page = native.Page;
                PrintExportBounds pasted = ReadBounds((object)copied);
                PrintExportBounds.RequireSameSize(workspace.Bounds.Width, workspace.Bounds.Height,
                    pasted.Width, pasted.Height, "После переноса выделения");
                PrintExportBounds sheet = pageFrame ?? PrintExportBounds.PaddedPage(workspace.Bounds, safetyMarginMm);
                PrintExportBounds.RequirePage(sheet.Width, sheet.Height, "Страница печати");
                workspace.PageWidthMm = sheet.Width; workspace.PageHeightMm = sheet.Height;
                Log.Info("Print selection native range copy: clipboard=false, temporary=" + temporary + ", elapsed_ms=" + phase.ElapsedMilliseconds);
                phase.Restart();
                if(clips)PrintPowerClipRender.LockContents((object)targetPage);
                targetPage.SetSize(workspace.PageWidthMm, workspace.PageHeightMm);
                // Resizing a Corel page can move its origin and its objects.
                // The pre-SetSize pasted bounds are no longer safe to use for placement.
                pasted = ReadBounds((object)copied);
                PrintExportBounds.RequireSameSize(workspace.PageWidthMm, workspace.PageHeightMm,
                    Convert.ToDouble(targetPage.SizeWidth), Convert.ToDouble(targetPage.SizeHeight), "Страница Corel");
                double pageLeft = Convert.ToDouble(targetPage.LeftX), pageBottom = Convert.ToDouble(targetPage.BottomY);
                if (!PrintExportBounds.Finite(pageLeft) || !PrintExportBounds.Finite(pageBottom))
                    throw new InvalidOperationException("Corel вернул некорректные координаты временной страницы: " +
                        PrintExportBounds.Position(pageLeft, pageBottom, workspace.PageWidthMm, workspace.PageHeightMm) + ". PDF не отправлен.");
                double left = pageLeft + (pageFrame == null ? safetyMarginMm : workspace.Bounds.Left - pageFrame.Left);
                double bottom = pageBottom + (pageFrame == null ? safetyMarginMm : workspace.Bounds.Bottom - pageFrame.Bottom);
                var expected = new PrintExportBounds { Left = left, Bottom = bottom,
                    Width = workspace.Bounds.Width, Height = workspace.Bounds.Height };
                RequirePlacementSize(expected, pasted, "После изменения размера временной страницы");
                copied.Move(left - pasted.Left, bottom - pasted.Bottom);
                PrintExportBounds placed = ReadBounds((object)copied);
                RequirePlacementSize(expected, placed, "После размещения выделения");
                if (Math.Abs(placed.Left - left) > PrintExportBounds.TransferToleranceMm ||
                    Math.Abs(placed.Bottom - bottom) > PrintExportBounds.TransferToleranceMm)
                    throw PlacementError(expected, placed, "Не удалось совместить выделение с границами временной страницы");
                if (pageFrame == null) PrintExportBounds.RequireInsidePage(placed, pageLeft, pageBottom,
                    workspace.PageWidthMm, workspace.PageHeightMm, safetyMarginMm);
                // PublishRange=current page needs no selection in the owned
                // copy. Dispose restores the source after a full SDK copy,
                // which Corel may activate while creating it.
                Log.Info("Print selection transferred: objects=" + Convert.ToInt32(copied.Count) + ", " +
                    PrintExportBounds.Position(placed.Left, placed.Bottom, placed.Width, placed.Height) + "; page " +
                    PrintExportBounds.Position(pageLeft, pageBottom, workspace.PageWidthMm, workspace.PageHeightMm) +
                    "; verified transparent margins, artwork scale 1:1; placement_ms=" + phase.ElapsedMilliseconds);
                if (clips && PrintPowerClipRender.Prepare((object)targetPage, renderDpi) != 0)
                    workspace.CompressOutsideCorel = false; // The composite may be much larger than its inputs.
                return workspace;
            }
            catch { workspace.Dispose(); throw; }
        }

        internal static PrintSelectionWorkspace CreatePage(object application, object source, object page, int dpi,
            SubPrintRasterOptions subRaster = null, PrintTextSnapshot.Features inspection = null, object restoreSelection = null)
        {
            dynamic app = application, originalPage = page;
            dynamic range = app.CreateShapeRange();
            // Unlike Layers, Shapes also exposes the printable shared master
            // objects in Corel's page stacking order.
            foreach (dynamic shape in originalPage.Shapes)
                if (Convert.ToBoolean(shape.Visible) && Convert.ToBoolean(shape.Layer.Visible) &&
                    Convert.ToBoolean(shape.Layer.Printable)) range.Add(shape);
            var frame = new PrintExportBounds { Left = Convert.ToDouble(originalPage.LeftX), Bottom = Convert.ToDouble(originalPage.BottomY),
                Width = Convert.ToDouble(originalPage.SizeWidth), Height = Convert.ToDouble(originalPage.SizeHeight) };
            return Create(application, source, page, (object)range, renderPowerClips: true, renderDpi: dpi,
                pageFrame: frame, restoreSelection: restoreSelection ?? (object)app.CreateShapeRange(), subRaster:subRaster,
                inspection: inspection);
        }

        private static PrintExportBounds ReadBounds(object range)
        {
            double left, bottom, width, height;
            ((dynamic)range).GetBoundingBox(out left, out bottom, out width, out height, true);
            if (!PrintExportBounds.Finite(left) || !PrintExportBounds.Finite(bottom))
                throw new InvalidOperationException("У выделения нет корректных координат: " +
                    PrintExportBounds.Position(left, bottom, width, height) + ". PDF не отправлен.");
            PrintExportBounds.RequirePage(width, height, "Выделение");
            return new PrintExportBounds { Left = left, Bottom = bottom, Width = width, Height = height };
        }

        private static void RequirePlacementSize(PrintExportBounds expected, PrintExportBounds actual, string context)
        {
            if (Math.Abs(actual.Width - expected.Width) > PrintExportBounds.TransferToleranceMm ||
                Math.Abs(actual.Height - expected.Height) > PrintExportBounds.TransferToleranceMm)
                throw PlacementError(expected, actual, context + ": масштаб 1:1 не сохранён");
        }

        private static InvalidOperationException PlacementError(PrintExportBounds expected, PrintExportBounds actual, string context)
            => new InvalidOperationException(context + ". Ожидалось: " +
                PrintExportBounds.Position(expected.Left, expected.Bottom, expected.Width, expected.Height) +
                "; получено: " + PrintExportBounds.Position(actual.Left, actual.Bottom, actual.Width, actual.Height) +
                ". Допуск " + PrintExportBounds.TransferToleranceMm.ToString("0.###", CultureInfo.InvariantCulture) +
                " мм. PDF не отправлен.");

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_document != null)
                try { dynamic output = _document; output.Dirty = false; output.Close(); }
                catch (Exception error) { Log.Error("Could not close temporary print document.", error); }
            Exception cleanupFailure = null;
            try { _rasterSnapshot?.Dispose(); } catch (Exception error) { cleanupFailure = error; }
            try { _textSnapshot?.Dispose(); } catch (Exception error) { cleanupFailure = error; }
            try
            {
                ((dynamic)_source).Activate(); ((dynamic)_sourcePage).Activate();
                if (Convert.ToInt32(((dynamic)_selection).Count) > 0) ((dynamic)_selection).CreateSelection();
                else ((dynamic)_source).ClearSelection();
            }
            catch (Exception error)
            {
                Warning = "Не удалось восстановить прежнее выделение после экспорта.";
                Log.Error("Could not restore original print selection.", error);
            }
            if (cleanupFailure != null) throw cleanupFailure;
        }
    }

    // Pure geometry checks shared by real native transfer and isolated tests.
    internal sealed class PrintExportBounds
    {
        internal const double TransferToleranceMm = .02;
        internal const double QueueSafetyMarginMm = 2;
        internal double Left, Bottom, Width, Height;
        internal static bool Finite(double value) => !Double.IsNaN(value) && !Double.IsInfinity(value);
        internal static string Size(double width, double height) =>
            width.ToString("0.###", CultureInfo.InvariantCulture) + " × " + height.ToString("0.###", CultureInfo.InvariantCulture);
        internal static string Position(double left, double bottom, double width, double height) =>
            "X=" + left.ToString("0.###", CultureInfo.InvariantCulture) + " мм, Y=" + bottom.ToString("0.###", CultureInfo.InvariantCulture) +
            " мм, размер " + Size(width, height) + " мм";
        internal static void RequirePage(double width, double height, string context)
        {
            if (!Finite(width) || !Finite(height) || width <= 0 || height <= 0)
                throw new InvalidOperationException(context + ": некорректный размер " + Size(width, height) + " мм. PDF не отправлен.");
            if (Math.Max(width, height) > 5080.01)
                throw new InvalidOperationException(context + ": " + Size(width, height) + " мм. Для PDF 1:1 сторона не должна превышать 5080 мм (200 дюймов). " +
                    "Разделите задание на меньшие листы или выделения; уменьшение масштаба не выполняется.");
        }
        internal static void RequireSameSize(double expectedWidth, double expectedHeight,
            double actualWidth, double actualHeight, string context)
        {
            RequirePage(actualWidth, actualHeight, context);
            if (Math.Abs(actualWidth - expectedWidth) > TransferToleranceMm ||
                Math.Abs(actualHeight - expectedHeight) > TransferToleranceMm)
                throw new InvalidOperationException(context + ": ожидалось " + Size(expectedWidth, expectedHeight) +
                    " мм, получено " + Size(actualWidth, actualHeight) + " мм. PDF не отправлен; масштаб 1:1 не сохранён.");
        }

        internal static PrintExportBounds PaddedPage(PrintExportBounds artwork, double margin)
        {
            if (artwork == null || !Finite(artwork.Left) || !Finite(artwork.Bottom) || !Finite(margin) || margin < 0)
                throw new InvalidOperationException("Некорректные границы или поля печати. PDF не отправлен.");
            RequirePage(artwork.Width, artwork.Height, "Выделение");
            double width = artwork.Width + 2 * margin, height = artwork.Height + 2 * margin;
            RequirePage(width, height, "Страница с защитным полем");
            return new PrintExportBounds { Left = artwork.Left - margin, Bottom = artwork.Bottom - margin,
                Width = width, Height = height };
        }

        internal static void RequireInsidePage(PrintExportBounds artwork, double left, double bottom,
            double width, double height, double margin)
        {
            if (artwork == null || !Finite(left) || !Finite(bottom) || !Finite(margin) || margin < 0 ||
                !Finite(artwork.Left) || !Finite(artwork.Bottom))
                throw new InvalidOperationException("Некорректное размещение выделения. PDF не отправлен.");
            RequirePage(width, height, "Страница печати");
            RequirePage(artwork.Width, artwork.Height, "Выделение печати");
            double tolerance = TransferToleranceMm;
            if (artwork.Left < left + margin - tolerance || artwork.Bottom < bottom + margin - tolerance ||
                artwork.Left + artwork.Width > left + width - margin + tolerance ||
                artwork.Bottom + artwork.Height > bottom + height - margin + tolerance)
                throw new InvalidOperationException("Выделение выходит за защитные поля страницы. PDF не отправлен, чтобы не подрезать рисунок.");
        }
    }
}
