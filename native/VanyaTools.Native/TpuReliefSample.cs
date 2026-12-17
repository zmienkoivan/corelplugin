using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VanyaTools.Native
{
    // At 50 mm the sample has 20 pixels per mm. It exercises a continuous
    // perimeter, isolated details, narrow knockouts and rounded letter edges.
    internal static class TpuReliefSample
    {
        internal static BitmapSource Create()
        {
            var art = new DrawingVisual();
            var gold = new SolidColorBrush(Color.FromRgb(255,182,51));
            var field = new SolidColorBrush(Color.FromRgb(15,48,70));
            var snow = new SolidColorBrush(Color.FromRgb(255,246,217));
            var ice = new SolidColorBrush(Color.FromRgb(61,205,192));
            var sun = new SolidColorBrush(Color.FromRgb(255,94,58));
            using (var dc = art.RenderOpen())
            {
                void Shape(Brush brush,string path) => dc.DrawGeometry(brush,null,Geometry.Parse(path));
                void Diamond(double x,double y,double size)
                {
                    dc.PushTransform(new TranslateTransform(x,y));
                    dc.PushTransform(new ScaleTransform(size,size));
                    Shape(gold,"M0,-1 L0.28,-0.28 1,0 0.28,0.28 0,1 -0.28,0.28 -1,0 -0.28,-0.28 Z");
                    dc.Pop();dc.Pop();
                }

                Shape(gold,"M500,0 Q756,0 1000,120 L1000,617 Q1000,993 500,1200 Q0,993 0,617 L0,120 Q244,0 500,0 Z");
                Shape(field,"M500,30 Q749,30 970,139 L970,617 Q970,968 500,1167 Q30,968 30,617 L30,139 Q251,30 500,30 Z");
                dc.DrawEllipse(sun,null,new Point(584,338),186,186);
                Diamond(208,262,47); Diamond(307,175,25); Diamond(822,242,31);
                Shape(field,"M75,637 L253,357 313,414 465,213 659,465 737,386 925,637 Z");
                Shape(ice,"M95,630 L253,404 306,456 169,630 Z");
                Shape(ice,"M664,511 L735,436 898,630 754,630 Z");
                Shape(snow,"M203,630 L465,268 733,630 641,630 552,503 502,519 453,445 382,531 362,502 274,630 Z");
                Shape(ice,"M342,630 L448,495 506,574 548,547 605,630 Z");
                Shape(gold,"M100,669 L900,669 893,690 107,690 Z");
                var text = new FormattedText("УРАЛ", CultureInfo.GetCultureInfo("ru-RU"), FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.Black,FontStretches.Normal),205,snow,1.0);
                var letters = text.BuildGeometry(new Point(0,0));
                var bounds = letters.Bounds;
                dc.PushTransform(new TranslateTransform(500 - bounds.X - bounds.Width/2,735-bounds.Y));
                dc.DrawGeometry(snow,null,letters);
                dc.Pop();
                Shape(ice,"M243,925 L368,925 500,993 632,925 757,925 500,1053 Z");
                Diamond(500,1101,23);
            }
            var bitmap = new RenderTargetBitmap(1000,1200,96,96,PixelFormats.Pbgra32);
            bitmap.Render(art);
            var result = new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);
            result.Freeze();
            return result;
        }
    }
}
