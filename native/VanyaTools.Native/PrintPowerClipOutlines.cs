using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VanyaTools.Native
{
    // Corel's PDF engine can emit an outside PowerClip outline with the inner
    // subpath missing. That filled silhouette then paints over the clipped art.
    // Resolve strokes with Corel's native outline geometry in the OWNED export
    // document, before PDF publishing. Do not repair by colour or delete fills
    // in the PDF: both would also remove legitimate artwork.
    internal static class PrintPowerClipOutlines
    {
        internal static int Prepare(object application, object exportPage)
        {
            var watch = Stopwatch.StartNew();
            var seen = new HashSet<int>();
            int converted = 0;
            foreach (dynamic layer in Items((object)((dynamic)exportPage).Layers))
                if (Convert.ToBoolean(layer.Visible) && Convert.ToBoolean(layer.Printable))
                    foreach (object root in Items((object)layer.Shapes))
                        Visit(application, root, seen, 0, ref converted);
            Log.Info("Print PowerClip outlines prepared: count=" + converted +
                ", objects=" + seen.Count + ", elapsed_ms=" + watch.ElapsedMilliseconds);
            return converted;
        }

        private static void Visit(object application, object value, HashSet<int> seen, int depth, ref int converted)
        {
            if (depth > 128 || seen.Count >= 100000) throw Failure("Слишком сложная вложенность рамок PowerClip");
            if (!seen.Add(Id(value))) return;
            dynamic shape = value;
            if (!Convert.ToBoolean(shape.Visible)) return;
            // Snapshot collections: converting an outline adds a sibling.
            if (Convert.ToInt32(shape.Type) == CorelConstants.CdrGroupShape)
                foreach (object child in Items((object)shape.Shapes))
                    Visit(application, child, seen, depth + 1, ref converted);
            object clip = PowerClip(value);
            if (clip == null) return;
            foreach (object child in Items((object)((dynamic)clip).Shapes))
                Visit(application, child, seen, depth + 1, ref converted);
            if (Convert.ToInt32(shape.Outline.Type) == 0) return;
            // Centred strokes publish directly; inside/outside strokes need a
            // filled perimeter. Keep technical inks and live object effects on
            // their existing paths rather than changing separation semantics.
            int justification = Convert.ToInt32(shape.Outline.Justification);
            if (justification != 1 && justification != 2) return;
            if (Convert.ToDouble(shape.Outline.Width) <= 0) return;
            if (Convert.ToBoolean(shape.Outline.Color.IsSpot) ||
                Convert.ToInt32(shape.Transparency.Type) != 0 || Convert.ToInt32(shape.Effects.Count) != 0) return;

            double[] frameBounds = Bounds(value, false), inkBounds = Bounds(value, true);
            var contents = Ids((object)((dynamic)clip).Shapes);
            object outline = (object)shape.Outline.ConvertToObject();
            if (outline == null || Id(outline) == Id(value) || Convert.ToInt32(shape.Outline.Type) != 0)
                throw Failure("Corel не подготовил обводку рамки PowerClip");
            object afterClip = PowerClip(value);
            if (afterClip == null || !contents.SetEquals(Ids((object)((dynamic)afterClip).Shapes)))
                throw Failure("При подготовке обводки изменилось содержимое PowerClip");
            Same(frameBounds, Bounds(value, false));
            dynamic range = ((dynamic)application).CreateShapeRange();
            range.Add(shape); range.Add((dynamic)outline);
            Same(inkBounds, Bounds((object)range, true));
            converted++;
        }

        private static void Same(double[] before, double[] after)
        {
            for (int i = 0; i < before.Length; i++)
                if (!PrintExportBounds.Finite(before[i]) || !PrintExportBounds.Finite(after[i]) ||
                    Math.Abs(before[i] - after[i]) > PrintExportBounds.TransferToleranceMm)
                    throw Failure("Подготовка обводки изменила размер или положение PowerClip");
        }

        private static double[] Bounds(object value, bool includeOutline)
        {
            double x, y, w, h;
            ((dynamic)value).GetBoundingBox(out x, out y, out w, out h, includeOutline);
            return new[] { x, y, w, h };
        }

        private static HashSet<int> Ids(object collection)
        {
            var result = new HashSet<int>();
            foreach (object item in Items(collection)) result.Add(Id(item));
            return result;
        }

        private static object PowerClip(object value)
        {
            try { return (object)((dynamic)value).PowerClip; }
            catch (COMException error) when (error.ErrorCode == unchecked((int)0x80004005) ||
                error.ErrorCode == unchecked((int)0x80020009) || error.ErrorCode == unchecked((int)0x80070057)) { return null; }
        }

        private static int Id(object value) => Convert.ToInt32(((dynamic)value).StaticID);
        private static List<object> Items(object collection)
        { var result = new List<object>(); foreach (object item in (dynamic)collection) result.Add(item); return result; }
        private static InvalidOperationException Failure(string message) =>
            new InvalidOperationException("PDF не отправлен: " + message + ". Исходный документ не изменён.");
    }
}
