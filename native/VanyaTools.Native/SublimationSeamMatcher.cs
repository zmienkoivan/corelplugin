using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VanyaTools.Native
{
    // The model supplies the artwork; seam registration is a local geometric step.
    // A donor's printed extension beyond its stitch line continues into the receiver.
    internal static class SublimationSeamMatcher
    {
        internal sealed class Result
        {
            public Dictionary<string, string> Panels = new Dictionary<string, string>();
            public string ProofPath, ReportPath;
        }

        private sealed class Raster
        {
            public int Width, Height;
            public double MmWidth, MmHeight;
            public byte[] Pixels;
            public static Raster Read(string path, SublimationPatternPiece piece)
            {
                BitmapSource bitmap = AiPrintTab.Bitmap(path);
                if (bitmap.PixelWidth != (int)Math.Round(piece.Width * 300.0 / 25.4) || bitmap.PixelHeight != (int)Math.Round(piece.Height * 300.0 / 25.4))
                    throw new InvalidDataException("Размер принта не соответствует лекалу при 300 dpi: " + SublimationTemplate.PartName(piece.Id));
                var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
                var pixels = new byte[checked(converted.PixelWidth * converted.PixelHeight * 4)];
                converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
                return new Raster { Width = converted.PixelWidth, Height = converted.PixelHeight, Pixels = pixels,
                    MmWidth = piece.Width, MmHeight = piece.Height };
            }
            public BitmapSource Bitmap()
            { return BitmapSource.Create(Width, Height, 300, 300, PixelFormats.Bgra32, null, Pixels, Width * 4); }
            public double Color(Point p, int channel)
            {
                double x = Math.Max(0, Math.Min(Width - 1, p.X / MmWidth * Width - 0.5));
                double y = Math.Max(0, Math.Min(Height - 1, p.Y / MmHeight * Height - 0.5));
                int x0 = (int)x, y0 = (int)y, x1 = Math.Min(Width - 1, x0 + 1), y1 = Math.Min(Height - 1, y0 + 1);
                double sx = x - x0, sy = y - y0;
                return (Pixels[(y0 * Width + x0) * 4 + channel] * (1 - sx) + Pixels[(y0 * Width + x1) * 4 + channel] * sx) * (1 - sy) +
                    (Pixels[(y1 * Width + x0) * 4 + channel] * (1 - sx) + Pixels[(y1 * Width + x1) * 4 + channel] * sx) * sy;
            }
        }

        public static Result Match(SublimationTemplate template, Dictionary<string, string> rawPanels,
            string directory, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            template.Validate(); Directory.CreateDirectory(directory);
            foreach (string id in SublimationTemplate.Ids)
                if (!rawPanels.ContainsKey(id) || !Ready(rawPanels[id])) throw new InvalidDataException("Не готов принт: " + SublimationTemplate.PartName(id));
            string signature = Signature(template, rawPanels);
            string marker = Path.Combine(directory, "matched-complete.txt");
            var result = new Result { ProofPath = Path.Combine(directory, "seam-proof.png"), ReportPath = Path.Combine(directory, "seam-report.txt") };
            foreach (string id in SublimationTemplate.Ids) result.Panels[id] = Path.Combine(directory, "print-" + id + "-300dpi.png");
            if (Ready(marker) && File.ReadAllText(marker) == signature && result.Panels.Values.All(Ready) && Ready(result.ProofPath) && Ready(result.ReportPath)) return result;
            if (File.Exists(marker)) File.Delete(marker);
            var aligned = new Dictionary<string, string>();
            foreach (string id in template.Order())
            {
                cancellation.ThrowIfCancellationRequested();
                var piece = template.Piece(id);
                Raster target = Raster.Read(rawPanels[id], piece);
                var incoming = template.Seams.Where(s => s.B.Part == id).OrderBy(s => s.A.Part == id ? 1 : 0).ToArray();
                float[] nearest = incoming.Length == 0 ? null : Enumerable.Repeat(Single.PositiveInfinity, target.Width * target.Height).ToArray();
                string path = Path.Combine(directory, "aligned-" + id + ".png");
                foreach (var group in incoming.GroupBy(s => s.A.Part))
                {
                    cancellation.ThrowIfCancellationRequested();
                    Raster donor;
                    if (group.Key == id)
                    {
                        Save(target.Bitmap(), path);
                        donor = Raster.Read(path, piece);
                    }
                    else donor = Raster.Read(aligned[group.Key], template.Piece(group.Key));
                    foreach (var seam in group)
                        Apply(target, donor, piece, template.Piece(group.Key), seam, template.MatchBand,
                            template.PrintBleed, nearest, cancellation);
                }
                Save(target.Bitmap(), path); aligned[id] = path;
                Mask(target, piece, template.PrintBleed, result.Panels[id]);
            }
            cancellation.ThrowIfCancellationRequested();
            Proof(template, aligned, result, cancellation);
            File.WriteAllText(marker + ".tmp", signature);
            if (File.Exists(marker)) File.Replace(marker + ".tmp", marker, null); else File.Move(marker + ".tmp", marker);
            return result;
        }

        private static void Apply(Raster target, Raster donor, SublimationPatternPiece receiving,
            SublimationPatternPiece master, SublimationSeam seam, double band, double bleed, float[] nearest, CancellationToken cancellation)
        {
            double length = SublimationSeamPath.Length(receiving.Stitch, seam.B);
            var fractions = new List<double>(); int count = Math.Max(1, (int)Math.Ceiling(length));
            for (int i = 0; i <= count; i++) fractions.Add((double)i / count);
            // Include corners exactly, so the strips do not cut across concave corners.
            double along = 0, perimeter = SublimationSeamPath.Perimeter(receiving.Stitch);
            double span = length / perimeter;
            for (int i = 0; i < receiving.Stitch.Count; i++)
            {
                double relative = seam.B.Forward ? SublimationSeamPath.Wrap(along / perimeter - seam.B.Start) : SublimationSeamPath.Wrap(seam.B.Start - along / perimeter);
                if (relative > 0.000001 && relative < span - 0.000001) fractions.Add(relative / span);
                along += (receiving.Stitch[(i + 1) % receiving.Stitch.Count].Point() - receiving.Stitch[i].Point()).Length;
            }
            along = 0; perimeter = SublimationSeamPath.Perimeter(master.Stitch);
            span = SublimationSeamPath.Length(master.Stitch, seam.A) / perimeter;
            for (int i = 0; i < master.Stitch.Count; i++)
            {
                double relative = seam.A.Forward ? SublimationSeamPath.Wrap(along / perimeter - seam.A.Start) : SublimationSeamPath.Wrap(seam.A.Start - along / perimeter);
                if (relative > 0.000001 && relative < span - 0.000001) fractions.Add(relative / span);
                along += (master.Stitch[(i + 1) % master.Stitch.Count].Point() - master.Stitch[i].Point()).Length;
            }
            fractions = fractions.Distinct().OrderBy(u => u).ToList();
            double outside = receiving.MaximumAllowance() + bleed + 1;
            for (int segment = 0; segment < fractions.Count - 1; segment++)
            {
                cancellation.ThrowIfCancellationRequested();
                double u0 = fractions[segment], u1 = fractions[segment + 1];
                Point b0 = SublimationSeamPath.At(receiving.Stitch, SublimationSeamPath.Fraction(seam.B, u0)).Position;
                Point b1 = SublimationSeamPath.At(receiving.Stitch, SublimationSeamPath.Fraction(seam.B, u1)).Position;
                if ((b1 - b0).Length < 0.000001) continue;
                Vector bn0 = Normal(receiving.Stitch, SublimationSeamPath.Fraction(seam.B, u0));
                Vector bn1 = Normal(receiving.Stitch, SublimationSeamPath.Fraction(seam.B, u1));
                var a0 = SublimationSeamPath.At(master.Stitch, SublimationSeamPath.Fraction(seam.A, u0));
                var a1 = SublimationSeamPath.At(master.Stitch, SublimationSeamPath.Fraction(seam.A, u1));
                Vector an0 = Normal(master.Stitch, SublimationSeamPath.Fraction(seam.A, u0));
                Vector an1 = Normal(master.Stitch, SublimationSeamPath.Fraction(seam.A, u1));
                // Shared vertex normals close the wedges between curved strip segments.
                // Splitting at the stitch line preserves its exact correspondence.
                Quad(target, donor, new[] { b0, b1, b1 + bn1 * band, b0 + bn0 * band },
                    new[] { a0.Position, a1.Position, a1.Position - an1 * band, a0.Position - an0 * band }, 0, band, band, nearest);
                Quad(target, donor, new[] { b0 - bn0 * outside, b1 - bn1 * outside, b1, b0 },
                    new[] { a0.Position + an0 * outside, a1.Position + an1 * outside, a1.Position, a0.Position }, -outside, 0, band, nearest);
            }
        }

        private static Vector Normal(IList<SublimationPoint> points, double fraction)
        {
            double step = 0.25 / SublimationSeamPath.Perimeter(points);
            var sample = SublimationSeamPath.At(points, fraction);
            Vector tangent = SublimationSeamPath.At(points, fraction + step).Position - SublimationSeamPath.At(points, fraction - step).Position;
            if (tangent.Length < 0.000001) return sample.Inward;
            tangent.Normalize(); var normal = new Vector(-tangent.Y, tangent.X);
            return Vector.Multiply(normal, sample.Inward) >= 0 ? normal : -normal;
        }

        private static void Quad(Raster target, Raster donor, Point[] quad, Point[] source,
            double d0, double d1, double band, float[] nearest)
        {
            double px = target.MmWidth / target.Width, py = target.MmHeight / target.Height;
            int yMin = Math.Max(0, (int)Math.Floor(quad.Min(p => p.Y) / py)), yMax = Math.Min(target.Height - 1, (int)Math.Ceiling(quad.Max(p => p.Y) / py));
            Vector edge1 = quad[1] - quad[0], edge2 = quad[2] - quad[0], edge3 = quad[3] - quad[0];
            double detA = Cross(edge1, edge2), detB = Cross(edge2, edge3);
            for (int y = yMin; y <= yMax; y++)
            {
                double mmY = (y + 0.5) * py, min = Double.PositiveInfinity, max = Double.NegativeInfinity;
                for (int k = 0; k < 4; k++)
                {
                    Point q0 = quad[k], q1 = quad[(k + 1) % 4];
                    if ((q0.Y <= mmY && q1.Y > mmY) || (q1.Y <= mmY && q0.Y > mmY))
                    { double x = q0.X + (mmY - q0.Y) / (q1.Y - q0.Y) * (q1.X - q0.X); min = Math.Min(min, x); max = Math.Max(max, x); }
                }
                if (Double.IsInfinity(min)) continue;
                int xMin = Math.Max(0, (int)Math.Ceiling(min / px - 0.5)), xMax = Math.Min(target.Width - 1, (int)Math.Floor(max / px - 0.5));
                for (int x = xMin; x <= xMax; x++)
                {
                    Vector offset = new Point((x + 0.5) * px, mmY) - quad[0];
                    Point sample; double distance;
                    double u = Math.Abs(detA) > 0.00000001 ? Cross(offset, edge2) / detA : -1;
                    double v = Math.Abs(detA) > 0.00000001 ? Cross(edge1, offset) / detA : -1;
                    if (u >= -0.000001 && v >= -0.000001 && u + v <= 1.000001)
                    {
                        sample = source[0] + (source[1] - source[0]) * u + (source[2] - source[0]) * v;
                        distance = d0 + (d1 - d0) * v;
                    }
                    else
                    {
                        u = Math.Abs(detB) > 0.00000001 ? Cross(offset, edge3) / detB : -1;
                        v = Math.Abs(detB) > 0.00000001 ? Cross(edge2, offset) / detB : -1;
                        if (u < -0.000001 || v < -0.000001 || u + v > 1.000001) continue;
                        sample = source[0] + (source[2] - source[0]) * u + (source[3] - source[0]) * v;
                        distance = d0 + (d1 - d0) * (u + v);
                    }
                    int index = y * target.Width + x;
                    if (Math.Abs(distance) >= nearest[index]) continue;
                    nearest[index] = (float)Math.Abs(distance);
                    double fade = Math.Max(0, Math.Min(1, (band - distance) / Math.Max(1, band - Math.Min(3, band / 3))));
                    double alpha = distance <= 0 ? 1 : fade * fade * (3 - 2 * fade);
                    for (int channel = 0; channel < 3; channel++)
                        target.Pixels[index * 4 + channel] = (byte)Math.Round(target.Pixels[index * 4 + channel] * (1 - alpha) + donor.Color(sample, channel) * alpha);
                    target.Pixels[index * 4 + 3] = 255;
                }
            }
        }
        private static double Cross(Vector a, Vector b) { return a.X * b.Y - a.Y * b.X; }

        private static void Mask(Raster raster, SublimationPatternPiece piece, double bleed, string path)
        {
            Geometry mask = SublimationPatternPiece.GeometryFor(piece.Cut);
            if (bleed > 0) mask = Geometry.Combine(mask, mask.GetWidenedPathGeometry(new Pen(Brushes.Black, bleed * 2)), GeometryCombineMode.Union, null);
            double dipPerMm = 96.0 / 25.4;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(dipPerMm, dipPerMm)); dc.PushClip(mask);
                dc.DrawImage(raster.Bitmap(), new Rect(0, 0, piece.Width, piece.Height)); dc.Pop(); dc.Pop();
            }
            var result = new RenderTargetBitmap(raster.Width, raster.Height, 300, 300, PixelFormats.Pbgra32);
            result.Render(visual); Save(result, path);
        }

        public static void Guide(SublimationPatternPiece piece, string path)
        {
            double scale = Math.Min(900.0 / piece.Width, 900.0 / piece.Height);
            int width = Math.Max(64, (int)Math.Ceiling(piece.Width * scale)), height = Math.Max(64, (int)Math.Ceiling(piece.Height * scale));
            var visual = new DrawingVisual(); using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height)); dc.PushTransform(new ScaleTransform(scale, scale));
                dc.DrawGeometry(Brushes.LightGray, new Pen(Brushes.Black, 1 / scale), SublimationPatternPiece.GeometryFor(piece.Cut));
                dc.DrawGeometry(null, new Pen(Brushes.SteelBlue, 1 / scale) { DashStyle = DashStyles.Dash }, SublimationPatternPiece.GeometryFor(piece.Stitch));
                double x = piece.Width / 2; var pen = new Pen(Brushes.Black, 1.5 / scale);
                dc.DrawLine(pen, new Point(x, 20), new Point(x, 8)); dc.DrawLine(pen, new Point(x, 8), new Point(x - 3, 12));
                dc.DrawLine(pen, new Point(x, 8), new Point(x + 3, 12)); dc.Pop();
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual); Save(bitmap, path);
        }

        private static void Proof(SublimationTemplate template, Dictionary<string, string> files, Result result, CancellationToken cancellation)
        {
            const int width = 1100, strip = 124, header = 34, row = strip + header + 14;
            var pixels = new byte[width * row * template.Seams.Count * 4];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = 255;
            var report = new StringBuilder("КОНТРОЛЬ СТЫКОВ · " + template.Name + "\r\n\r\n" +
                "Каждая полоса: образец сверху, подгоняемая деталь снизу. Середина — линия стачивания. " +
                "Начало 1 слева, конец 2 справа. Проверьте продолжение линий и переход к остальному рисунку. " +
                "При посадке и растяжении ткани фактическое совмещение требует проверки пробного пошива.\r\n\r\n");
            var labels = new List<string>();
            for (int i = 0; i < template.Seams.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested(); var seam = template.Seams[i];
                var aPiece = template.Piece(seam.A.Part); var bPiece = template.Piece(seam.B.Part);
                Raster a = Raster.Read(files[seam.A.Part], aPiece), b = Raster.Read(files[seam.B.Part], bPiece);
                double error = 0, maximum = 0;
                for (int x = 0; x < width; x++)
                {
                    double u = (x + 0.5) / width;
                    var sa = SublimationSeamPath.At(aPiece.Stitch, SublimationSeamPath.Fraction(seam.A, u));
                    var sb = SublimationSeamPath.At(bPiece.Stitch, SublimationSeamPath.Fraction(seam.B, u));
                    double delta = Enumerable.Range(0, 3).Average(c => Math.Abs(a.Color(sa.Position, c) - b.Color(sb.Position, c)));
                    error += delta; maximum = Math.Max(maximum, delta);
                    for (int y = 0; y < strip; y++)
                    {
                        double distance = Math.Abs(y - (strip - 1) / 2.0) / (strip / 2) * Math.Min(template.MatchBand, 12);
                        Raster source = y < strip / 2 ? a : b;
                        Point p = y < strip / 2 ? sa.Position + sa.Inward * distance : sb.Position + sb.Inward * distance;
                        int index = ((i * row + header + y) * width + x) * 4;
                        for (int c = 0; c < 3; c++) pixels[index + c] = (byte)Math.Round(source.Color(p, c));
                    }
                }
                string label = seam.Name + " · " + SublimationTemplate.PartName(seam.A.Part) + " → " + SublimationTemplate.PartName(seam.B.Part) +
                    " · RGB Δ ср. " + (error / width).ToString("0.0", CultureInfo.InvariantCulture) + ", макс. " + maximum.ToString("0.0", CultureInfo.InvariantCulture);
                labels.Add(label); report.AppendLine(label);
            }
            var background = BitmapSource.Create(width, row * template.Seams.Count, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            var visual = new DrawingVisual(); using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(background, new Rect(0, 0, width, row * template.Seams.Count));
                for (int i = 0; i < labels.Count; i++) dc.DrawText(new FormattedText(labels[i], CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 14, Brushes.Black, 1), new Point(8, i * row + 7));
            }
            var proof = new RenderTargetBitmap(width, row * template.Seams.Count, 96, 96, PixelFormats.Pbgra32); proof.Render(visual);
            Save(proof, result.ProofPath); File.WriteAllText(result.ReportPath, report.ToString(), new UTF8Encoding(true));
        }

        private static string Signature(SublimationTemplate template, Dictionary<string, string> files)
        {
            using (var hash = SHA256.Create())
            {
                string content = "seam-matcher-v3\n" + template.ToJson();
                foreach (string id in SublimationTemplate.Ids) using (var stream = File.OpenRead(files[id])) content += "\n" + id + Convert.ToBase64String(hash.ComputeHash(stream));
                return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(content)));
            }
        }
        private static bool Ready(string path) { return File.Exists(path) && new FileInfo(path).Length > 0; }
        private static void Save(BitmapSource bitmap, string path)
        {
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(path + ".tmp")) encoder.Save(stream);
            if (File.Exists(path)) File.Replace(path + ".tmp", path, null); else File.Move(path + ".tmp", path);
        }
    }
}
