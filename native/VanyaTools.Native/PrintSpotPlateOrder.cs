using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Diagnostics;

namespace VanyaTools.Native
{
    // Only the owned PDF workspace may be changed. A spot fill's overprint flag
    // cannot prevent later ordinary artwork from knocking that spot plate out.
    // Paint the technical planes after artwork, independently of CDR layer order.
    internal static class PrintSpotPlateOrder
    {
        private sealed class Plate
        {
            internal object Shape;
            internal int Id;
            internal string Ink;
            internal double Tint, X, Y, Width, Height;
            internal bool HasOutline;
        }

        // A windowless SUB copy can edit curves on existing layers, but must
        // never create layers. Inspect it before placement, while the original
        // range is still available for an editable transfer if plates are found.
        internal static bool NeedsTechnicalLayers(object page, out bool deferCompression)
        {
            var budget = new PrintRasterResolution.SubBitmapBudget();
            var plates = Scan(page, budget);
            deferCompression = plates.Count == 0 && budget.CanDeferCompression;
            return plates.Count != 0;
        }

        private static List<Plate> Scan(object exportPage, PrintRasterResolution.SubBitmapBudget budget)
        {
            var timing=Stopwatch.StartNew();
            var plates = new List<Plate>(); var seen = new HashSet<int>();
            foreach (dynamic layer in Items((object)((dynamic)exportPage).Layers))
                if (Convert.ToBoolean(layer.Printable) && Convert.ToBoolean(layer.Visible))
                    foreach (object root in Items((object)layer.Shapes)) Collect(root, plates, seen, 0,false,false,budget);
            Log.Info("Print spot scan: objects="+seen.Count+", plates="+plates.Count+", elapsed_ms="+timing.ElapsedMilliseconds);
            return plates;
        }

        // A process or CUT stroke must stay in its original drawing order.
        // Keep the stroke on the old object and move only its duplicate's
        // spot fill. A stroke in the same ink moves with its fill.
        private static void SeparateOutline(Plate plate)
        {
            if(!plate.HasOutline)return;
            dynamic shape=plate.Shape;
            dynamic color=shape.Outline.Color;
            if(Convert.ToBoolean(color.IsSpot) && Convert.ToString(color.SpotColorName)==plate.Ink)return;
            if(Convert.ToInt32(shape.Transparency.Type)!=0 || Convert.ToInt32(shape.Effects.Count)!=0)
                throw Failure("У "+plate.Ink+" есть абрис и эффекты. Отделите абрис перед отправкой");
            dynamic fill=shape.Duplicate(0d,0d);
            if(fill==null || Id((object)fill)==plate.Id)throw Failure("Не удалось отделить абрис "+plate.Ink);
            fill.Outline.SetNoOutline();
            Plate isolated=Read((object)fill);
            if(isolated==null || isolated.HasOutline || isolated.Ink!=plate.Ink || Math.Abs(isolated.Tint-plate.Tint)>1e-6 ||
                !SameBounds(plate,isolated))throw Failure("Изменились границы заливки "+plate.Ink+" при отделении абриса");
            shape.Fill.ApplyNoFill();
            if(Convert.ToInt32(shape.Fill.Type)!=0 || Convert.ToInt32(shape.Outline.Type)==0)
                throw Failure("Не удалось сохранить отдельный абрис "+plate.Ink);
            plate.Shape=isolated.Shape;plate.Id=isolated.Id;plate.HasOutline=false;
        }

        private static bool SameBounds(Plate first,Plate second) =>
            Math.Abs(second.X-first.X)<=PrintExportBounds.TransferToleranceMm &&
            Math.Abs(second.Y-first.Y)<=PrintExportBounds.TransferToleranceMm &&
            Math.Abs(second.Width-first.Width)<=PrintExportBounds.TransferToleranceMm &&
            Math.Abs(second.Height-first.Height)<=PrintExportBounds.TransferToleranceMm;

        internal static int Prepare(object application, object exportPage, Action sortCutContours = null,
            ISet<string> expectedInks = null)
        {
            var plates = Scan(exportPage, null);
            foreach(Plate plate in plates)SeparateOutline(plate);
            // Include CUT strokes just detached from spot fills. The ink
            // layers must still be created above the sorted cut layer.
            sortCutContours?.Invoke();
            if (plates.Count == 0) return 0;
            var timing = Stopwatch.StartNew();
            foreach (string ink in new[] { "WHITE", "CLEAR" })
            {
                timing.Restart();
                var selected = plates.Where(p => p.Ink == ink).ToArray();
                if (selected.Length == 0) continue;
                expectedInks?.Add(ink);
                Log.Info("Print spot layer creation started: ink=" + ink + ".");
                dynamic target = ((dynamic)exportPage).CreateLayer("Vanya · " + ink + " · печать");
                target.Visible = true; target.Printable = true; target.Editable = true;
                if (!Convert.ToBoolean(target.Visible) || !Convert.ToBoolean(target.Printable))
                    throw Failure("Не удалось включить печать слоя " + ink);
                dynamic batch = ((dynamic)application).CreateShapeRange();
                foreach (Plate plate in selected) batch.Add((dynamic)plate.Shape);
                batch.MoveToLayer(target);
                var ids = Items((object)target.Shapes).Select(Id).ToArray();
                if (ids.Length != selected.Length || !new HashSet<int>(ids).SetEquals(selected.Select(p => p.Id)))
                    throw Failure("Не все объекты " + ink + " перенесены на печатный слой");
                foreach (Plate plate in selected)
                {
                    dynamic shape = plate.Shape;
                    shape.OverprintFill = true;
                    if(plate.HasOutline)shape.OverprintOutline=true;
                    Plate after = Read(plate.Shape);
                    if (after == null || after.Ink != plate.Ink || Math.Abs(after.Tint - plate.Tint) > 1e-6 ||
                        !SameBounds(plate,after) || after.HasOutline!=plate.HasOutline ||
                        (plate.HasOutline && !Convert.ToBoolean(shape.OverprintOutline)) ||
                        !Convert.ToBoolean(shape.OverprintFill))
                        throw Failure("При подготовке " + ink + " изменились геометрия, плотность или наложение");
                }
                Log.Info("Print spot move: ink="+ink+", plates="+selected.Length+", elapsed_ms="+timing.ElapsedMilliseconds);
            }
            Log.Info("Print spot planes prepared after artwork: WHITE=" + plates.Count(p => p.Ink == "WHITE") +
                ", CLEAR=" + plates.Count(p => p.Ink == "CLEAR") + "; source CDR untouched.");
            return plates.Count;
        }

        private static void Collect(object value, List<Plate> result, HashSet<int> seen, int depth,bool clipped,bool affected,
            PrintRasterResolution.SubBitmapBudget budget)
        {
            if (depth > 128 || seen.Count >= 100000) throw Failure("Слишком сложная вложенность печатных плашек");
            if (!seen.Add(Id(value))) return;
            dynamic shape = value;
            if(!Convert.ToBoolean(shape.Visible))return;
            object clip=PowerClip(value);
            if (budget != null && Convert.ToInt32(shape.Type) == CorelConstants.CdrBitmapShape)
                budget.Include(value, clipped);
            Plate plate = Read(value);
            if (plate != null)
            {
                // Ordinary grouping is organizational; MoveToLayer retains the
                // leaf's world coordinates, which are verified after the move.
                // Clipping and inherited visual effects require a separate mask.
                if(clipped || clip!=null)throw Failure("Плашка "+plate.Ink+" ограничена PowerClip. Сохраните маску плашки отдельной кривой перед отправкой");
                if(affected)throw Failure("На группу плашки "+plate.Ink+" наложены прозрачность или эффекты. Подготовьте отдельную печатную плашку с учётом этих эффектов");
                result.Add(plate);
            }
            if (Convert.ToInt32(shape.Type) == CorelConstants.CdrGroupShape)
            {
                bool inherited=affected || Convert.ToInt32(shape.Transparency.Type)!=0 || Convert.ToInt32(shape.Effects.Count)!=0;
                foreach (object child in Items((object)shape.Shapes)) Collect(child, result, seen, depth + 1,clipped,inherited,budget);
            }
            if (clip != null)
                foreach (object child in Items((object)((dynamic)clip).Shapes)) Collect(child, result, seen, depth + 1,true,affected,budget);
        }

        private static Plate Read(object value)
        {
            dynamic shape = value;
            int type = Convert.ToInt32(shape.Type);
            if (type < 1 || type > 4 || Convert.ToInt32(shape.Fill.Type) != 1) return null;
            dynamic color = shape.Fill.UniformColor;
            if (!Convert.ToBoolean(color.IsSpot)) return null;
            string ink = Convert.ToString(color.SpotColorName);
            if (ink != "WHITE" && ink != "CLEAR") return null;
            bool outline=Convert.ToInt32(shape.Outline.Type)!=0;
            double x, y, w, h;
            shape.GetBoundingBox(out x, out y, out w, out h, false);
            double tint = Convert.ToDouble(color.Tint);
            if (!PrintExportBounds.Finite(x) || !PrintExportBounds.Finite(y) || !PrintExportBounds.Finite(w) ||
                !PrintExportBounds.Finite(h) || !PrintExportBounds.Finite(tint) || w <= 0 || h <= 0 || tint < 0 || tint > 100)
                throw Failure("Некорректный размер или плотность " + ink);
            return new Plate { Shape = value, Id = Id(value), Ink = ink, Tint = tint, X = x, Y = y, Width = w, Height = h, HasOutline=outline };
        }

        private static object PowerClip(object shape)
        {
            try { return (object)((dynamic)shape).PowerClip; }
            catch (COMException error) when (error.ErrorCode == unchecked((int)0x80004005) ||
                error.ErrorCode == unchecked((int)0x80020009) || error.ErrorCode == unchecked((int)0x80070057)) { return null; }
        }
        private static int Id(object shape) => Convert.ToInt32(((dynamic)shape).StaticID);
        private static List<object> Items(object collection)
        { var result = new List<object>(); foreach (object item in (System.Collections.IEnumerable)collection) result.Add(item); return result; }
        private static InvalidOperationException Failure(string message) =>
            new InvalidOperationException("PDF не отправлен: " + message + ". Исходный документ не изменён.");
    }
}
