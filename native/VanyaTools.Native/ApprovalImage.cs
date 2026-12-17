using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VanyaTools.Native
{
    // Compose only the clipboard image. The source selection and print exports
    // must never receive the watermark or the approval footer.
    internal static class ApprovalImage
    {
        private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
        private static readonly Typeface Face = new Typeface(new FontFamily("Segoe UI"),
            FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

        internal static BitmapSource Render(BitmapSource image, string caption)
        {
            bool footer = !String.IsNullOrWhiteSpace(caption);
            int width = footer ? Math.Max(1200, image.PixelWidth) : image.PixelWidth;
            int height = image.PixelHeight;
            var artwork = new Rect((width - image.PixelWidth) / 2, 0, image.PixelWidth, height);
            double fontSize = Math.Max(20, Math.Min(90, width * .018));
            double padding = Math.Max(18, fontSize * .7);
            FormattedText text = null;
            int outputHeight = height;
            if (footer)
            {
                text = new FormattedText(caption.ToUpper(Russian), Russian, FlowDirection.LeftToRight,
                    Face, fontSize, Brushes.Red, 1.0)
                {
                    MaxTextWidth = width - 2 * padding,
                    LineHeight = fontSize * 1.2
                };
                outputHeight = checked(height + (int)Math.Ceiling(text.Height + 2 * padding));
            }

            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
            {
                drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, outputHeight));
                drawing.DrawImage(image, artwork);
                drawing.DrawRectangle(Stripes(artwork), null, artwork);
                if (footer) drawing.DrawText(text, new Point(padding, height + padding));
            }
            var bitmap = new RenderTargetBitmap(width, outputHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }

        // Two staggered rows make one repeating tile. Absolute coordinates keep
        // the size independent of input DPI, footer height and white margins.
        private static Brush Stripes(Rect artwork)
        {
            double shortSide = Math.Min(artwork.Width, artwork.Height);
            double size = Math.Max(10, Math.Min(shortSide * .09,
                Math.Max(shortSide * .044, Math.Max(artwork.Width, artwork.Height) / 48)));
            var mark = new FormattedText("Ель Мерч", Russian, FlowDirection.LeftToRight,
                Face, size, Brushes.Black, 1.0).BuildGeometry(new Point());
            Rect bounds = mark.Bounds;
            double gap = size * 1.65;
            double w = bounds.Width + gap, step = size * 4.1;
            double h = step * 2;
            var ink = new SolidColorBrush(Color.FromArgb(59, 29, 42, 54));
            var halo = new Pen(new SolidColorBrush(Color.FromArgb(75, 255, 255, 255)), size * .046)
                { LineJoin = PenLineJoin.Round };
            var band = new SolidColorBrush(Color.FromArgb(12, 72, 87, 100));
            var tile = new DrawingGroup();
            using (var dc = tile.Open())
            {
                for (int row = 0; row < 2; row++)
                {
                    double y = step * (row + .5);
                    dc.DrawRectangle(band, null, new Rect(0, y - size * .78, w, size * 1.56));
                    double x = gap * (row == 0 ? .25 : .75);
                    dc.PushTransform(new TranslateTransform(x - bounds.Left, y - bounds.Top - bounds.Height / 2));
                    dc.DrawGeometry(ink, halo, mark);
                    dc.Pop();
                    double separator = row == 0 ? w - gap * .25 : gap * .25;
                    dc.DrawEllipse(ink, halo, new Point(separator, y), size * .067, size * .067);
                }
            }
            double cx = artwork.Left + artwork.Width / 2, cy = artwork.Top + artwork.Height / 2;
            var brush = new DrawingBrush(tile)
            {
                ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, w, h),
                ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(cx - w / 2 + gap * .25, cy - step / 2, w, h),
                TileMode = TileMode.Tile, Transform = new RotateTransform(-32, cx, cy)
            };
            brush.Freeze();
            return brush;
        }
    }
}
