using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VanyaTools.Native
{
    // Only call on the owned SUB export document. Corel's PDF engine can lose
    // a PowerClip perimeter's inner contour even after Outline.ConvertToObject.
    // Prepare ordinary perimeters as independent native curves. Complex clips
    // keep the established renderer, including their effects and pixel alpha.
    internal static class PrintPowerClipRender
    {
        private const long MaxPixels = 100000000;
        internal static bool HasClips(object page) => Candidates(page).Count != 0;

        // OWNED export copy only. Lock before resizing/repositioning its page;
        // unlocked contents otherwise need not follow their native frame.
        internal static void LockContents(object page)
        {
            var seen=new HashSet<int>();
            foreach(object root in Items((object)((dynamic)page).Shapes))Lock(root,seen,0);
        }

        private static void Lock(object value,HashSet<int> seen,int depth)
        {
            Guard(depth,seen.Count);if(!seen.Add(Id(value)))return;dynamic shape=value;
            if(Convert.ToInt32(shape.Type)==CorelConstants.CdrGroupShape)
                foreach(object child in Items((object)shape.Shapes))Lock(child,seen,depth+1);
            object clip=Clip(value);
            if(clip!=null)
            {
                ((dynamic)clip).ContentsLocked=true;
                foreach(object child in Items((object)((dynamic)clip).Shapes))Lock(child,seen,depth+1);
            }
        }

        internal static int Prepare(object page, int dpi)
        {
            if (dpi != 150 && dpi != 300) throw Failure("Некорректное разрешение SUB");
            var watch = Stopwatch.StartNew();
            var clips = Candidates(page);
            // Validate every clip before changing any geometry. Named technical
            // inks must not silently become process pixels during compositing.
            foreach (object clip in clips) CheckInks(clip, new HashSet<int>(), 0);
            var vector=new List<bool>();
            foreach(object clip in clips)vector.Add(SubPrintPowerClipVector.IsEligible(clip));
            int rendered=0,native=0,outlines=0;
            HashSet<int> pageIds=null;
            for(int index=0;index<clips.Count;index++)
            {
                object clip=clips[index];
                if(vector[index])
                {
                    int prepared;
                    if(pageIds==null)pageIds=SubPrintPowerClipVector.PageIds(page);
                    if(SubPrintPowerClipVector.TryPrepare(page,clip,pageIds,out prepared))
                    {outlines+=prepared;native++;continue;}
                }
                double[] before = Bounds(clip);
                double pixelWidth = Math.Ceiling(before[2] * dpi / 25.4);
                double pixelHeight = Math.Ceiling(before[3] * dpi / 25.4);
                if (pixelWidth * pixelHeight > MaxPixels)
                    throw Failure("PowerClip слишком большой для подготовки одним растром. Разделите его или выберите 150 DPI");
                RasterCaptureMemory.EnsureAvailable(checked((long)pixelWidth * (long)pixelHeight));
                // RGB + the document's profile retains RGB artwork without a
                // needless CMYK gamut conversion. PDF/ICC handling follows later.
                dynamic raster = ((dynamic)clip).ConvertToBitmapEx(4, false, true, dpi, 1, true, false, 95);
                if (raster == null || Convert.ToInt32(raster.Type) != CorelConstants.CdrBitmapShape)
                    throw Failure("Corel не подготовил изображение PowerClip");
                dynamic image = raster.Bitmap.Image;
                if (image == null || Math.Abs(Convert.ToDouble(image.Width) - pixelWidth) > 2 ||
                    Math.Abs(Convert.ToDouble(image.Height) - pixelHeight) > 2)
                    throw Failure("Corel изменил разрешение изображения PowerClip");
                // Native bitmaps round dimensions to whole pixels. Preserve the
                // exact original physical rectangle, including its outer stroke.
                raster.SetSize(before[2], before[3]);
                raster.SetPositionEx(CorelConstants.CdrBottomLeft, before[0], before[1]);
                double[] after = Bounds((object)raster);
                for (int i = 0; i < before.Length; i++)
                    if (Math.Abs(before[i] - after[i]) > PrintExportBounds.TransferToleranceMm)
                        throw Failure("При подготовке PowerClip изменились размер или положение");
                pageIds=null; // ConvertToBitmapEx may replace an entire subtree.
                rendered++;
            }
            Log.Info("SUB PowerClip render: clips=" + rendered + ", native_vector=" + native + ", detached_outlines=" + outlines + ", dpi=" + dpi +
                ", elapsed_ms=" + watch.ElapsedMilliseconds + "; owned copy only; clipboard=false.");
            return rendered;
        }

        private static List<object> Candidates(object page)
        {
            var result = new List<object>(); var seen = new HashSet<int>();
            // Page.Shapes includes shared master objects; Page.Layers does not.
            foreach (dynamic root in Items((object)((dynamic)page).Shapes))
                if (Convert.ToBoolean(root.Layer.Visible) && Convert.ToBoolean(root.Layer.Printable))
                    Collect((object)root, result, seen, 0);
            return result;
        }

        private static void Collect(object value, List<object> result, HashSet<int> seen, int depth)
        {
            Guard(depth, seen.Count);
            if (!seen.Add(Id(value))) return;
            dynamic shape = value;
            if (!Convert.ToBoolean(shape.Visible)) return;
            object clip = Clip(value);
            if (clip != null && Convert.ToInt32(((dynamic)clip).Shapes.Count) > 0)
            {
                result.Add(value); return; // Nested clips render with their outer owner.
            }
            if (Convert.ToInt32(shape.Type) == CorelConstants.CdrGroupShape)
                foreach (object child in Items((object)shape.Shapes)) Collect(child, result, seen, depth + 1);
        }

        private static void CheckInks(object value, HashSet<int> seen, int depth)
        {
            Guard(depth, seen.Count);
            if (!seen.Add(Id(value))) return;
            dynamic shape = value;
            if (!Convert.ToBoolean(shape.Visible)) return;
            if (Convert.ToInt32(shape.Fill.Type) == 1) CheckColor((object)shape.Fill.UniformColor);
            if (Convert.ToInt32(shape.Outline.Type) != 0) CheckColor((object)shape.Outline.Color);
            if (Convert.ToInt32(shape.Type) == CorelConstants.CdrGroupShape)
                foreach (object child in Items((object)shape.Shapes)) CheckInks(child, seen, depth + 1);
            object clip = Clip(value);
            if (clip != null)
                foreach (object child in Items((object)((dynamic)clip).Shapes)) CheckInks(child, seen, depth + 1);
        }

        private static void CheckColor(object value)
        {
            dynamic color = value;
            if (!Convert.ToBoolean(color.IsSpot)) return;
            string ink = Convert.ToString(color.SpotColorName);
            if (String.Equals(ink, "WHITE", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(ink, "CLEAR", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(ink, "CUT", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(ink, "CutContour", StringComparison.OrdinalIgnoreCase))
                throw Failure("Техническая плашка " + ink + " находится внутри PowerClip. Отделите её от цветного рисунка перед SUB");
        }

        private static double[] Bounds(object value)
        {
            double x, y, w, h; ((dynamic)value).GetBoundingBox(out x, out y, out w, out h, true);
            if (!PrintExportBounds.Finite(x + y + w + h) || w <= 0 || h <= 0)
                throw Failure("Некорректные границы PowerClip");
            return new[] { x, y, w, h };
        }
        private static object Clip(object value)
        {
            try { return (object)((dynamic)value).PowerClip; }
            catch (COMException error) when (error.ErrorCode == unchecked((int)0x80004005) ||
                error.ErrorCode == unchecked((int)0x80020009) || error.ErrorCode == unchecked((int)0x80070057)) { return null; }
        }
        private static int Id(object value) => Convert.ToInt32(((dynamic)value).StaticID);
        private static List<object> Items(object collection)
        { var result = new List<object>(); foreach (object item in (dynamic)collection) result.Add(item); return result; }
        private static void Guard(int depth, int count)
        { if (depth > 128 || count >= 100000) throw Failure("Слишком сложная вложенность PowerClip"); }
        private static InvalidOperationException Failure(string message) =>
            new InvalidOperationException("PDF не отправлен: " + message + ". Исходный документ не изменён.");
    }
}
