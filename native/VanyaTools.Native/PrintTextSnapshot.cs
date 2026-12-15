using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace VanyaTools.Native
{
    internal sealed class PrintTextCleanupException : Exception
    { internal PrintTextCleanupException(Exception inner) : base("Не удалось удалить временные объекты подготовки печати. PDF не отправлен; проверьте исходный CDR перед сохранением.", inner) { } }

    // Resolve glyphs in the source document's font/style context BEFORE any
    // native document transfer. Outlining after transfer could preserve a substituted
    // font too late. Originals are never converted, deleted, or moved.
    internal sealed class PrintTextSnapshot : IDisposable
    {
        private readonly object _app, _document;
        private readonly HashSet<int> _originalIds;
        private readonly List<object> _owned = new List<object>();
        private bool _dirty, _group, _disposed;
        internal object Range { get; private set; }
        internal bool CleanupFailed { get; private set; }
        private const int SymbolShape = 23;

        private PrintTextSnapshot(object app, object document, object range, HashSet<int> ids = null)
        { _app = app; _document = document; Range = range; _originalIds = ids ?? new HashSet<int>(); }

        // Inspect the same range once, before duplicating text or transferring
        // it to Corel. In particular a technical layer must never be created
        // inside a windowless SDK document.
        internal sealed class Features
        {
            internal readonly HashSet<int> Ids = new HashSet<int>();
            internal readonly PrintRasterResolution.SubBitmapBudget Bitmaps = new PrintRasterResolution.SubBitmapBudget();
            internal readonly HashSet<string> PlateNames = new HashSet<string>(StringComparer.Ordinal);
            internal bool Text, Shadows, Clips, Symbols;
            internal bool Plates => PlateNames.Count != 0;
            internal bool NeedsPageCopy => Shadows || Clips || Plates || Symbols;
        }

        internal static Features Analyze(object range, bool printablePage = false)
        {
            var result = new Features();
            foreach (dynamic root in Items(range))
            {
                if (printablePage && (!Convert.ToBoolean(root.Visible) || !Convert.ToBoolean(root.Layer.Visible) ||
                    !Convert.ToBoolean(root.Layer.Printable))) continue;
                Inspect((object)root, result.Ids, 0, ref result.Text, result);
            }
            return result;
        }

        internal static PrintTextSnapshot Prepare(object app, object document, object range, Features features = null)
        {
            var result = new PrintTextSnapshot(app, document, range, features?.Ids);
            try { result.Prepare(features); return result; }
            catch { result.Dispose(); throw; }
        }

        // Caller already owns and guards every root and descendant, and owns
        // the surrounding command/cleanup scope. Do not duplicate again.
        internal static object OutlineOwned(object app,object document,object range)
        {
            var worker=new PrintTextSnapshot(app,document,range);var seen=new HashSet<int>();
            dynamic ready=((dynamic)app).CreateShapeRange();
            foreach(object root in Items(range))foreach(object converted in worker.ConvertShape(root,seen,0,true))ready.Add((dynamic)converted);
            bool remaining=false;var checkedIds=new HashSet<int>();
            foreach(object root in Items((object)ready))Inspect(root,checkedIds,0,ref remaining);
            if(remaining)throw new InvalidOperationException("Часть текста не удалось перевести в кривые до переноса. PDF не отправлен.");
            return (object)ready;
        }

        private void Prepare(Features features)
        {
            bool needed = features?.Text == true;
            if (features == null)
                foreach (object root in Items(Range)) Inspect(root, _originalIds, 0, ref needed);
            if (!needed) return; // Bitmap/curve-only jobs keep the old fast path.
            dynamic document = _document;
            _dirty = Convert.ToBoolean(document.Dirty);
            document.BeginCommandGroup("Vanya Tools — подготовка текста для печати"); _group = true;
            object duplicates;
            try { duplicates = (object)((dynamic)Range).Duplicate(0d, 0d); }
            catch (Exception error)
            {
                // A native failure may leave partial objects without returning
                // their identities. Never hide that uncertainty with Dirty=false.
                CleanupFailed = true; throw new PrintTextCleanupException(error);
            }
            bool hasOriginal = false;
            foreach (object root in Items(duplicates))
                if (_originalIds.Contains(Id(root))) hasOriginal = true; else _owned.Add(root);
            if (hasOriginal) throw new InvalidOperationException("Corel вернул исходный объект вместо копии. Подготовка печати отменена.");
            if (_owned.Count == 0) throw new InvalidOperationException("Не удалось создать временную копию текста для печати.");
            // A same-document duplicate must not introduce an offset or scale.
            var original = Bounds(Range); var copied = Bounds(duplicates);
            for (int i = 0; i < original.Length; i++)
                if (!PrintExportBounds.Finite(copied[i]) || Math.Abs(original[i] - copied[i]) > PrintExportBounds.TransferToleranceMm)
                    throw new InvalidOperationException("Копия для подготовки текста изменила положение или размер. PDF не отправлен.");
            var roots = new List<object>(_owned); var visited = new HashSet<int>();
            var converted = new List<object>();
            foreach (object root in roots) converted.AddRange(ConvertShape(root, visited, 0, true));
            dynamic ready = ((dynamic)_app).CreateShapeRange();
            foreach (object root in converted) ready.Add((dynamic)root);
            bool remaining = false; var checkedIds = new HashSet<int>();
            foreach (object root in Items((object)ready)) Inspect(root, checkedIds, 0, ref remaining);
            if (remaining) throw new InvalidOperationException("Часть текста не удалось перевести в кривые до переноса. PDF не отправлен.");
            Range = (object)ready;
            Log.Info("Print text outlined in source context before native document transfer; source originals retained.");
        }

        private IEnumerable<object> ConvertShape(object value, HashSet<int> seen, int depth, bool root)
        {
            Guard(depth, seen.Count);
            if (_originalIds.Contains(Id(value))) throw new InvalidOperationException("Попытка изменить исходный текст остановлена.");
            if (!seen.Add(Id(value))) return new[] { value };
            dynamic shape = value;
            int type = Convert.ToInt32(shape.Type);
            if (type == SymbolShape)
            {
                var shapes = Items((object)shape.Symbol.RevertToShapes());
                if (root) { _owned.Remove(value); _owned.AddRange(shapes); }
                var result = new List<object>();
                foreach (object child in shapes) result.AddRange(ConvertShape(child, seen, depth + 1, root));
                return result;
            }
            if (type == CorelConstants.CdrGroupShape)
                foreach (object child in Items((object)shape.Shapes)) ConvertShape(child, seen, depth + 1, false);
            object clip = PowerClip(value);
            if (clip != null)
                foreach (object child in Items((object)((dynamic)clip).Shapes)) ConvertShape(child, seen, depth + 1, false);
            if (type == CorelConstants.CdrTextShape) shape.ConvertToCurves();
            return new[] { value };
        }

        private static void Inspect(object value, HashSet<int> seen, int depth, ref bool needed,
            Features features = null, bool clipped = false, bool visible = true)
        {
            Guard(depth, seen.Count);
            if (!seen.Add(Id(value))) return;
            dynamic shape = value; int type = Convert.ToInt32(shape.Type);
            if (type == CorelConstants.CdrTextShape || type == SymbolShape) needed = true;
            if (features != null)
            {
                visible = visible && Convert.ToBoolean(shape.Visible);
                features.Symbols |= type == SymbolShape;
                if (visible && type != 16)
                {
                    if (!features.Shadows)
                        foreach (dynamic effect in Items((object)shape.Effects))
                            if (Convert.ToInt32(effect.Type) == 5) { features.Shadows = true; break; }
                    if (features.PlateNames.Count < 2 && ((type >= 1 && type <= 4) || type == CorelConstants.CdrTextShape) &&
                        Convert.ToInt32(shape.Fill.Type) == 1)
                    {
                        dynamic color = shape.Fill.UniformColor;
                        if (Convert.ToBoolean(color.IsSpot))
                        {
                            string ink = Convert.ToString(color.SpotColorName);
                            if (ink == "WHITE" || ink == "CLEAR") features.PlateNames.Add(ink);
                        }
                    }
                    if (type == CorelConstants.CdrBitmapShape) features.Bitmaps.Include(value, clipped);
                }
            }
            if (type == CorelConstants.CdrGroupShape)
                foreach (object child in Items((object)shape.Shapes)) Inspect(child, seen, depth + 1, ref needed, features, clipped, visible);
            object clip = PowerClip(value);
            if (clip != null)
            {
                if (features != null && visible) features.Clips = true;
                foreach (object child in Items((object)((dynamic)clip).Shapes)) Inspect(child, seen, depth + 1, ref needed, features, true, visible);
            }
        }
        private static object PowerClip(object value)
        {
            try { return (object)((dynamic)value).PowerClip; }
            catch (COMException error) when (error.ErrorCode == unchecked((int)0x80004005) ||
                error.ErrorCode == unchecked((int)0x80020009) || error.ErrorCode == unchecked((int)0x80070057)) { return null; }
        }
        private static int Id(object value) => Convert.ToInt32(((dynamic)value).StaticID);
        private static List<object> Items(object range)
        { var result = new List<object>(); foreach (object item in (dynamic)range) result.Add(item); return result; }
        private static double[] Bounds(object range)
        {
            double x, y, w, h; ((dynamic)range).GetBoundingBox(out x, out y, out w, out h, true);
            return new[] { x, y, w, h };
        }
        private static void Guard(int depth, int count)
        { if (depth > 128 || count > 100000) throw new InvalidOperationException("Слишком сложная вложенность объектов для подготовки текста к печати."); }

        public void Dispose()
        {
            if (_disposed) return; _disposed = true;
            if (!_group) return;
            Exception failure = null;
            try
            {
                ((dynamic)_document).Activate();
                dynamic cleanup = ((dynamic)_app).CreateShapeRange();
                foreach (object root in _owned) cleanup.Add((dynamic)root);
                if (Convert.ToInt32(cleanup.Count) > 0) cleanup.Delete();
            }
            catch (Exception error) { failure = error; CleanupFailed = true; }
            finally
            {
                try { ((dynamic)_document).EndCommandGroup(); }
                catch (Exception error) { failure = failure ?? error; CleanupFailed = true; }
                try { ((dynamic)_document).Dirty = CleanupFailed || _dirty; }
                catch (Exception error) { failure = failure ?? error; CleanupFailed = true; }
            }
            if (failure != null) throw new PrintTextCleanupException(failure);
        }
    }
}
