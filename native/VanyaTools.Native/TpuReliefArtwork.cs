using System;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VanyaTools.Native
{
    internal static class TpuReliefArtwork
    {
        internal static TpuReliefSource Prepare(BitmapSource image, double maxWidthMm, double maxHeightMm)
        {
            if (image == null) throw new ArgumentException("Выберите рисунок из CorelDRAW или из файла.");
            if (!(maxWidthMm >= 1 && maxWidthMm <= 5000 && maxHeightMm >= 1 && maxHeightMm <= 5000))
                throw new ArgumentException("Размер поля должен быть от 1 до 5000 мм.");
            int w = image.PixelWidth, h = image.PixelHeight;
            if (w < 2 || h < 2 || (long)w * h > 16000000)
                throw new InvalidDataException("Для рельефа нужен рисунок до 16 Мп со сторонами от 2 пикселей.");
            if (image.Format != PixelFormats.Bgra32)
                image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            double scale = Math.Min(maxWidthMm / w, maxHeightMm / h);
            var source = new TpuReliefSource
            {
                FromArtwork = true, Registered = true, Alignment = 1,
                Width = w, Height = h, WidthMm = w * scale, HeightMm = h * scale,
                Color = new byte[4 * w * h], White = new byte[w * h], Clear = new byte[w * h],
                FullRectangle = true
            };
            image.CopyPixels(source.Color, w * 4, 0);
            bool visible = false;
            var histogram = new int[32768];
            int best = 0;
            for (int p = 0; p < w * h; p++)
            {
                byte alpha = source.Color[4 * p + 3];
                if (alpha == 0) { source.FullRectangle = false; continue; }
                visible = true;
                int i = 4 * p;
                byte r = source.Color[i + 2], g = source.Color[i + 1], b = source.Color[i];
                int bin = (r >> 3) * 1024 + (g >> 3) * 32 + (b >> 3);
                int weight = histogram[bin] += alpha >= 128 ? 2 : 1;
                if (weight > best)
                {
                    best = weight;
                    source.FieldColor = Color.FromRgb(r,g,b);
                }
                // Keep a binary support mask for distance and blur. Apply fractional
                // coverage once, separately, to each printed plate.
                source.White[p] = 255;
                source.Clear[p] = alpha;
            }
            if (!visible) throw new InvalidDataException("Весь рисунок прозрачен.");
            return source;
        }

        internal static TpuReliefSettings Defaults(TpuReliefSource source) =>
            new TpuReliefSettings { Texture = 0, ArtworkMode = 3,
                WhiteBasePercent = 20, EdgeBevelMm = .35, SmoothMm = .04 };

        internal static float[] Surface(TpuReliefSource source, TpuReliefSettings settings,
            int radius, CancellationToken cancel, out byte[] varnish)
        {
            int w = source.Width, h = source.Height;
            bool patch = settings.ArtworkMode == 3;
            bool contour = settings.ArtworkMode == 0 || patch;
            byte[] raised = patch ? Features(source, settings, cancel) : source.White;
            varnish = patch && settings.AccentClear ? raised : source.Clear;
            float[] values = contour ? TpuReliefThreads.EdgeDistance(raised, w, h, cancel) : new float[w * h];
            double bevelPx = settings.EdgeBevelMm * w / source.WidthMm;
            for (int y = 0; y < h; y++)
            {
                cancel.ThrowIfCancellationRequested();
                for (int p = y * w; p < (y + 1) * w; p++)
                {
                    if (raised[p] <= 5) continue;
                    if (contour)
                    {
                        double u = bevelPx > 0 ? Math.Min(1, (values[p] - .5) / bevelPx) : 1;
                        values[p] = (float)Math.Sqrt(u * (2 - u));
                    }
                    else
                    {
                        int i = p * 4;
                        float tone = (77 * source.Color[i + 2] + 150 * source.Color[i + 1] + 29 * source.Color[i]) / 65280f;
                        values[p] = settings.ArtworkMode == 1 ? tone : 1 - tone;
                    }
                }
            }
            return radius == 0 ? values : TpuReliefThreads.MaskedBlur(values, source.White, w, h, radius, cancel);
        }

        private static byte[] Features(TpuReliefSource source, TpuReliefSettings settings, CancellationToken cancel)
        {
            // The field keeps the WHITE floor. Raise the perimeter and all
            // markings that differ from the selected field color, even dark ones.
            int w = source.Width, h = source.Height;
            double rim = settings.RimMm * w / source.WidthMm;
            float[] edge = rim > 0 ? TpuReliefThreads.EdgeDistance(source.White, w, h, cancel) : null;
            var features = new byte[w * h];
            var field = source.FieldColor;
            for (int y = 0; y < h; y++)
            {
                cancel.ThrowIfCancellationRequested();
                for (int p = y * w; p < (y + 1) * w; p++)
                {
                    if (source.White[p] == 0) continue;
                    int i = p * 4;
                    int delta = Math.Max(Math.Abs(source.Color[i] - field.B),
                        Math.Max(Math.Abs(source.Color[i+1] - field.G), Math.Abs(source.Color[i+2] - field.R)));
                    if (delta >= settings.FieldTolerance || (edge != null && edge[p] - .5 <= rim))
                        features[p] = source.Color[i + 3];
                }
            }
            return features;
        }
    }
}
