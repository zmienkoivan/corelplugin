using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace VanyaTools.Native
{
    internal sealed class LoftPartGroup
    {
        public string Code;
        public LoftFlatPart Template;
        public readonly List<LoftFlatPart> Instances = new List<LoftFlatPart>();
        public int Quantity { get { return Instances.Count; } }
    }
    internal static class LoftPartCatalog
    {
        // Compare finished blanks and bend lines, never position IDs or text.
        // Quantization is 0.001 mm, below the manufacturing slot allowance.
        public static void Assign(LoftPartitionFabrication f)
        {
            var groups = new Dictionary<string, LoftPartGroup>(); int frame = 0, bead = 0;
            foreach (var p in f.Parts)
            {
                string key = Key(p); LoftPartGroup group;
                if (!groups.TryGetValue(key, out group))
                {
                    group = new LoftPartGroup { Code = p.CellId == null ? "R" + (++frame).ToString("000") : "B" + (++bead).ToString("000"), Template = p };
                    groups.Add(key, group); f.Groups.Add(group);
                }
                p.MarkCode = group.Code; group.Instances.Add(p);
            }
        }
        private static string Key(LoftFlatPart p)
        {
            var candidates = new List<string>();
            for (int rotation = 0; rotation < 4; rotation++)
            {
                var matrix = Matrix.Identity; matrix.Rotate(rotation * 90);
                Rect box = Rect.Transform(p.Bounds, matrix);
                Func<Point, string> point = q =>
                {
                    q = matrix.Transform(q);
                    return Math.Round((q.X - box.X) * 1000).ToString(CultureInfo.InvariantCulture) + "," + Math.Round((q.Y - box.Y) * 1000).ToString(CultureInfo.InvariantCulture);
                };
                var loops = new List<string>();
                foreach (var fig in p.Geometry.GetFlattenedPathGeometry(.001, ToleranceType.Absolute).Figures)
                {
                    var points = new List<Point> { fig.StartPoint };
                    foreach (var segment in fig.Segments)
                    {
                        if (segment is LineSegment line) points.Add(line.Point);
                        else if (segment is PolyLineSegment poly) points.AddRange(poly.Points);
                    }
                    var vertices = points.Select(point).ToList();
                    for (int i = vertices.Count - 1; i > 0; i--) if (vertices[i] == vertices[i - 1]) vertices.RemoveAt(i);
                    if (vertices.Count > 1 && vertices[vertices.Count - 1] == vertices[0]) vertices.RemoveAt(vertices.Count - 1);
                    // Boolean operations may introduce extra vertices on straight edges.
                    bool changed = true;
                    while (changed && vertices.Count > 3)
                    {
                        changed = false;
                        for (int i = 0; i < vertices.Count; i++)
                        {
                            var a = Parse(vertices[(i + vertices.Count - 1) % vertices.Count]); var b = Parse(vertices[i]); var c = Parse(vertices[(i + 1) % vertices.Count]);
                            if ((b.X - a.X) * (c.Y - b.Y) == (b.Y - a.Y) * (c.X - b.X)) { vertices.RemoveAt(i); changed = true; break; }
                        }
                    }
                    loops.Add(Cycle(vertices));
                }
                loops.Sort(StringComparer.Ordinal);
                var bends = p.Bends.Select(b =>
                {
                    string a = point(b.A), z = point(b.B);
                    return (String.CompareOrdinal(a, z) < 0 ? a + ":" + z : z + ":" + a) + ":" + b.Instruction;
                }).OrderBy(s => s, StringComparer.Ordinal);
                candidates.Add(String.Join("|", loops) + "#" + String.Join("|", bends));
            }
            string geometry = candidates.OrderBy(s => s, StringComparer.Ordinal).First();
            string metadata = p.Thickness.ToString("0.######", CultureInfo.InvariantCulture) + ":" +
                (p.Section == null ? "strip" : p.Section.Face.ToString("R", CultureInfo.InvariantCulture) + ":" + p.Section.Depth.ToString("R", CultureInfo.InvariantCulture) + ":" + p.Section.Radius.ToString("R", CultureInfo.InvariantCulture));
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(metadata + "#" + geometry))).Replace("-", "");
        }
        private static Point Parse(string s)
        {
            var v = s.Split(','); return new Point(Double.Parse(v[0], CultureInfo.InvariantCulture), Double.Parse(v[1], CultureInfo.InvariantCulture));
        }
        private static string Cycle(List<string> values)
        {
            if (values.Count == 0) return "";
            var options = new List<string>();
            string min = values.OrderBy(s => s, StringComparer.Ordinal).First();
            for (int i = 0; i < values.Count; i++) if (values[i] == min)
            {
                options.Add(String.Join(";", Enumerable.Range(0, values.Count).Select(k => values[(i + k) % values.Count])));
                options.Add(String.Join(";", Enumerable.Range(0, values.Count).Select(k => values[(i - k + values.Count) % values.Count])));
            }
            return options.OrderBy(s => s, StringComparer.Ordinal).First();
        }
    }
    internal sealed class LoftNestPlacement
    {
        public LoftFlatPart Part;
        public Matrix Transform;
        internal object PairKey;
        public Rect Bounds { get { return Rect.Transform(Part.Bounds, Transform); } }
    }
    internal sealed class LoftNestSheet
    {
        public int Number;
        public double Width, Height;
        public readonly List<LoftNestPlacement> Placements = new List<LoftNestPlacement>();
        internal List<Rect> Free = new List<Rect>();
    }
    internal sealed class LoftNestLayout
    {
        private sealed class Node
        {
            public double Width, Height;
            public readonly List<LoftNestPlacement> Parts = new List<LoftNestPlacement>();
        }
        public readonly List<LoftNestSheet> Sheets = new List<LoftNestSheet>();
        public int PairedStrips;
        public static LoftNestLayout Build(LoftPartitionFabrication f, IEnumerable<LoftFlatPart> selected)
        {
            var o = f.Model.Options;
            foreach (double n in new[] { o.NestSheetWidth, o.NestSheetHeight, o.NestGap, o.NestMargin })
                if (Double.IsNaN(n) || Double.IsInfinity(n)) throw new InvalidOperationException("Некорректные параметры листа.");
            if (o.NestSheetWidth < 100 || o.NestSheetHeight < 100 || o.NestGap < .5 || o.NestMargin < 0 ||
                o.NestSheetWidth <= 2 * o.NestMargin || o.NestSheetHeight <= 2 * o.NestMargin)
                throw new InvalidOperationException("Проверьте формат листа, зазор деталей и поле по краям.");
            var partsToPack = selected.ToList();
            var result = new LoftNestLayout(); var nodes = new List<Node>();
            foreach (var group in partsToPack.GroupBy(p => p.MarkCode ?? p.Id))
            {
                var parts = group.ToList();
                while (parts.Count > 0)
                {
                    var p = parts[0]; parts.RemoveAt(0);
                    if (p.CellId != null && parts.Count > 0)
                    {
                        var pair = Pair(p, parts[0], o);
                        if (pair != null) { nodes.Add(pair); parts.RemoveAt(0); result.PairedStrips += 2; continue; }
                    }
                    nodes.Add(Single(p));
                }
            }
            LoftNestLayout best = null; double bestLastArea = Double.MaxValue, bestArea = Double.MaxValue;
            // A pair saves tooth space, but its bounding box may be too large for a
            // useful offcut. Also try singles and pairs that can split to fill a hole.
            for (int pairing = 0; pairing < 3; pairing++)
            {
                var batch = pairing == 1 ? partsToPack.Select(Single).ToList() : nodes;
                var orders = new IEnumerable<Node>[] {
                    batch.OrderByDescending(n => Math.Max(n.Width, n.Height)).ThenByDescending(n => n.Width * n.Height),
                    batch.OrderByDescending(n => n.Width * n.Height).ThenByDescending(n => Math.Max(n.Width, n.Height)),
                    batch.OrderBy(n => n.Parts[0].Part.CellId == null ? 0 : 1).ThenByDescending(n => Math.Max(n.Width, n.Height)),
                    batch.OrderByDescending(n => Math.Min(n.Width, n.Height)).ThenByDescending(n => Math.Max(n.Width, n.Height))
                };
                foreach (var order in orders) for (int heuristic = 0; heuristic < 3; heuristic++)
                {
                    var candidate = Pack(order, o, heuristic, pairing == 2);
                    double area = candidate.Sheets.Sum(OccupiedArea), lastArea = candidate.Sheets.Count == 0 ? 0 : OccupiedArea(candidate.Sheets.Last());
                    if (best == null || candidate.Sheets.Count < best.Sheets.Count || (candidate.Sheets.Count == best.Sheets.Count &&
                        (lastArea < bestLastArea - .001 || (Math.Abs(lastArea - bestLastArea) < .001 && area < bestArea))))
                    { best = candidate; bestLastArea = lastArea; bestArea = area; }
                }
            }
            if (best == null) return result;
            Backfill(best, o);
            return best;
        }
        private static double OccupiedArea(LoftNestSheet sheet)
        { return sheet.Placements.Max(p => p.Bounds.Right) * sheet.Placements.Max(p => p.Bounds.Bottom); }
        private static Node Single(LoftFlatPart p)
        {
            var node = new Node { Width = p.Bounds.Width, Height = p.Bounds.Height };
            node.Parts.Add(new LoftNestPlacement { Part = p, Transform = new Matrix(1, 0, 0, 1, -p.Bounds.X, -p.Bounds.Y) });
            return node;
        }
        private static LoftNestLayout Pack(IEnumerable<Node> nodes, LoftPartitionOptions o, int heuristic, bool splitPairs)
        {
            var result = new LoftNestLayout();
            var pending = new LinkedList<Node>(nodes);
            while (pending.Count > 0)
            {
                var node = pending.First.Value; pending.RemoveFirst();
                LoftNestSheet chosen = null; Rect slot = Rect.Empty; bool rotated = false; double score = Double.MaxValue, longScore = Double.MaxValue;
                foreach (var sheet in result.Sheets)
                {
                    Find(sheet, node, o.NestGap, heuristic, ref chosen, ref slot, ref rotated, ref score, ref longScore);
                    if (chosen != null) break; // Fill existing sheets before consuming another one.
                }
                if (chosen == null && splitPairs && node.Parts.Count > 1)
                {
                    foreach (var p in node.Parts.AsEnumerable().Reverse()) pending.AddFirst(Single(p.Part));
                    continue;
                }
                if (chosen == null)
                {
                    var sheet = new LoftNestSheet { Number = result.Sheets.Count + 1, Width = o.NestSheetWidth, Height = o.NestSheetHeight };
                    ResetFree(sheet, o);
                    Find(sheet, node, o.NestGap, heuristic, ref chosen, ref slot, ref rotated, ref score, ref longScore);
                    if (chosen == null && node.Parts.Count > 1)
                    {
                        foreach (var p in node.Parts.AsEnumerable().Reverse()) pending.AddFirst(Single(p.Part));
                        continue;
                    }
                    if (chosen == null) throw new InvalidOperationException(node.Parts[0].Part.Id + ": деталь не помещается на лист " + o.NestSheetWidth + " × " + o.NestSheetHeight + ".");
                    result.Sheets.Add(sheet);
                }
                if (node.Parts.Count > 1) result.PairedStrips += node.Parts.Count;
                var orientation = rotated ? new Matrix(0, 1, -1, 0, node.Height, 0) : Matrix.Identity;
                orientation.Translate(slot.X, slot.Y);
                foreach (var placement in node.Parts)
                {
                    var matrix = placement.Transform; matrix.Append(orientation);
                    chosen.Placements.Add(new LoftNestPlacement { Part = placement.Part, Transform = matrix, PairKey = node.Parts.Count > 1 ? node : null });
                }
                Split(chosen, slot);
            }
            return result;
        }
        private static void ResetFree(LoftNestSheet sheet, LoftPartitionOptions o)
        {
            // The trailing gap is bookkeeping, not an extra margin at the sheet edge.
            sheet.Free = new List<Rect> { new Rect(o.NestMargin, o.NestMargin,
                sheet.Width - 2 * o.NestMargin + o.NestGap, sheet.Height - 2 * o.NestMargin + o.NestGap) };
        }
        private static void Backfill(LoftNestLayout layout, LoftPartitionOptions o)
        {
            // Break remaining strip pairs when one strip fits an earlier-sheet cavity.
            // Inflate both ways by half the gap so every move keeps physical clearance.
            bool moved;
            do
            {
                foreach (var sheet in layout.Sheets)
                {
                    sheet.Free = new List<Rect> { new Rect(o.NestMargin - o.NestGap / 2, o.NestMargin - o.NestGap / 2,
                        sheet.Width - 2 * o.NestMargin + o.NestGap, sheet.Height - 2 * o.NestMargin + o.NestGap) };
                    foreach (var p in sheet.Placements)
                    {
                        var used = p.Bounds; used.Inflate(o.NestGap / 2, o.NestGap / 2);
                        Split(sheet, used);
                    }
                }
                moved = false;
                for (int from = layout.Sheets.Count - 1; from > 0; from--)
                {
                    var source = layout.Sheets[from];
                    foreach (var old in source.Placements.OrderByDescending(p => p.Bounds.Width * p.Bounds.Height).ToArray())
                    {
                        var node = Single(old.Part);
                        LoftNestSheet chosen = null; Rect slot = Rect.Empty; bool rotated = false;
                        double score = Double.MaxValue, longScore = Double.MaxValue;
                        foreach (var target in layout.Sheets.Take(from))
                        {
                            // A half-gap inset keeps the whole part inside the free region.
                            Find(target, node, o.NestGap, 0, ref chosen, ref slot, ref rotated, ref score, ref longScore);
                            if (chosen != null) break;
                        }
                        if (chosen == null) continue;
                        var matrix = node.Parts[0].Transform;
                        var orientation = rotated ? new Matrix(0, 1, -1, 0, node.Height, 0) : Matrix.Identity;
                        orientation.Translate(slot.X + o.NestGap / 2, slot.Y + o.NestGap / 2); matrix.Append(orientation);
                        var placed = new LoftNestPlacement { Part = old.Part, Transform = matrix };
                        if (placed.Bounds.Right > chosen.Width - o.NestMargin + .0001 || placed.Bounds.Bottom > chosen.Height - o.NestMargin + .0001) continue;
                        chosen.Placements.Add(placed); source.Placements.Remove(old); moved = true;
                        var used = placed.Bounds; used.Inflate(o.NestGap / 2, o.NestGap / 2); Split(chosen, used);
                    }
                }
            }
            while (moved);
            layout.Sheets.RemoveAll(s => s.Placements.Count == 0);
            for (int i = 0; i < layout.Sheets.Count; i++) layout.Sheets[i].Number = i + 1;
            layout.PairedStrips = layout.Sheets.Sum(s => s.Placements.Where(p => p.PairKey != null)
                .GroupBy(p => p.PairKey).Where(g => g.Count() == 2).Sum(g => g.Count()));
        }
        private static Node Pair(LoftFlatPart a, LoftFlatPart b, LoftPartitionOptions o)
        {
            // Pair opposite-facing strip teeth in the space between their bodies.
            // A simple axis test ensures no tooth of either strip approaches the other.
            double length = a.Length, width = a.Face, projection = o.BeadProjection;
            if (Math.Abs(a.Length - b.Length) > .001 || Math.Abs(a.Face - b.Face) > .001) return null;
            var centers = new[] { o.BeadEndInset, length / 2, length - o.BeadEndInset };
            var spans = new[] { o.BeadTabWidth, o.BeadLocatorWidth, o.BeadTabWidth };
            var depths = new[] { o.BeadProjection, o.BeadLocatorProjection, o.BeadProjection };
            for (double shift = o.BeadTabWidth + o.NestGap; shift <= Math.Min(length / 3, o.BeadTabWidth * 3); shift += o.NestGap)
            {
                bool clear = true;
                for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++)
                    if (projection + o.NestGap - depths[i] - depths[j] < o.NestGap - .0001 &&
                        Math.Abs(centers[i] - (length - centers[j] + shift)) < (spans[i] + spans[j]) / 2 + o.NestGap - .0001) clear = false;
                double pairWidth = length + shift, pairHeight = projection + o.NestGap + 2 * width;
                if (!clear || pairWidth * pairHeight >= 2 * a.Bounds.Width * a.Bounds.Height) continue;
                var node = new Node { Width = pairWidth, Height = pairHeight };
                node.Parts.Add(new LoftNestPlacement { Part = a, Transform = new Matrix(1, 0, 0, 1, 0, projection + o.NestGap + width) });
                node.Parts.Add(new LoftNestPlacement { Part = b, Transform = new Matrix(-1, 0, 0, -1, length + shift, width) });
                return node;
            }
            return null;
        }
        private static void Find(LoftNestSheet sheet, Node node, double gap, int heuristic, ref LoftNestSheet chosen, ref Rect slot, ref bool rotated, ref double score, ref double longScore)
        {
            foreach (var free in sheet.Free) foreach (bool rotate in new[] { false, true })
            {
                double w = (rotate ? node.Height : node.Width) + gap, h = (rotate ? node.Width : node.Height) + gap;
                if (w > free.Width + .0001 || h > free.Height + .0001) continue;
                double shortSide = Math.Min(free.Width - w, free.Height - h), longSide = Math.Max(free.Width - w, free.Height - h);
                if (heuristic == 1) { shortSide = free.Width * free.Height - w * h; longSide = Math.Min(free.Width - w, free.Height - h); }
                if (heuristic == 2) { shortSide = free.Y + h; longSide = free.X; }
                if (shortSide < score || (Math.Abs(shortSide - score) < .0001 && longSide < longScore))
                { chosen = sheet; slot = new Rect(free.X, free.Y, w, h); rotated = rotate; score = shortSide; longScore = longSide; }
            }
        }
        private static void Split(LoftNestSheet sheet, Rect used)
        {
            var next = new List<Rect>();
            foreach (var free in sheet.Free)
            {
                if (!free.IntersectsWith(used)) { next.Add(free); continue; }
                if (used.Left > free.Left && used.Left < free.Right) next.Add(new Rect(free.Left, free.Top, used.Left - free.Left, free.Height));
                if (used.Right < free.Right && used.Right > free.Left) next.Add(new Rect(used.Right, free.Top, free.Right - used.Right, free.Height));
                if (used.Top > free.Top && used.Top < free.Bottom) next.Add(new Rect(free.Left, free.Top, free.Width, used.Top - free.Top));
                if (used.Bottom < free.Bottom && used.Bottom > free.Top) next.Add(new Rect(free.Left, used.Bottom, free.Width, free.Bottom - used.Bottom));
            }
            next.RemoveAll(r => r.Width < .001 || r.Height < .001);
            for (int i = next.Count - 1; i >= 0; i--)
                if (next.Where((r, j) => j != i).Any(r => r.Contains(next[i]))) next.RemoveAt(i);
            sheet.Free = next;
        }
    }
}
