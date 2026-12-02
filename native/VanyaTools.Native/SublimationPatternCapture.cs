using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace VanyaTools.Native
{
    internal sealed class SublimationPatternFragment
    {
        public List<SublimationPoint> Points = new List<SublimationPoint>();
        public bool Closed;
        public string Source;
    }

    internal sealed class SublimationCapturedPattern
    {
        public List<SublimationPoint> Cut = new List<SublimationPoint>();
        public List<SublimationPoint> Stitch = new List<SublimationPoint>();
        public List<SublimationNotchMark> Notches = new List<SublimationNotchMark>();
        public double MaximumJoinGap;
    }

    internal static class SublimationPatternCapture
    {
        private const double JoinTolerance = 0.25, PerimeterFragmentMinimum = 5;

        public static List<SublimationPoint> Capture() { return CaptureDetailed().Cut; }

        public static SublimationCapturedPattern CaptureDetailed(bool requireStitch = false)
        {
            dynamic app = CorelApp.Get(), document = app.ActiveDocument;
            if (document == null) throw new InvalidOperationException("Откройте документ с лекалами.");
            dynamic range = app.ActiveSelectionRange;
            if (range == null || Convert.ToInt32(range.Count) != 1)
                throw new InvalidOperationException("Выделите один контур или одну группу одной детали лекала.");
            dynamic shape = null;
            foreach (dynamic item in range.Shapes) { shape = item; break; }
            if (shape == null || (Convert.ToInt32(shape.Type) != CorelConstants.CdrCurveShape && Convert.ToInt32(shape.Type) != CorelConstants.CdrGroupShape))
                throw new InvalidOperationException("Назначьте векторный контур или группу лекала. Растр не содержит швейной геометрии.");
            int unit = Convert.ToInt32(document.Unit);
            try
            {
                document.Unit = CorelConstants.CdrMillimeter;
                var fragments = new List<SublimationPatternFragment>();
                int shapes = 0, points = 0;
                Collect(shape, fragments, ref shapes, ref points, 0, true);
                return Assemble(fragments, requireStitch);
            }
            finally { document.Unit = unit; }
        }

        private static void Collect(dynamic shape, List<SublimationPatternFragment> result,
            ref int shapes, ref int points, int depth, bool selected)
        {
            if (++shapes > 4000 || depth > 24) throw new InvalidDataException("Группа лекала слишком сложная.");
            int type = Convert.ToInt32(shape.Type);
            if (type == CorelConstants.CdrGroupShape)
            {
                foreach (dynamic child in shape.Shapes) Collect(child, result, ref shapes, ref points, depth + 1, false);
                return;
            }
            if (type != CorelConstants.CdrCurveShape) return;
            dynamic curve = shape.Curve;
            string source = "shape-" + shapes;
            try { source = "shape-" + Convert.ToString(shape.StaticID); } catch { }
            int index = 0, subpathCount = Convert.ToInt32(curve.SubPaths.Count);
            foreach (dynamic subpath in curve.SubPaths)
            {
                index++;
                bool closed = Convert.ToBoolean(subpath.Closed);
                if (selected && subpathCount == 1 && !closed)
                    throw new InvalidDataException("Одиночный контур не замкнут. Для составного лекала выделите его группу целиком.");
                var fragment = new SublimationPatternFragment { Closed = closed, Source = source + ":" + index };
                foreach (dynamic segment in subpath.Segments)
                {
                    double length = Convert.ToDouble(segment.Length);
                    if (!SublimationPatternPiece.Finite(length) || length < 0 || length > 10000)
                        throw new InvalidDataException("Неверная длина участка лекала.");
                    int count = Math.Max(1, (int)Math.Ceiling(length));
                    if (points + count + 1 > 150000) throw new InvalidDataException("В группе слишком много точек. Выделите только одну деталь.");
                    for (int i = 0; i <= count; i++)
                    {
                        double x = 0, y = 0;
                        segment.GetPointPositionAt(ref x, ref y, (double)i / count, CorelConstants.CdrParamSegmentOffset);
                        var p = new SublimationPoint(x, -y);
                        if (!SublimationPatternPiece.Finite(x) || !SublimationPatternPiece.Finite(y)) throw new InvalidDataException("Контур содержит неверные координаты.");
                        if (fragment.Points.Count == 0 || Distance(fragment.Points[fragment.Points.Count - 1], p) > 0.000001)
                        { fragment.Points.Add(p); points++; }
                    }
                }
                if (fragment.Points.Count >= 2) result.Add(fragment);
            }
        }

        private sealed class Edge
        {
            public SublimationPatternFragment Fragment;
            public int A, B;
        }
        private sealed class Ring
        {
            public List<SublimationPoint> Points;
            public double Area, Gap;
            public Geometry Geometry;
        }

        public static SublimationCapturedPattern Assemble(List<SublimationPatternFragment> fragments, bool requireStitch = false)
        {
            if (fragments == null || fragments.Count == 0 || fragments.Count > 5000 ||
                fragments.Any(f => f == null || f.Points == null || f.Points.Count < 2 || f.Points.Count > 20000 ||
                    f.Points.Any(p => p == null || !SublimationPatternPiece.Finite(p.X) || !SublimationPatternPiece.Finite(p.Y))) ||
                fragments.Sum(f => f.Points.Count) > 150000)
                throw new InvalidDataException("Нет пригодных векторных фрагментов одной детали.");
            var rings = new List<Ring>();
            var edges = new List<Edge>();
            foreach (var fragment in fragments)
            {
                if (fragment.Closed)
                {
                    Ring ring = MakeRing(fragment.Points, 0);
                    if (ring != null) rings.Add(ring);
                }
                else if (Length(fragment.Points) >= PerimeterFragmentMinimum)
                    edges.Add(new Edge { Fragment = fragment });
            }
            var endpoints = edges.SelectMany(e => new[] { e.Fragment.Points[0], e.Fragment.Points[e.Fragment.Points.Count - 1] }).ToArray();
            int[] parent = Enumerable.Range(0, endpoints.Length).ToArray();
            Func<int, int> find = null;
            find = i => { while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; } return i; };
            for (int i = 0; i < endpoints.Length; i++)
                for (int j = 0; j < i; j++) if (Distance(endpoints[i], endpoints[j]) <= JoinTolerance) parent[find(i)] = find(j);
            var adjacency = new Dictionary<int, List<int>>();
            for (int i = 0; i < edges.Count; i++)
            {
                edges[i].A = find(i * 2); edges[i].B = find(i * 2 + 1);
                foreach (int node in new[] { edges[i].A, edges[i].B })
                {
                    if (!adjacency.ContainsKey(node)) adjacency[node] = new List<int>();
                    adjacency[node].Add(i);
                }
            }
            var active = new HashSet<int>(Enumerable.Range(0, edges.Count));
            var degree = adjacency.ToDictionary(p => p.Key, p => p.Value.Count);
            var leaves = new Queue<int>(degree.Where(p => p.Value <= 1).Select(p => p.Key));
            while (leaves.Count > 0)
            {
                int node = leaves.Dequeue();
                foreach (int edge in adjacency[node])
                    if (active.Remove(edge)) foreach (int endpoint in new[] { edges[edge].A, edges[edge].B })
                    { degree[endpoint]--; if (degree[endpoint] == 1) leaves.Enqueue(endpoint); }
            }
            var seen = new HashSet<int>();
            foreach (int first in active)
            {
                if (seen.Contains(first)) continue;
                var component = new HashSet<int>(); var nodes = new HashSet<int>(); var queue = new Queue<int>(); queue.Enqueue(first);
                while (queue.Count > 0)
                {
                    int index = queue.Dequeue();
                    if (!component.Add(index)) continue;
                    seen.Add(index);
                    foreach (int node in new[] { edges[index].A, edges[index].B })
                    { nodes.Add(node); foreach (int next in adjacency[node]) if (active.Contains(next)) queue.Enqueue(next); }
                }
                if (nodes.Any(n => degree[n] != 2))
                    throw new InvalidDataException("В группе неоднозначные пересечения контуров. Выделите одну деталь с отдельными линиями реза и стачивания.");
                var used = new HashSet<int>(); var points = new List<SublimationPoint>();
                int start = edges[first].A, current = start; double gap = 0;
                while (used.Count < component.Count)
                {
                    int index = adjacency[current].First(e => component.Contains(e) && !used.Contains(e));
                    Edge edge = edges[index]; bool forward = edge.A == current;
                    var source = forward ? edge.Fragment.Points : edge.Fragment.Points.AsEnumerable().Reverse().ToList();
                    if (points.Count > 0)
                    {
                        double join = Distance(points[points.Count - 1], source[0]);
                        if (join > JoinTolerance) throw new InvalidDataException("Разрыв контура превышает 0,25 мм. Соедините концы в CorelDRAW.");
                        gap = Math.Max(gap, join);
                    }
                    points.AddRange(source.Select(Clone)); used.Add(index); current = forward ? edge.B : edge.A;
                }
                double closing = Distance(points[points.Count - 1], points[0]);
                if (current != start || closing > JoinTolerance) throw new InvalidDataException("Не удалось замкнуть контур без изменения формы.");
                Ring candidate = MakeRing(points, Math.Max(gap, closing)); if (candidate != null) rings.Add(candidate);
            }
            rings = rings.OrderByDescending(r => r.Area).ToList();
            if (rings.Count == 0) throw new InvalidDataException("Не найден замкнутый периметр лекала. Назначьте готовый контур или группу одной детали.");
            Ring cut = rings[0];
            foreach (Ring inner in rings.Skip(1))
                if (inner.Area >= cut.Area - 1 || inner.Points.Any(p => !cut.Geometry.FillContains(p.Point(), 0.05, ToleranceType.Absolute)))
                    throw new InvalidDataException("В выделении несколько внешних деталей. Назначьте каждое лекало отдельно.");
            if (rings.Count > 2) throw new InvalidDataException("В группе несколько внутренних контуров. Оставьте одну линию реза и одну линию стачивания.");
            if (requireStitch && rings.Count != 2) throw new InvalidDataException("Нужны два замкнутых контура: внешний рез и внутренняя линия стачивания.");
            var result = new SublimationCapturedPattern { Cut = cut.Points, MaximumJoinGap = rings.Max(r => r.Gap) };
            if (rings.Count == 2) result.Stitch = rings[1].Points;
            FindNotches(fragments, result);
            SublimationNotchGeometry.Build(result.Cut, result.Stitch.Count > 0 ? result.Stitch : result.Cut, result.Notches);
            return result;
        }

        private static Ring MakeRing(IList<SublimationPoint> input, double gap)
        {
            var points = new List<SublimationPoint>();
            foreach (var p in input) if (points.Count == 0 || Distance(points[points.Count - 1], p) > 0.000001) points.Add(Clone(p));
            if (points.Count > 1 && Distance(points[0], points[points.Count - 1]) <= JoinTolerance) points.RemoveAt(points.Count - 1);
            if (points.Count < 3) return null;
            var geometry = SublimationPatternPiece.GeometryFor(points);
            double area = geometry.GetArea();
            if (area < 100 || geometry.Bounds.Width < 10 || geometry.Bounds.Height < 10) return null;
            if (geometry.GetOutlinedPathGeometry(0.05, ToleranceType.Absolute).Figures.Count(f => f.IsClosed) != 1)
                throw new InvalidDataException("Периметр пересекает сам себя или содержит отверстия.");
            return new Ring { Points = points, Geometry = geometry, Area = area, Gap = gap };
        }

        private static void FindNotches(List<SublimationPatternFragment> fragments, SublimationCapturedPattern result)
        {
            foreach (var fragment in fragments.Where(f => !f.Closed))
            {
                double length = Length(fragment.Points);
                if (length < 2 || length > 10) continue;
                SublimationPoint start = fragment.Points[0], end = fragment.Points[fragment.Points.Count - 1];
                if (Distance(start, end) < length * 0.98) continue;
                var options = new List<Tuple<string, List<SublimationPoint>, bool, double>>();
                foreach (var boundary in new[] { "cut", "stitch" })
                {
                    var ring = boundary == "cut" ? result.Cut : result.Stitch;
                    if (ring.Count < 3) continue;
                    options.Add(Tuple.Create(boundary, ring, false, SublimationNotchGeometry.DistanceTo(ring, start)));
                    options.Add(Tuple.Create(boundary, ring, true, SublimationNotchGeometry.DistanceTo(ring, end)));
                }
                var best = options.OrderBy(o => o.Item4).First();
                if (best.Item4 > 0.15) continue;
                var point = best.Item3 ? end : start; var tip = best.Item3 ? start : end;
                if (SublimationNotchGeometry.DistanceTo(best.Item2, tip) < length * 0.6) continue;
                var duplicate = result.Notches.FirstOrDefault(n => n.Boundary == best.Item1 && Distance(n.Base, point) < 0.05 && Distance(n.Tip, tip) < 0.05);
                string reference = fragment.Source ?? "fragment-" + fragments.IndexOf(fragment);
                if (duplicate != null) { duplicate.Sources.Add(reference); continue; }
                result.Notches.Add(new SublimationNotchMark { Boundary = best.Item1, Base = Clone(point), Tip = Clone(tip),
                    Points = fragment.Points.Select(Clone).ToList(), Sources = new List<string> { reference } });
            }
        }

        private static double Length(IList<SublimationPoint> points)
        { return Enumerable.Range(1, points.Count - 1).Sum(i => Distance(points[i - 1], points[i])); }
        private static double Distance(SublimationPoint a, SublimationPoint b) { return (a.Point() - b.Point()).Length; }
        private static SublimationPoint Clone(SublimationPoint p) { return new SublimationPoint(p.X, p.Y); }
    }
}
