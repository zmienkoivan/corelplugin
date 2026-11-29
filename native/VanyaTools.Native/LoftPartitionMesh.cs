using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace VanyaTools.Native
{
    internal sealed class LoftSceneItem
    {
        public string Id, Code, Kind;
        public MeshGeometry3D Mesh;
        public Point3DCollection CutEdges;
        public override string ToString() { return Code + " · " + Id; }
    }
    internal sealed class LoftPartitionScene
    {
        public LoftPartitionFabrication Fabrication;
        public readonly List<LoftSceneItem> Items = new List<LoftSceneItem>();
        public static LoftPartitionScene Build(LoftPartitionOptions options, bool earsBent)
        {
            var f = LoftPartitionFabrication.Build(LoftPartitionModel.Build(options));
            var scene = new LoftPartitionScene { Fabrication = f };
            var members = f.Model.Members.ToDictionary(m => m.Id); var beads = f.Model.Beads.ToDictionary(b => b.Id);
            foreach (var part in f.Parts)
            {
                MeshGeometry3D mesh; Point3DCollection cutEdges;
                if (part.CellId == null)
                {
                    var member = members[part.Id]; var section = part.Section;
                    double a = section.Flange, b = a + section.Allowance, c = b + section.Web, d = c + section.Allowance;
                    var levels = new List<double> { 0, a };
                    for (int i = 1; i <= 24; i++) levels.Add(a + section.Allowance * i / 24);
                    levels.Add(c);
                    for (int i = 1; i <= 24; i++) levels.Add(c + section.Allowance * i / 24);
                    levels.Add(section.Width);
                    mesh = new MeshGeometry3D();
                    // Tessellate the skins across the bends without closing each
                    // band as a separate solid. Internal caps caused bright stripes.
                    Extrude(mesh, part.Geometry, part.Thickness,
                        (u, v, skin) => FramePoint(member, section, options, u, v, skin), levels, true);
                    cutEdges = EdgeLines(part.Geometry, part.Thickness, (u, v, skin) => FramePoint(member, section, options, u, v, skin), levels, null);
                }
                else
                {
                    var bead = beads[part.Id]; mesh = new MeshGeometry3D();
                    var cuts = new List<double> { 0, bead.Length };
                    if (earsBent) foreach (double center in new[] { options.BeadEndInset, bead.Length - options.BeadEndInset })
                    {
                        cuts.Add(center - options.BeadTabWidth / 2 + options.BeadEarWidth);
                        cuts.Add(center + options.BeadTabWidth / 2 - options.BeadEarWidth);
                    }
                    cuts = cuts.OrderBy(n => n).ToList();
                    var cross = new[] { -options.BeadProjection, -options.SheetThickness - options.SlotClearance, bead.Width };
                    for (int i = 1; i < cuts.Count; i++) for (int j = 1; j < cross.Length; j++)
                    {
                        var patch = LoftFlatGeometry.Combine(part.Geometry, new RectangleGeometry(new Rect(cuts[i - 1], cross[j - 1], cuts[i] - cuts[i - 1], cross[j] - cross[j - 1])), GeometryCombineMode.Intersect);
                        Extrude(mesh, patch, part.Thickness, (u, v, skin) => BeadPoint(bead, options, u, v, skin, earsBent), null, false, part.Geometry);
                    }
                    cutEdges = EdgeLines(part.Geometry, part.Thickness, (u, v, skin) => BeadPoint(bead, options, u, v, skin, earsBent), cross, cuts);
                }
                scene.Items.Add(new LoftSceneItem { Id = part.Id, Code = part.MarkCode, Kind = part.Kind, Mesh = DisplayMesh(mesh), CutEdges = cutEdges });
            }
            foreach (var g in f.Model.Glass)
                scene.Items.Add(new LoftSceneItem { Id = g.Id, Code = g.Id, Kind = "glass", Mesh = DisplayMesh(Box(new Rect3D(g.X, g.Y, g.DepthCenter - g.Thickness / 2, g.Width, g.Height, g.Thickness))) });
            return scene;
        }
        public static Point3D FramePoint(LoftPartitionMember m, LoftChannelSection s, LoftPartitionOptions o, double u, double v, double skin)
        {
            double a, b, na, nb, r = s.Radius + s.Thickness / 2, set = s.Radius + s.Thickness;
            if (v <= s.Flange) { a = s.Thickness / 2; b = s.Depth - v; na = -1; nb = 0; }
            else if (v < s.Flange + s.Allowance)
            {
                double angle = (v - s.Flange) / s.Allowance * Math.PI / 2;
                na = -Math.Cos(angle); nb = -Math.Sin(angle); a = set + r * na; b = set + r * nb;
            }
            else if (v <= s.Flange + s.Allowance + s.Web)
            { a = set + v - s.Flange - s.Allowance; b = s.Thickness / 2; na = 0; nb = -1; }
            else if (v < s.Flange + 2 * s.Allowance + s.Web)
            {
                double angle = (v - s.Flange - s.Allowance - s.Web) / s.Allowance * Math.PI / 2;
                na = Math.Sin(angle); nb = -Math.Cos(angle); a = s.Face - set + r * na; b = set + r * nb;
            }
            else { a = s.Face - s.Thickness / 2; b = set + v - s.Flange - 2 * s.Allowance - s.Web; na = 1; nb = 0; }
            a += skin * na; b += skin * nb;
            if (m.Vertical)
            {
                if (m.Orientation == "wall-left") return new Point3D(m.X + m.Width - b, m.Y + u, a);
                if (m.Orientation == "wall-right") return new Point3D(m.X + b, m.Y + u, s.Face - a);
                return new Point3D(m.X + a, m.Y + u, b);
            }
            if (m.Orientation == "wall-bottom") return new Point3D(m.X + u, m.Y + m.Height - b, o.HorizontalOffset + a);
            if (m.Orientation == "wall-top") return new Point3D(m.X + u, m.Y + b, o.HorizontalOffset + s.Face - a);
            return new Point3D(m.X + u, m.Y + a, o.HorizontalOffset + b);
        }
        private static Point3D BeadPoint(LoftPartitionBead b, LoftPartitionOptions o, double u, double v, double skin, bool bent)
        {
            if (bent && v < -o.SheetThickness - o.SlotClearance + .00001)
                foreach (double center in new[] { o.BeadEndInset, b.Length - o.BeadEndInset })
                {
                    double dist = u - center, hinge = o.BeadTabWidth / 2 - o.BeadEarWidth;
                    if (Math.Abs(dist) < hinge - .00001 || Math.Abs(dist) > o.BeadTabWidth / 2 + .00001) continue;
                    double h = center + Math.Sign(dist) * hinge, local = u - h, angle = 50 * Math.PI / 180;
                    u = h + local * Math.Cos(angle) - skin * Math.Sin(angle);
                    skin = local * Math.Sin(angle) + skin * Math.Cos(angle); break;
                }
            double x = b.Vertical ? (b.Edge == "L" ? b.X + v : b.X + b.Width - v) : b.X + u;
            double y = b.Vertical ? b.Y + u : (b.Edge == "B" ? b.Y + v : b.Y + b.Width - v);
            return new Point3D(x, y, b.DepthCenter + skin);
        }
        private static Point[][] Loops(Geometry g)
        {
            return g.GetFlattenedPathGeometry(.01, ToleranceType.Absolute).Figures.Select(f =>
            {
                var points = new List<Point> { f.StartPoint };
                foreach (var seg in f.Segments) { if (seg is LineSegment l) points.Add(l.Point); else if (seg is PolyLineSegment p) points.AddRange(p.Points); }
                return points.ToArray();
            }).Where(p => p.Length >= 3).ToArray();
        }
        private static Point3DCollection EdgeLines(Geometry geometry, double thickness, Func<double, double, double, Point3D> map,
            IEnumerable<double> splitV, IEnumerable<double> splitU)
        {
            var result = new Point3DCollection();
            void Add(Point a, Point b, double skin)
            {
                var x = map(a.X, a.Y, skin); var y = map(b.X, b.Y, skin);
                if ((x - y).LengthSquared < 1e-12) return;
                result.Add(new Point3D(x.X, x.Y, -x.Z)); result.Add(new Point3D(y.X, y.Y, -y.Z));
            }
            foreach (var loop in Loops(geometry)) for (int i = 0; i < loop.Length; i++)
            {
                var a = loop[i]; var b = loop[(i + 1) % loop.Length]; var delta = b - a;
                if (delta.LengthSquared < 1e-12) continue;
                var fractions = new List<double> { 0, 1 };
                if (splitV != null && Math.Abs(delta.Y) > 1e-10) fractions.AddRange(splitV.Select(v => (v - a.Y) / delta.Y).Where(v => v > 1e-8 && v < 1 - 1e-8));
                if (splitU != null && Math.Abs(delta.X) > 1e-10) fractions.AddRange(splitU.Select(u => (u - a.X) / delta.X).Where(v => v > 1e-8 && v < 1 - 1e-8));
                fractions.Sort();
                for (int j = 1; j < fractions.Count; j++)
                {
                    Add(a + delta * fractions[j - 1], a + delta * fractions[j], thickness / 2 + .015);
                    Add(a + delta * fractions[j - 1], a + delta * fractions[j], -thickness / 2 - .015);
                }
            }
            result.Freeze(); return result;
        }
        private static void Extrude(MeshGeometry3D mesh, Geometry g, double t, Func<double, double, double, Point3D> map,
            IEnumerable<double> splitLevels = null, bool smoothSkins = false, Geometry physicalBoundary = null)
        {
            if (g.IsEmpty() || g.GetArea() < .00001) return;
            var loops = Loops(g); var levels = new List<double>();
            var values = loops.SelectMany(p => p).Select(p => p.Y);
            if (splitLevels != null) values = values.Concat(splitLevels.Where(v => v > g.Bounds.Top && v < g.Bounds.Bottom));
            foreach (double v in values.OrderBy(n => n)) if (levels.Count == 0 || v - levels[levels.Count - 1] > .000001) levels.Add(v);
            var edges = loops.SelectMany(p => Enumerable.Range(0, p.Length).Select(i => Tuple.Create(p[i], p[(i + 1) % p.Length]))).ToArray();
            double X(Tuple<Point, Point> e, double y) => e.Item1.X + (e.Item2.X - e.Item1.X) * (y - e.Item1.Y) / (e.Item2.Y - e.Item1.Y);
            for (int row = 1; row < levels.Count; row++)
            {
                double top = levels[row - 1], bottom = levels[row], middle = (top + bottom) / 2;
                var cross = edges.Where(e => Math.Min(e.Item1.Y, e.Item2.Y) < middle && Math.Max(e.Item1.Y, e.Item2.Y) > middle).OrderBy(e => X(e, middle)).ToArray();
                if (cross.Length % 2 != 0) throw new InvalidOperationException("Не удалось триангулировать поверхность 3D.");
                for (int i = 0; i < cross.Length; i += 2)
                {
                    var a = new Point(X(cross[i], top), top); var b = new Point(X(cross[i + 1], top), top);
                    var c = new Point(X(cross[i + 1], bottom), bottom); var d = new Point(X(cross[i], bottom), bottom);
                    Face(a, b, c, 1); Face(a, c, d, 1); Face(a, b, c, -1); Face(a, c, d, -1);
                }
            }
            foreach (var edge in edges)
            {
                var a = edge.Item1; var b = edge.Item2; var direction = b - a;
                if (direction.LengthSquared < 1e-14) continue;
                var left = new Vector(-direction.Y, direction.X); left.Normalize();
                var mid = a + direction * .5; var boundary = physicalBoundary ?? g;
                bool insideLeft = boundary.FillContains(mid + left * .02, .00001, ToleranceType.Absolute);
                bool insideRight = boundary.FillContains(mid - left * .02, .00001, ToleranceType.Absolute);
                if (insideLeft == insideRight) continue; // Artificial subdivision, not a cut edge.
                var outward = insideLeft ? -left : left;
                var fractions = new List<double> { 0, 1 };
                if (Math.Abs(direction.Y) > 1e-10)
                    fractions.AddRange(levels.Select(v => (v - a.Y) / direction.Y).Where(n => n > 1e-8 && n < 1 - 1e-8));
                fractions.Sort();
                for (int i = 1; i < fractions.Count; i++)
                {
                    var start = a + direction * fractions[i - 1]; var end = a + direction * fractions[i];
                    var center = start + (end - start) * .5;
                    var expected = map(center.X + outward.X * .01, center.Y + outward.Y * .01, 0) - map(center.X, center.Y, 0);
                    Wall(map(start.X, start.Y, t / 2), map(end.X, end.Y, -t / 2), map(start.X, start.Y, -t / 2), expected);
                    Wall(map(start.X, start.Y, t / 2), map(end.X, end.Y, t / 2), map(end.X, end.Y, -t / 2), expected);
                }
            }
            void Wall(Point3D a, Point3D b, Point3D c, Vector3D outward)
            {
                if (Vector3D.DotProduct(Vector3D.CrossProduct(b - a, c - a), outward) < 0) { var swap = b; b = c; c = swap; }
                Triangle(mesh, a, b, c);
            }
            void Face(Point a, Point b, Point c, int side)
            {
                if (Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) < 1e-10) return;
                var x = map(a.X, a.Y, side * t / 2); var y = map(b.X, b.Y, side * t / 2); var z = map(c.X, c.Y, side * t / 2);
                double u = (a.X + b.X + c.X) / 3, v = (a.Y + b.Y + c.Y) / 3;
                var expected = map(u, v, side) - map(u, v, 0);
                bool reverse = Vector3D.DotProduct(Vector3D.CrossProduct(y - x, z - x), expected) < 0;
                if (reverse) { var swap = y; y = z; z = swap; }
                if (!smoothSkins) { Triangle(mesh, x, y, z); return; }
                Vector3D SkinNormal(Point p)
                { var normal = map(p.X, p.Y, side) - map(p.X, p.Y, 0); normal.Normalize(); return normal; }
                Triangle(mesh, x, y, z, SkinNormal(a), SkinNormal(reverse ? c : b), SkinNormal(reverse ? b : c));
            }
        }
        private static void Triangle(MeshGeometry3D mesh, Point3D a, Point3D b, Point3D c,
            Vector3D? na = null, Vector3D? nb = null, Vector3D? nc = null)
        {
            var normal = Vector3D.CrossProduct(b - a, c - a); if (normal.LengthSquared < 1e-16) return; normal.Normalize();
            int n = mesh.Positions.Count; mesh.Positions.Add(a); mesh.Positions.Add(b); mesh.Positions.Add(c);
            mesh.Normals.Add(na ?? normal); mesh.Normals.Add(nb ?? normal); mesh.Normals.Add(nc ?? normal);
            mesh.TriangleIndices.Add(n); mesh.TriangleIndices.Add(n + 1); mesh.TriangleIndices.Add(n + 2);
        }
        private static MeshGeometry3D DisplayMesh(MeshGeometry3D mesh)
        {
            // Assembly depth grows away from the front. WPF is right-handed:
            // map that depth to -Z so a front view keeps drawing-left on screen-left.
            for (int i = 0; i < mesh.Positions.Count; i++) { var p = mesh.Positions[i]; mesh.Positions[i] = new Point3D(p.X, p.Y, -p.Z); }
            for (int i = 0; i < mesh.Normals.Count; i++) { var n = mesh.Normals[i]; mesh.Normals[i] = new Vector3D(n.X, n.Y, -n.Z); }
            for (int i = 0; i < mesh.TriangleIndices.Count; i += 3) { int swap = mesh.TriangleIndices[i + 1]; mesh.TriangleIndices[i + 1] = mesh.TriangleIndices[i + 2]; mesh.TriangleIndices[i + 2] = swap; }
            mesh.Freeze(); return mesh;
        }
        private static MeshGeometry3D Box(Rect3D b)
        {
            var m = new MeshGeometry3D(); var p = new[] { new Point3D(b.X,b.Y,b.Z),new Point3D(b.X+b.SizeX,b.Y,b.Z),new Point3D(b.X+b.SizeX,b.Y+b.SizeY,b.Z),new Point3D(b.X,b.Y+b.SizeY,b.Z),
                new Point3D(b.X,b.Y,b.Z+b.SizeZ),new Point3D(b.X+b.SizeX,b.Y,b.Z+b.SizeZ),new Point3D(b.X+b.SizeX,b.Y+b.SizeY,b.Z+b.SizeZ),new Point3D(b.X,b.Y+b.SizeY,b.Z+b.SizeZ) };
            foreach (var f in new[] { new[]{0,3,2,1},new[]{4,5,6,7},new[]{0,1,5,4},new[]{3,7,6,2},new[]{0,4,7,3},new[]{1,2,6,5} })
            { Triangle(m,p[f[0]],p[f[1]],p[f[2]]); Triangle(m,p[f[0]],p[f[2]],p[f[3]]); }
            return m;
        }
    }
}
