using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media;

namespace VanyaTools.Native
{
    internal sealed class SublimationPoint
    {
        public double X, Y;
        public SublimationPoint() { }
        public SublimationPoint(double x, double y) { X = x; Y = y; }
        public Point Point() { return new Point(X, Y); }
    }

    internal sealed class SublimationNotchMark
    {
        public string Label, Boundary;
        public SublimationPoint Base, Tip;
        public List<SublimationPoint> Points = new List<SublimationPoint>();
        public List<string> Sources = new List<string>();
        public IList<SublimationPoint> DrawingPoints()
        { return Points.Count >= 2 ? Points : new List<SublimationPoint> { Base, Tip }; }
    }

    internal sealed class SublimationPatternNotch
    {
        public string Label;
        public SublimationPoint CutBase, StitchBase, CutTip, StitchTip;
        public double CutFraction, StitchFraction;
        public bool HasCutMark, HasStitchMark;
        public List<string> Sources = new List<string>();
    }

    internal sealed class SublimationPatternPiece
    {
        public string Id;
        public List<SublimationPoint> Source = new List<SublimationPoint>();
        public List<SublimationPoint> SourceStitch = new List<SublimationPoint>();
        public List<SublimationNotchMark> SourceNotches = new List<SublimationNotchMark>();
        public bool SourceIsStitch;
        public double Allowance = 7;
        public int QuarterTurns;
        public bool Mirror;
        public List<SublimationPoint> Cut = new List<SublimationPoint>();
        public List<SublimationPoint> Stitch = new List<SublimationPoint>();
        public List<SublimationNotchMark> NotchMarks = new List<SublimationNotchMark>();
        public List<SublimationPatternNotch> Notches = new List<SublimationPatternNotch>();
        public int Width, Height;
        public const double Margin = 30;

        public void Rebuild()
        {
            if (!SublimationTemplate.Ids.Contains(Id) || !Finite(Allowance) || Allowance < 0 || Allowance > 30 ||
                QuarterTurns < 0 || QuarterTurns > 3 || Source == null || Source.Count < 3 || Source.Count > 16000 ||
                Source.Any(p => p == null || !Finite(p.X) || !Finite(p.Y)) || SourceStitch == null || SourceStitch.Count > 16000 ||
                (SourceStitch.Count > 0 && (SourceStitch.Count < 3 || SourceIsStitch)) ||
                SourceStitch.Any(p => p == null || !Finite(p.X) || !Finite(p.Y)) || SourceNotches == null || SourceNotches.Count > 256)
                throw new InvalidDataException("Проверьте контур, поворот и припуск лекала.");
            SublimationNotchGeometry.ValidateMarks(SourceNotches, false, 0, 0);
            Geometry source = GeometryFor(Source.Select(Transform).ToList());
            if (source.GetArea() < 100 || source.Bounds.Width < 10 || source.Bounds.Height < 10)
                throw new InvalidDataException("Контур лекала слишком мал или имеет нулевую площадь.");
            Geometry cut = source, stitch = source;
            if (SourceStitch.Count > 0)
            {
                stitch = GeometryFor(SourceStitch.Select(Transform).ToList());
                if (stitch.GetArea() < 100 || stitch.GetArea() >= cut.GetArea() ||
                    SourceStitch.Select(Transform).Any(p => !cut.FillContains(p.Point(), 0.05, ToleranceType.Absolute)))
                    throw new InvalidDataException("Линия стачивания должна находиться внутри контура реза той же детали.");
            }
            else if (Allowance > 0)
            {
                var pen = new Pen(Brushes.Black, 2 * Allowance) { LineJoin = PenLineJoin.Round };
                Geometry rim = source.GetWidenedPathGeometry(pen, 0.05, ToleranceType.Absolute);
                if (SourceIsStitch) cut = Geometry.Combine(source, rim, GeometryCombineMode.Union, null, 0.05, ToleranceType.Absolute);
                else stitch = Geometry.Combine(source, rim, GeometryCombineMode.Exclude, null, 0.05, ToleranceType.Absolute);
            }
            Cut = Outline(cut); Stitch = Outline(stitch);
            double left = Cut.Min(p => p.X), top = Cut.Min(p => p.Y);
            double width = Cut.Max(p => p.X) - left, height = Cut.Max(p => p.Y) - top;
            Width = (int)Math.Ceiling(width + 2 * Margin); Height = (int)Math.Ceiling(height + 2 * Margin);
            long pixels = (long)Math.Round(Width * 300.0 / 25.4) * (long)Math.Round(Height * 300.0 / 25.4);
            long cutPixels = (long)Math.Round(width * 300.0 / 25.4) * (long)Math.Round(height * 300.0 / 25.4);
            if (Width > 1200 || Height > 1200 || pixels > 100000000 || cutPixels > 80000000)
                throw new InvalidDataException("Лекало превышает 80 Мп без полей или 100 Мп с полями при 300 dpi.");
            foreach (var p in Cut.Concat(Stitch)) { p.X += Margin - left; p.Y += Margin - top; }
            Func<SublimationPoint, SublimationPoint> placed = p => { var q = Transform(p); q.X += Margin - left; q.Y += Margin - top; return q; };
            NotchMarks = SourceNotches.Select(n => new SublimationNotchMark { Label = n.Label, Boundary = n.Boundary,
                Base = placed(n.Base), Tip = placed(n.Tip), Points = n.Points.Select(placed).ToList(), Sources = n.Sources.ToList() }).ToList();
            Notches = SublimationNotchGeometry.Build(Cut, Stitch, NotchMarks);
        }

        private SublimationPoint Transform(SublimationPoint p)
        {
            double x = Mirror ? -p.X : p.X, y = p.Y;
            for (int i = 0; i < QuarterTurns; i++) { double next = -y; y = x; x = next; }
            return new SublimationPoint(x, y);
        }

        public SublimationPatternNotch NotchNear(Point point, double maximumDistance)
        {
            return Notches.Where(n => (n.StitchBase.Point() - point).Length <= maximumDistance)
                .OrderBy(n => (n.StitchBase.Point() - point).LengthSquared).FirstOrDefault();
        }

        public double MaximumAllowance()
        {
            if (SourceStitch.Count == 0) return Allowance;
            // A conservative reach for filling through an explicitly supplied, nonuniform allowance.
            return Math.Max(Allowance, Cut.Max(p => SublimationNotchGeometry.DistanceTo(Stitch, p)));
        }

        public static bool Finite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }

        public static PathGeometry GeometryFor(IList<SublimationPoint> points)
        {
            if (points == null || points.Count < 3) throw new InvalidDataException("Контур лекала пуст.");
            var figure = new PathFigure { StartPoint = points[0].Point(), IsClosed = true, IsFilled = true };
            figure.Segments.Add(new PolyLineSegment(points.Skip(1).Select(p => p.Point()), true));
            return new PathGeometry(new[] { figure }, FillRule.Nonzero, null);
        }

        private static List<SublimationPoint> Outline(Geometry geometry)
        {
            var flat = geometry.GetOutlinedPathGeometry(0.08, ToleranceType.Absolute).GetFlattenedPathGeometry(0.08, ToleranceType.Absolute);
            var figures = flat.Figures.Where(f => f.IsClosed).ToArray();
            if (figures.Length != 1) throw new InvalidDataException("Припуск разделяет лекало или создаёт отверстия. Проверьте контур и уменьшите припуск.");
            var result = new List<SublimationPoint> { new SublimationPoint(figures[0].StartPoint.X, figures[0].StartPoint.Y) };
            foreach (var segment in figures[0].Segments)
            {
                if (segment is LineSegment line) result.Add(new SublimationPoint(line.Point.X, line.Point.Y));
                else if (segment is PolyLineSegment poly)
                    result.AddRange(poly.Points.Select(p => new SublimationPoint(p.X, p.Y)));
            }
            if ((result[0].Point() - result[result.Count - 1].Point()).Length < 0.001) result.RemoveAt(result.Count - 1);
            return result;
        }
    }

    internal sealed class SublimationSeamSide
    {
        public string Part;
        public double Start, End;
        public bool Forward = true;
        public string StartNotch, EndNotch;
    }

    internal sealed class SublimationSeam
    {
        public string Name;
        public SublimationSeamSide A = new SublimationSeamSide(), B = new SublimationSeamSide();
    }

    internal sealed class SublimationTemplate
    {
        public int Schema = 1;
        public string Id = Guid.NewGuid().ToString("N"), Name = "Новый комплект";
        public double MatchBand = 15, PrintBleed = 3;
        public List<SublimationPatternPiece> Pieces = new List<SublimationPatternPiece>();
        public List<SublimationSeam> Seams = new List<SublimationSeam>();
        public static readonly string[] Ids = { "front", "back", "right-sleeve", "left-sleeve" };
        public static string PartName(string id)
        {
            int i = Array.IndexOf(Ids, id);
            return i < 0 ? id : new[] { "Перед", "Спинка", "Правый рукав", "Левый рукав" }[i];
        }
        public SublimationPatternPiece Piece(string id) { return Pieces.Single(p => p.Id == id); }

        public void Validate(bool complete = true)
        {
            if (Schema != 1 || String.IsNullOrWhiteSpace(Name) || Name.Length > 120 || Pieces == null || Seams == null ||
                Pieces.Any(p => p == null || !Ids.Contains(p.Id)) || Pieces.GroupBy(p => p.Id).Any(g => g.Count() != 1) ||
                !SublimationPatternPiece.Finite(MatchBand) || MatchBand < 3 || MatchBand > 25 ||
                !SublimationPatternPiece.Finite(PrintBleed) || PrintBleed < 0 || PrintBleed > 10)
                throw new InvalidDataException("Неверные параметры шаблона комплекта.");
            foreach (var p in Pieces)
            {
                if (p.Cut == null || p.Stitch == null || p.Cut.Count < 3 || p.Stitch.Count < 3 ||
                    p.Cut.Count > 16000 || p.Stitch.Count > 16000 || p.Source == null || p.Source.Count < 3 || p.Source.Count > 16000 ||
                    p.Source.Any(q => q == null || !SublimationPatternPiece.Finite(q.X) || !SublimationPatternPiece.Finite(q.Y)) ||
                    !SublimationPatternPiece.Finite(p.Allowance) || p.Allowance < 0 || p.Allowance > 30 || p.QuarterTurns < 0 || p.QuarterTurns > 3 ||
                    p.Width < 20 || p.Height < 20 || p.Width > 1200 || p.Height > 1200 ||
                    p.Cut.Concat(p.Stitch).Any(q => q == null || !SublimationPatternPiece.Finite(q.X) || !SublimationPatternPiece.Finite(q.Y) ||
                        q.X < 0 || q.Y < 0 || q.X > p.Width || q.Y > p.Height) ||
                    p.SourceStitch == null || p.SourceStitch.Count > 16000 ||
                    (p.SourceStitch.Count > 0 && (p.SourceStitch.Count < 3 || p.SourceIsStitch)) ||
                    p.SourceStitch.Any(q => q == null || !SublimationPatternPiece.Finite(q.X) || !SublimationPatternPiece.Finite(q.Y)) ||
                    (long)Math.Round(p.Width * 300.0 / 25.4) * (long)Math.Round(p.Height * 300.0 / 25.4) > 100000000)
                    throw new InvalidDataException("Неверная геометрия лекала: " + PartName(p.Id));
                Rect cutBounds = SublimationPatternPiece.GeometryFor(p.Cut).Bounds;
                if ((long)Math.Round(cutBounds.Width * 300.0 / 25.4) * (long)Math.Round(cutBounds.Height * 300.0 / 25.4) > 80000000)
                    throw new InvalidDataException("Контур реза превышает 80 Мп при 300 dpi: " + PartName(p.Id));
                SublimationNotchGeometry.ValidateMarks(p.SourceNotches, false, 0, 0);
                SublimationNotchGeometry.ValidateMarks(p.NotchMarks, true, p.Width, p.Height);
                if (p.Notches == null || p.Notches.Count > 256 || p.Notches.Any(n => n == null || String.IsNullOrWhiteSpace(n.Label) || n.Label.Length > 64 ||
                    n.CutBase == null || n.StitchBase == null || !SublimationPatternPiece.Finite(n.CutFraction) || !SublimationPatternPiece.Finite(n.StitchFraction) ||
                    n.CutFraction < 0 || n.CutFraction >= 1 || n.StitchFraction < 0 || n.StitchFraction >= 1 ||
                    !SublimationPatternPiece.Finite(n.CutBase.X) || !SublimationPatternPiece.Finite(n.CutBase.Y) ||
                    !SublimationPatternPiece.Finite(n.StitchBase.X) || !SublimationPatternPiece.Finite(n.StitchBase.Y) ||
                    SublimationNotchGeometry.DistanceTo(p.Cut, n.CutBase) > 0.3 || SublimationNotchGeometry.DistanceTo(p.Stitch, n.StitchBase) > 0.3) ||
                    p.Notches.GroupBy(n => n.Label).Any(g => g.Count() > 1))
                    throw new InvalidDataException("Неверные надсечки лекала: " + PartName(p.Id));
            }
            if (complete && (Pieces.Count != 4 || Ids.Any(id => !Pieces.Any(p => p.Id == id))))
                throw new InvalidDataException("Назначьте перед, спинку и оба рукава.");
            if (Seams.Count > 60) throw new InvalidDataException("Слишком много парных швов.");
            foreach (var seam in Seams)
            {
                if (seam == null || String.IsNullOrWhiteSpace(seam.Name)) throw new InvalidDataException("Задайте название шва.");
                foreach (var side in new[] { seam.A, seam.B })
                {
                    if (side == null || !Pieces.Any(p => p.Id == side.Part) || !SublimationPatternPiece.Finite(side.Start) ||
                        !SublimationPatternPiece.Finite(side.End) || side.Start < 0 || side.Start >= 1 || side.End < 0 || side.End >= 1 ||
                        SublimationSeamPath.Length(Piece(side.Part).Stitch, side) < 5)
                        throw new InvalidDataException("Отметьте начало и конец шва: " + seam.Name);
                    foreach (var marker in new[] { Tuple.Create(side.StartNotch, side.Start), Tuple.Create(side.EndNotch, side.End) })
                        if (!String.IsNullOrEmpty(marker.Item1) && !Piece(side.Part).Notches.Any(n => n.Label == marker.Item1 &&
                            Math.Min(Math.Abs(n.StitchFraction - marker.Item2), 1 - Math.Abs(n.StitchFraction - marker.Item2)) < 0.0001))
                            throw new InvalidDataException("Шов «" + seam.Name + "» ссылается на изменённую надсечку. Назначьте точку заново.");
                }
                double a = SublimationSeamPath.Length(Piece(seam.A.Part).Stitch, seam.A);
                double b = SublimationSeamPath.Length(Piece(seam.B.Part).Stitch, seam.B);
                if (Math.Abs(a - b) > Math.Max(2, Math.Max(a, b) * 0.03))
                    throw new InvalidDataException("Шов «" + seam.Name + "»: длины " + N(a) + " и " + N(b) +
                        " мм различаются. Проверьте дугу или разбейте шов по контрольным точкам.");
                if (seam.A.Part == seam.B.Part && Overlap(seam.A, seam.B))
                    throw new InvalidDataException("Две стороны шва на одной детали перекрываются: " + seam.Name);
            }
            // Receiving arcs cannot be assigned twice: this would demand conflicting artwork.
            for (int i = 0; i < Seams.Count; i++) for (int j = i + 1; j < Seams.Count; j++)
                if (Seams[i].B.Part == Seams[j].B.Part && Overlap(Seams[i].B, Seams[j].B))
                    throw new InvalidDataException("Участок подгонки назначен двум швам: " + Seams[i].Name + " / " + Seams[j].Name);
            Order();
            if (complete && (Seams.Count == 0 || Ids.Any(id => !Seams.Any(s => s.A.Part == id || s.B.Part == id))))
                throw new InvalidDataException("Задайте парные швы для всех четырёх деталей. Совмещаются только назначенные участки.");
            if (complete)
            {
                var connected = new HashSet<string> { "front" };
                for (int i = 0; i < Pieces.Count; i++) foreach (var seam in Seams)
                {
                    if (connected.Contains(seam.A.Part)) connected.Add(seam.B.Part);
                    if (connected.Contains(seam.B.Part)) connected.Add(seam.A.Part);
                }
                if (connected.Count != 4) throw new InvalidDataException("Свяжите рукава с корпусом парными швами.");
            }
        }

        private static bool Overlap(SublimationSeamSide a, SublimationSeamSide b)
        {
            // Test interior samples in both directions; shared endpoints are allowed.
            Func<SublimationSeamSide, double, bool> inside = (s, t) => {
                double length = s.Forward ? SublimationSeamPath.Wrap(s.End - s.Start) : SublimationSeamPath.Wrap(s.Start - s.End);
                double d = s.Forward ? SublimationSeamPath.Wrap(t - s.Start) : SublimationSeamPath.Wrap(s.Start - t);
                return d > 0.00001 && d < length - 0.00001;
            };
            return Enumerable.Range(1, 99).Any(i => inside(b, SublimationSeamPath.Fraction(a, i / 100.0)) ||
                inside(a, SublimationSeamPath.Fraction(b, i / 100.0)));
        }

        public string[] Order()
        {
            var remaining = Pieces.Select(p => p.Id).ToList();
            var order = new List<string>();
            while (remaining.Count > 0)
            {
                string next = remaining.FirstOrDefault(id => !Seams.Any(s => s.B.Part == id && s.A.Part != id && remaining.Contains(s.A.Part)));
                if (next == null) throw new InvalidDataException("Связи швов образуют цикл. Выберите корпус образцом для рукавов и задавайте направление «образец → подгоняемая деталь».");
                order.Add(next); remaining.Remove(next);
            }
            return order.ToArray();
        }

        public static string N(double value) { return value.ToString("0.##", CultureInfo.InvariantCulture); }
        public string ToJson()
        {
            // Reflection field order can change after Corel's dynamic binder or a
            // serializer accesses a field. Stable JSON also gives stable cache keys.
            var serializer = Serializer();
            return Canonical(serializer.DeserializeObject(serializer.Serialize(this)), serializer);
        }
        private static string Canonical(object value, JavaScriptSerializer serializer)
        {
            var dictionary = value as Dictionary<string, object>;
            if (dictionary != null) return "{" + String.Join(",", dictionary.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => serializer.Serialize(p.Key) + ":" + Canonical(p.Value, serializer))) + "}";
            var list = value as IEnumerable;
            if (list != null && !(value is string)) return "[" + String.Join(",", list.Cast<object>().Select(p => Canonical(p, serializer))) + "]";
            return serializer.Serialize(value);
        }
        public static SublimationTemplate FromJson(string json)
        {
            var result = Serializer().Deserialize<SublimationTemplate>(json);
            if (result == null) throw new InvalidDataException("Шаблон пуст.");
            result.Validate(false); return result;
        }
        private static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = 8000000, RecursionLimit = 40 }; }
    }

    internal static class SublimationTemplateStore
    {
        public static string Root { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VanyaTools", "sublimation-templates"); } }
        public static void Save(SublimationTemplate template, string folder = null)
        {
            template.Validate();
            if (!Guid.TryParseExact(template.Id, "N", out _)) throw new InvalidDataException("Неверный идентификатор шаблона.");
            folder = folder ?? Root; Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, template.Id + ".json"), temporary = path + ".tmp";
            File.WriteAllText(temporary, template.ToJson());
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
        }
        public static List<SublimationTemplate> List(string folder = null)
        {
            var result = new List<SublimationTemplate>(); folder = folder ?? Root;
            if (!Directory.Exists(folder)) return result;
            foreach (string file in Directory.GetFiles(folder, "*.json"))
                try { var item = SublimationTemplate.FromJson(File.ReadAllText(file)); item.Validate(); result.Add(item); }
                catch (Exception ex) { Log.Error("Could not load sublimation template.", ex); }
            return result.OrderBy(p => p.Name).ToList();
        }
    }

    internal static class SublimationNotchGeometry
    {
        public static double DistanceTo(IList<SublimationPoint> ring, SublimationPoint point)
        { return (Project(ring, point).Point() - point.Point()).Length; }
        private static SublimationPoint Project(IList<SublimationPoint> ring, SublimationPoint point)
        {
            Point p = SublimationSeamPath.At(ring, SublimationSeamPath.Nearest(ring, point.Point())).Position;
            return new SublimationPoint(p.X, p.Y);
        }
        private static SublimationPoint Copy(SublimationPoint point)
        { return point == null ? null : new SublimationPoint(point.X, point.Y); }

        public static void ValidateMarks(List<SublimationNotchMark> marks, bool placed, int width, int height)
        {
            if (marks == null || marks.Count > 256 || marks.Any(m => m == null || (m.Boundary != "cut" && m.Boundary != "stitch") ||
                m.Base == null || m.Tip == null || m.Points == null || m.Points.Count == 1 || m.Points.Count > 64 ||
                m.Sources == null || m.Sources.Count > 64 || m.Sources.Any(s => s == null || s.Length > 256) ||
                (m.Label != null && m.Label.Length > 64) ||
                m.Points.Concat(new[] { m.Base, m.Tip }).Any(p => p == null || !SublimationPatternPiece.Finite(p.X) || !SublimationPatternPiece.Finite(p.Y) ||
                    (placed && (p.X < 0 || p.Y < 0 || p.X > width || p.Y > height)))))
                throw new InvalidDataException("Неверная геометрия надсечек лекала.");
        }

        public static List<SublimationPatternNotch> Build(IList<SublimationPoint> cut, IList<SublimationPoint> stitch,
            List<SublimationNotchMark> marks)
        {
            ValidateMarks(marks, false, 0, 0);
            var unique = new List<SublimationNotchMark>();
            foreach (var mark in marks)
            {
                var previous = unique.FirstOrDefault(m => m.Boundary == mark.Boundary &&
                    (m.Base.Point() - mark.Base.Point()).Length < 0.05 && (m.Tip.Point() - mark.Tip.Point()).Length < 0.05);
                if (previous == null) unique.Add(mark);
                else previous.Sources = previous.Sources.Concat(mark.Sources).Distinct().ToList();
            }
            marks.Clear(); marks.AddRange(unique);
            var cuts = unique.Where(m => m.Boundary == "cut").ToArray();
            var remaining = unique.Where(m => m.Boundary == "stitch").ToList();
            var pairs = new List<Tuple<SublimationNotchMark, SublimationNotchMark>>();
            foreach (var c in cuts)
            {
                var candidates = remaining.Select(s => new { Mark = s, Score = PairScore(c, s) }).Where(p => p.Score <= 1.5)
                    .OrderBy(p => p.Score).ToArray();
                SublimationNotchMark matched = null;
                if (candidates.Length > 0 && (candidates.Length == 1 || candidates[1].Score - candidates[0].Score > 0.02)) matched = candidates[0].Mark;
                if (matched != null) remaining.Remove(matched);
                pairs.Add(Tuple.Create(c, matched));
            }
            pairs.AddRange(remaining.Select(s => Tuple.Create<SublimationNotchMark, SublimationNotchMark>(null, s)));
            var result = new List<Tuple<SublimationPatternNotch, SublimationNotchMark, SublimationNotchMark>>();
            foreach (var pair in pairs)
            {
                var c = pair.Item1; var s = pair.Item2;
                var cutBase = Project(cut, c == null ? s.Base : c.Base);
                var stitchBase = Project(stitch, s == null ? c.Base : s.Base);
                var notch = new SublimationPatternNotch { Label = c?.Label ?? s?.Label, CutBase = cutBase, StitchBase = stitchBase,
                    CutTip = Copy(c?.Tip), StitchTip = Copy(s?.Tip), HasCutMark = c != null, HasStitchMark = s != null,
                    CutFraction = SublimationSeamPath.Nearest(cut, cutBase.Point()), StitchFraction = SublimationSeamPath.Nearest(stitch, stitchBase.Point()),
                    Sources = (c == null ? Enumerable.Empty<string>() : c.Sources).Concat(s == null ? Enumerable.Empty<string>() : s.Sources).Distinct().ToList() };
                result.Add(Tuple.Create(notch, c, s));
            }
            var used = new HashSet<string>(result.Where(p => !String.IsNullOrEmpty(p.Item1.Label)).Select(p => p.Item1.Label));
            int number = 1;
            foreach (var row in result.OrderBy(p => p.Item1.StitchFraction))
            {
                if (String.IsNullOrEmpty(row.Item1.Label))
                {
                    while (used.Contains("N" + number)) number++;
                    row.Item1.Label = "N" + number++; used.Add(row.Item1.Label);
                }
                if (row.Item2 != null) row.Item2.Label = row.Item1.Label;
                if (row.Item3 != null) row.Item3.Label = row.Item1.Label;
            }
            return result.OrderBy(p => p.Item1.StitchFraction).Select(p => p.Item1).ToList();
        }

        private static double PairScore(SublimationNotchMark cut, SublimationNotchMark stitch)
        {
            if (!String.IsNullOrEmpty(cut.Label) && !String.IsNullOrEmpty(stitch.Label) && cut.Label != stitch.Label) return Double.MaxValue;
            Vector a = cut.Tip.Point() - cut.Base.Point(), b = stitch.Tip.Point() - stitch.Base.Point();
            if (a.Length < 0.01 || b.Length < 0.01) return Double.MaxValue;
            a.Normalize(); b.Normalize(); Vector displacement = stitch.Base.Point() - cut.Base.Point();
            double lateral = Math.Abs(a.X * displacement.Y - a.Y * displacement.X), parallel = Math.Abs(Vector.Multiply(a, b));
            if (displacement.Length > 50 || parallel < 0.95 || lateral > 1) return Double.MaxValue;
            return lateral + (1 - parallel) * 10;
        }
    }

    internal static class SublimationSeamPath
    {
        internal struct Sample
        {
            public Point Position;
            public Vector Inward;
        }
        public static double Wrap(double t) { return t - Math.Floor(t); }
        public static double Fraction(SublimationSeamSide side, double u)
        {
            double span = side.Forward ? Wrap(side.End - side.Start) : Wrap(side.Start - side.End);
            return Wrap(side.Start + (side.Forward ? 1 : -1) * span * u);
        }
        public static double Perimeter(IList<SublimationPoint> points)
        { return Enumerable.Range(0, points.Count).Sum(i => (points[(i + 1) % points.Count].Point() - points[i].Point()).Length); }
        public static double Length(IList<SublimationPoint> points, SublimationSeamSide side)
        { return Perimeter(points) * (side.Forward ? Wrap(side.End - side.Start) : Wrap(side.Start - side.End)); }
        public static Sample At(IList<SublimationPoint> points, double fraction)
        {
            double distance = Wrap(fraction) * Perimeter(points), area = 0;
            for (int i = 0; i < points.Count; i++) area += points[i].X * points[(i + 1) % points.Count].Y - points[(i + 1) % points.Count].X * points[i].Y;
            for (int i = 0; i < points.Count; i++)
            {
                Point a = points[i].Point(), b = points[(i + 1) % points.Count].Point();
                Vector edge = b - a; double length = edge.Length;
                if (length > 0.000001 && (distance <= length || i == points.Count - 1))
                { edge /= length; return new Sample { Position = a + edge * distance, Inward = new Vector(-edge.Y, edge.X) * (area >= 0 ? 1 : -1) }; }
                distance -= length;
            }
            throw new InvalidDataException("Пустая линия стачивания.");
        }
        public static double Nearest(IList<SublimationPoint> points, Point position)
        {
            double best = Double.MaxValue, along = 0, found = 0, total = Perimeter(points);
            for (int i = 0; i < points.Count; i++)
            {
                Point a = points[i].Point(); Vector edge = points[(i + 1) % points.Count].Point() - a;
                double length = edge.Length;
                if (length < 0.000001) continue;
                double u = Math.Max(0, Math.Min(1, Vector.Multiply(position - a, edge) / edge.LengthSquared));
                double distance = (position - (a + edge * u)).LengthSquared;
                if (distance < best) { best = distance; found = along + u * length; }
                along += length;
            }
            return Wrap(found / total);
        }
    }
}
