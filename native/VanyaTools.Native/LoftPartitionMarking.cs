using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace VanyaTools.Native
{
    internal sealed class LoftMarkZone
    {
        public string Feature, Kind;
        public Geometry Shape;
        public string CoveringPart;
        public Rect CoveredBounds = Rect.Empty;
    }
    internal static class LoftDraftFont
    {
        // Original single-stroke drafting glyphs, in a 5 x 10 grid. No font install,
        // filled letter outlines, doubled strokes or machine power assumptions.
        private static readonly Dictionary<char, string> Glyphs = new Dictionary<char, string> {
            ['R']="M0,10 L0,0 L3,0 L5,2 L5,3 L3,5 L0,5 M2,5 L5,10",
            ['B']="M0,10 L0,0 L3,0 L5,2 L5,3 L3,5 L0,5 M3,5 L5,7 L5,8 L3,10 L0,10",
            ['T']="M0,0 L5,0 M2.5,0 L2.5,10",
            ['0']="M1,0 L4,0 L5,2 L5,8 L4,10 L1,10 L0,8 L0,2 L1,0",
            ['1']="M0,2 L2.5,0 L2.5,10 M0,10 L5,10",
            ['2']="M0,2 L1,0 L4,0 L5,2 L5,3 L0,10 L5,10",
            ['3']="M0,0 L5,0 L2,5 L4,5 L5,7 L5,8 L4,10 L1,10 L0,9",
            ['4']="M4,10 L4,0 L0,7 L5,7",
            ['5']="M5,0 L0,0 L0,5 L4,5 L5,6 L5,8 L4,10 L1,10 L0,9",
            ['6']="M5,1 L4,0 L2,0 L0,3 L0,8 L1,10 L4,10 L5,8 L5,6 L4,5 L0,5",
            ['7']="M0,0 L5,0 L1,10",
            ['8']="M1,0 L4,0 L5,2 L5,3 L4,5 L1,5 L0,3 L0,2 L1,0 M1,5 L0,7 L0,8 L1,10 L4,10 L5,8 L5,7 L4,5",
            ['9']="M5,5 L1,5 L0,4 L0,2 L1,0 L4,0 L5,2 L5,7 L3,10 L1,10 L0,9"
        };
        public static double Aspect(string code) { return (6 * code.Length - 1) / 10.0; }
        public static Geometry Draw(string code, double height, Point center, double angle)
        {
            var result = new GeometryGroup();
            for (int i = 0; i < code.Length; i++)
            {
                string path;
                if (!Glyphs.TryGetValue(code[i], out path)) throw new InvalidOperationException("Неподдерживаемый знак маркировки: " + code[i]);
                var glyph = Geometry.Parse(path).Clone(); glyph.Transform = new TranslateTransform(i * 6, 0); result.Children.Add(glyph);
            }
            var matrix = Matrix.Identity; matrix.Translate(-(6 * code.Length - 1) / 2.0, -5);
            matrix.Scale(height / 10, height / 10); matrix.Rotate(angle); matrix.Translate(center.X, center.Y);
            result.Transform = new MatrixTransform(matrix); result.Freeze(); return result;
        }
    }
    internal static class LoftPartitionMarking
    {
        private sealed class Fit { public double X, Y, Height, Angle; }
        public static void Assign(LoftPartitionFabrication f)
        {
            var o = f.Model.Options;
            if (Double.IsNaN(o.MarkHeight) || Double.IsInfinity(o.MarkHeight) || o.MarkHeight < .8 || o.MarkHeight > 10 ||
                Double.IsNaN(o.MarkPostHeight) || Double.IsInfinity(o.MarkPostHeight) || o.MarkPostHeight < .8 || o.MarkPostHeight > 20 ||
                Double.IsNaN(o.MarkEdgeInset) || Double.IsInfinity(o.MarkEdgeInset) || o.MarkEdgeInset < .15 || o.MarkEdgeInset > 2)
                throw new InvalidOperationException("Маркировка: высота язычка 0,8–10 мм, стойки 0,8–20 мм; отступ 0,15–2 мм.");
            var cache = new Dictionary<string, Fit>();
            foreach (var p in f.Parts)
            {
                if (p.MarkZones.Count == 0)
                {
                    if (p.Kind == "vertical") AddCoveredZones(f, p);
                    foreach (var tab in p.Tabs.OrderBy(t => t.Kind == "bead-locator" ? 0 : 1))
                        if (tab.Kind != "bead-fixer") p.MarkZones.Add(new LoftMarkZone { Feature = tab.Id, Kind = tab.Kind,
                            Shape = LoftFlatGeometry.Combine(tab.Shape, p.Geometry, GeometryCombineMode.Intersect) });
                    // The tongue is material left INSIDE the receiver's cut-window bounds.
                    foreach (var cut in p.Cuts.Where(c => c.Kind == "frame-flange"))
                        p.MarkZones.Add(new LoftMarkZone { Feature = cut.Id + "-tongue", Kind = "receiver-tongue",
                            Shape = LoftFlatGeometry.Combine(new RectangleGeometry(cut.Shape.Bounds), p.Geometry, GeometryCombineMode.Intersect) });
                }
                bool marked = false;
                foreach (var zone in p.MarkZones)
                    if (Place(p, zone, o, cache)) { marked = true; break; }
                if (!marked)
                {
                    // Some valid wall-supported variants have no tongues at all.
                    // Keep their code on a hidden flange; never add an unrequested tab.
                    Geometry area = p.Section == null ? p.Geometry : LoftFlatGeometry.Combine(p.Geometry,
                        new RectangleGeometry(new Rect(p.Bounds.Left, 0, p.Bounds.Width, p.Section.Flange)), GeometryCombineMode.Intersect);
                    var zone = new LoftMarkZone { Feature = "hidden-flat", Kind = "hidden-flat", Shape = area };
                    if (!Place(p, zone, o, cache)) throw new InvalidOperationException(p.Id + ": нет места для читаемой маркировки с заданным отступом.");
                }
            }
        }
        private static void AddCoveredZones(LoftPartitionFabrication f, LoftFlatPart p)
        {
            var post = f.Model.Members.First(m => m.Id == p.Id); var o = f.Model.Options; var s = p.Section;
            foreach (var joint in f.Connections.Where(j => j.Target == p.Id && j.Kind.StartsWith("frame-", StringComparison.Ordinal))
                .GroupBy(j => j.Source + ":" + j.TargetRightOrTop).Select(g => g.First()))
            {
                var beam = f.Model.Members.First(m => m.Id == joint.Source);
                // Project the ASSEMBLED channel envelope onto the receiving flat face.
                // Wall-facing horizontals exchange their face and depth directions.
                double depth = beam.Orientation == "rear" ? o.HorizontalDepth : o.HorizontalFace;
                double r = s.Radius + s.Thickness;
                double z0 = Math.Max(o.HorizontalOffset, r + .3);
                double z1 = Math.Min(o.HorizontalOffset + depth, (post.Orientation == "rear" ? s.Depth - .3 : s.Face - r - .3));
                double u0 = Math.Max(0, beam.Y - post.Y), u1 = Math.Min(post.Length, beam.Y + beam.Height - post.Y);
                if (z1 <= z0 || u1 <= u0) continue;
                double v0 = f.ReceiverV(post, s, z0, joint.TargetRightOrTop), v1 = f.ReceiverV(post, s, z1, joint.TargetRightOrTop);
                var box = new Rect(u0, Math.Min(v0, v1), u1 - u0, Math.Abs(v1 - v0));
                p.MarkZones.Add(new LoftMarkZone { Feature = "cover-" + beam.Id + (joint.TargetRightOrTop ? "-R" : "-L"),
                    Kind = "covered-by-rail", CoveringPart = beam.Id, CoveredBounds = box,
                    Shape = LoftFlatGeometry.Combine(new RectangleGeometry(box), p.Geometry, GeometryCombineMode.Intersect) });
            }
        }
        private static bool Place(LoftFlatPart p, LoftMarkZone zone, LoftPartitionOptions o, Dictionary<string, Fit> cache)
        {
            if (zone.Shape.Bounds.IsEmpty || zone.Shape.GetArea() < .01) return false;
            var bounds = zone.Shape.Bounds;
            var local = zone.Shape.Clone(); local.Transform = new TranslateTransform(-bounds.X, -bounds.Y);
            double requestedHeight = zone.Kind == "covered-by-rail" ? o.MarkPostHeight : o.MarkHeight;
            string key = p.MarkCode.Length + ":" + LoftFlatGeometry.Path(local) + ":" + requestedHeight.ToString("R", CultureInfo.InvariantCulture) + ":" + o.MarkEdgeInset.ToString("R", CultureInfo.InvariantCulture);
            Fit fit;
            if (!cache.TryGetValue(key, out fit)) { fit = Find(local, p.MarkCode, requestedHeight, o.MarkEdgeInset); cache[key] = fit; }
            if (fit == null) return false;
            p.Mark = new Point(bounds.X + fit.X, bounds.Y + fit.Y);
            p.MarkTextHeight = fit.Height; p.MarkAngle = fit.Angle; p.MarkFeature = zone.Feature; p.MarkKind = zone.Kind;
            p.MarkCoveringPart = zone.CoveringPart;
            p.MarkGeometry = LoftDraftFont.Draw(p.MarkCode, fit.Height, p.Mark, fit.Angle);
            return true;
        }
        private static Fit Find(Geometry material, string code, double requestedHeight, double edge)
        {
            var box = material.Bounds; Fit best = null;
            double aspect = LoftDraftFont.Aspect(code);
            foreach (double angle in new[] { 0.0, 90.0 })
            {
                double ratioX = angle == 0 ? aspect : 1, ratioY = angle == 0 ? 1 : aspect;
                double possible = Math.Min(requestedHeight, Math.Min((box.Width - 2 * edge) / ratioX, (box.Height - 2 * edge) / ratioY));
                if (possible < .8 || (best != null && possible <= best.Height + .001)) continue;
                foreach (double fx in new[] { .5, .65, .35, .8, .2 }) foreach (double fy in new[] { .5, .65, .35, .8, .2 })
                {
                    double x = box.X + box.Width * fx, y = box.Y + box.Height * fy;
                    double upper = Math.Min(possible, Math.Min((2 * Math.Min(x - box.Left, box.Right - x) - 2 * edge) / ratioX,
                        (2 * Math.Min(y - box.Top, box.Bottom - y) - 2 * edge) / ratioY));
                    if (upper < .8 || (best != null && upper <= best.Height + .001)) continue;
                    double lo = 0, hi = upper;
                    for (int i = 0; i < 11; i++)
                    {
                        double h = i == 0 ? upper : (lo + hi) / 2;
                        var rect = new RectangleGeometry(new Rect(x - ratioX * h / 2 - edge, y - ratioY * h / 2 - edge,
                            ratioX * h + 2 * edge, ratioY * h + 2 * edge));
                        bool inside = LoftFlatGeometry.Combine(rect, material, GeometryCombineMode.Exclude).GetArea() < .00001;
                        if (inside) { lo = h; if (i == 0) break; } else hi = h;
                    }
                    if (lo >= .8 && (best == null || lo > best.Height)) best = new Fit { X = x, Y = y, Height = lo, Angle = angle };
                }
            }
            return best;
        }
    }
}
