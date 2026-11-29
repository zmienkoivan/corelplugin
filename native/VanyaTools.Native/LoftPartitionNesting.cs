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
            var result = new LoftNestLayout(); var nodes = new List<Node>();
            foreach (var group in selected.GroupBy(p => p.MarkCode ?? p.Id))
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
                    var node = new Node { Width = p.Bounds.Width, Height = p.Bounds.Height };
                    node.Parts.Add(new LoftNestPlacement { Part = p, Transform = new Matrix(1, 0, 0, 1, -p.Bounds.X, -p.Bounds.Y) }); nodes.Add(node);
                }
            }
            var orders = new IEnumerable<Node>[] {
                nodes.OrderByDescending(n => Math.Max(n.Width, n.Height)).ThenByDescending(n => n.Width * n.Height),
                nodes.OrderByDescending(n => n.Width * n.Height).ThenByDescending(n => Math.Max(n.Width, n.Height)),
                nodes.OrderBy(n => n.Parts[0].Part.CellId == null ? 0 : 1).ThenByDescending(n => Math.Max(n.Width, n.Height)),
                nodes.OrderByDescending(n => Math.Min(n.Width, n.Height)).ThenByDescending(n => Math.Max(n.Width, n.Height))
            };
            LoftNestLayout best = null; double bestArea = Double.MaxValue;
            foreach (var order in orders) for (int heuristic = 0; heuristic < 3; heuristic++)
            {
                var candidate = Pack(order, o, heuristic);
                double area = candidate.Sheets.Sum(s => s.Placements.Max(p => p.Bounds.Right) * s.Placements.Max(p => p.Bounds.Bottom));
                if (best == null || candidate.Sheets.Count < best.Sheets.Count || (candidate.Sheets.Count == best.Sheets.Count && area < bestArea))
                { best = candidate; bestArea = area; }
            }
            if (best == null) return result;
            best.PairedStrips = result.PairedStrips; return best;
        }
        private static LoftNestLayout Pack(IEnumerable<Node> nodes, LoftPartitionOptions o, int heuristic)
        {
            var result = new LoftNestLayout();
            foreach (var node in nodes)
            {
                LoftNestSheet chosen = null; Rect slot = Rect.Empty; bool rotated = false; double score = Double.MaxValue, longScore = Double.MaxValue;
                foreach (var sheet in result.Sheets) Find(sheet, node, o.NestGap, heuristic, ref chosen, ref slot, ref rotated, ref score, ref longScore);
                if (chosen == null)
                {
                    var sheet = new LoftNestSheet { Number = result.Sheets.Count + 1, Width = o.NestSheetWidth, Height = o.NestSheetHeight };
                    sheet.Free.Add(new Rect(o.NestMargin, o.NestMargin, o.NestSheetWidth - 2 * o.NestMargin, o.NestSheetHeight - 2 * o.NestMargin));
                    Find(sheet, node, o.NestGap, heuristic, ref chosen, ref slot, ref rotated, ref score, ref longScore);
                    if (chosen == null) throw new InvalidOperationException(node.Parts[0].Part.Id + ": деталь не помещается на лист " + o.NestSheetWidth + " × " + o.NestSheetHeight + ".");
                    result.Sheets.Add(sheet);
                }
                var orientation = rotated ? new Matrix(0, 1, -1, 0, node.Height, 0) : Matrix.Identity;
                orientation.Translate(slot.X, slot.Y);
                foreach (var placement in node.Parts)
                {
                    var matrix = placement.Transform; matrix.Append(orientation);
                    chosen.Placements.Add(new LoftNestPlacement { Part = placement.Part, Transform = matrix });
                }
                Split(chosen, slot);
            }
            return result;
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
