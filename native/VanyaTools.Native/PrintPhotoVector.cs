using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;

namespace VanyaTools.Native
{
    internal sealed class PrintLine
    {
        internal Rect Box;
        internal string Text,Font;
        internal Color Color;
        internal bool Arc;
        internal double Inset;
        private const double HalfAngle=Math.PI/3, Inner=.85;
        private double RadiusX=>Box.Width/(2*Math.Sin(HalfAngle));
        private double RadiusY=>Box.Height/(1-Inner*Math.Cos(HalfAngle));
        internal bool Replaces(double x,double y)
        {
            if(!Arc)return true;
            double dx=(x-Box.X-Box.Width/2)/RadiusX,dy=(y-Box.Bottom+RadiusY)/RadiusY;
            return dx*dx+dy*dy>=(Inner-.025)*(Inner-.025);
        }
        internal Geometry Shape()
        {
            var face=new Typeface(new FontFamily(Font),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal);
            var text=new FormattedText(Text,CultureInfo.GetCultureInfo("ru-RU"),FlowDirection.LeftToRight,
                face,100,Brushes.Black,1.0);
            var outline=text.BuildGeometry(new Point());
            Rect bounds=outline.Bounds;
            if(bounds.IsEmpty || bounds.Width<=0 || bounds.Height<=0)throw new ArgumentException("В строке нет печатных знаков.");
            if(Arc)
            {
                Point Map(Point p)
                {
                    double angle=HalfAngle*(2*(p.X-bounds.X)/bounds.Width-1);
                    double r=Inner+(1-Inner)*(p.Y-bounds.Y)/bounds.Height;
                    return new Point(Box.X+Box.Width/2+r*RadiusX*Math.Sin(angle),Box.Bottom+RadiusY*(r*Math.Cos(angle)-1));
                }
                var curved=new PathGeometry();
                foreach(var f in outline.GetFlattenedPathGeometry(.15,ToleranceType.Absolute).Figures)
                {
                    var target=new PathFigure{StartPoint=Map(f.StartPoint),IsClosed=true};
                    var edge=new PolyLineSegment();
                    foreach(var seg in f.Segments)
                    {
                        if(seg is PolyLineSegment poly)foreach(var p in poly.Points)edge.Points.Add(Map(p));
                        else if(seg is LineSegment line)edge.Points.Add(Map(line.Point));
                    }
                    target.Segments.Add(edge);
                    curved.Figures.Add(target);
                }
                curved.Freeze();return curved;
            }
            double inset=Math.Min(Inset,Math.Min(Box.Width,Box.Height)*.25);
            double sx=(Box.Width-2*inset)/bounds.Width,sy=(Box.Height-2*inset)/bounds.Height;
            outline.Transform=new MatrixTransform(sx,0,0,sy,Box.X+inset-bounds.X*sx,Box.Y+inset-bounds.Y*sy);
            outline.Freeze();
            return outline;
        }
    }

    // Text-only layout. Coordinates are tied to the rectified frame, not the original photo.
    internal static class PrintPhotoLayout
    {
        private static string Header(int w,int h) => "VanyaTools/1|"+w+"|"+h;
        internal static void Save(string path,int w,int h,IList<PrintLine> lines)
        {
            if(lines.Count>256)throw new ArgumentException("Для разметки доступно до 256 строк.");
            var data=new StringBuilder().AppendLine(Header(w,h));
            foreach(var item in lines)
            {
                if(item.Font.IndexOfAny(new[]{'|','\r','\n'})>=0 || item.Text.IndexOfAny(new[]{'\r','\n'})>=0)
                    throw new ArgumentException("Сохраняйте каждую строку отдельно и укажите имя шрифта без знака |.");
                data.Append(item.Box.ToString(CultureInfo.InvariantCulture)).Append('|')
                    .Append(item.Arc?"arc":"line").Append('|')
                    .Append(item.Inset.ToString("R",CultureInfo.InvariantCulture)).Append('|')
                    .Append(item.Color==Colors.White?"white":"black").Append('|')
                    .Append(item.Font).Append('|').AppendLine(item.Text);
            }
            File.WriteAllText(path,data.ToString(),new UTF8Encoding(true));
        }

        internal static List<PrintLine> Load(string path,int w,int h)
        {
            if(new FileInfo(path).Length>1024*1024)throw new ArgumentException("Слишком большой файл разметки.");
            string[] rows=File.ReadAllLines(path);
            if(rows.Length==0 || rows[0]!=Header(w,h))
                throw new ArgumentException($"Нужна разметка для кадра {w} × {h} px. Проверьте обрезку.");
            var result=new List<PrintLine>();
            for(int i=1;i<rows.Length;i++)
            {
                if(String.IsNullOrWhiteSpace(rows[i]))continue;
                string[] parts=rows[i].Split(new[]{'|'},6);
                var invalid=new ArgumentException("Проверьте строку "+(i+1)+" файла разметки.");
                if(result.Count>=256 || parts.Length!=6 ||
                    (parts[1]!="arc" && parts[1]!="line") || (parts[3]!="white" && parts[3]!="black") ||
                    !double.TryParse(parts[2],NumberStyles.Float,CultureInfo.InvariantCulture,out double inset) || !(inset>=0 && inset<=h) ||
                    String.IsNullOrWhiteSpace(parts[4]) || parts[4].Length>128 || parts[4].IndexOfAny(new[]{'/','\\',':','#'})>=0 ||
                    String.IsNullOrWhiteSpace(parts[5]) || parts[5].Length>500)throw invalid;
                Rect box;
                try{box=Rect.Parse(parts[0]);}catch(FormatException){throw invalid;}
                if(!(box.X>=0 && box.Y>=0 && box.Width>=2 && box.Height>=2 && box.Right<=w && box.Bottom<=h))throw invalid;
                result.Add(new PrintLine{Box=box,Arc=parts[1]=="arc",Inset=inset,Color=parts[3]=="white"?Colors.White:Colors.Black,
                    Font=parts[4],Text=parts[5]});
            }
            if(result.Count==0)throw new ArgumentException("Разметка не содержит строк.");
            return result;
        }
    }

    // One closed compound path per spot colour, plus an independent curve for each verified line.
    internal static class PrintPhotoVector
    {
        internal static string Build(BitmapSource image, IList<PrintLine> lines, int colors, double widthMm, CancellationToken token, bool whiteInk=false)
        {
            int w=image.PixelWidth,h=image.PixelHeight;
            if((long)w*h>18000000 || colors<1 || colors>8 || !(widthMm>0 && widthMm<=10000))
                throw new ArgumentException("Для SVG выберите до 18 Мп, 1–8 красок и ширину до 10000 мм.");
            var bgra=image.Format==PixelFormats.Bgra32?image:new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);
            var bytes=new byte[checked(w*h*4)];bgra.CopyPixels(bytes,w*4,0);
            bool alpha=false;
            for(int p=3;p<bytes.Length;p+=4)if(bytes[p]<128){alpha=true;break;}
            if(!alpha)throw new ArgumentException("Сначала отделите фон. Для фотографии на тёмной ткани используйте «Фото · выделить 4 угла» и режим краски.");
            foreach(var line in lines)
            {
                Rect r=line.Box;
                if(r.IsEmpty || r.Left<0 || r.Top<0 || r.Right>w+.001 || r.Bottom>h+.001 || r.Width<=0 || r.Height<=0)
                    throw new ArgumentException("Проверьте границы строк.");
                for(int y=(int)r.Top;y<Math.Min(h,(int)Math.Ceiling(r.Bottom));y++)
                    for(int x=(int)r.Left;x<Math.Min(w,(int)Math.Ceiling(r.Right));x++)
                        if(line.Replaces(x+.5,y+.5))bytes[(y*w+x)*4+3]=0;
            }

            // Weighted histogram avoids clustering millions of almost identical JPEG colours.
            var histogram=new Dictionary<int,Bin>();
            for(int p=0;p<bytes.Length;p+=4)
            {
                if((p&65535)==0)token.ThrowIfCancellationRequested();
                if(bytes[p+3]<128)continue;
                // Anti-aliased white on black can consume two palette entries and
                // displace small coloured details. Only merge it on explicit opt-in.
                if(whiteInk)
                {
                    int min=Math.Min(bytes[p],Math.Min(bytes[p+1],bytes[p+2]));
                    int max=Math.Max(bytes[p],Math.Max(bytes[p+1],bytes[p+2]));
                    if(max>=124 && max-min<=24)bytes[p]=bytes[p+1]=bytes[p+2]=255;
                }
                int key=Key(bytes,p);
                if(!histogram.TryGetValue(key,out var bin))histogram[key]=bin=new Bin();
                bin.Add(bytes[p+2],bytes[p+1],bytes[p],1);
            }
            if(histogram.Count==0 && lines.Count==0)throw new ArgumentException("Нет видимых пикселей.");
            var palette=Palette(histogram.Values.ToList(),colors);
            // Reuse a verified black/white lettering ink for a near-neutral
            // photographic shade, avoiding an extra grey plate from white ink.
            for(int i=0;i<palette.Length;i++)
            {
                var c=palette[i];
                int min=Math.Min(c.R,Math.Min(c.G,c.B)),max=Math.Max(c.R,Math.Max(c.G,c.B));
                if(max-min<=30 && min>=180 && (lines.Any(l=>l.Color==Colors.White) || (min>=235 && max-min<=8)))palette[i]=Colors.White;
                if(max<=48 && lines.Any(l=>l.Color==Colors.Black))palette[i]=Colors.Black;
            }
            var svg=new StringBuilder();
            using(var writer=XmlWriter.Create(svg,new XmlWriterSettings{OmitXmlDeclaration=true,Indent=false}))
            {
                const string ns="http://www.w3.org/2000/svg";
                writer.WriteStartElement("svg",ns);
                writer.WriteAttributeString("width",Number(widthMm)+"mm");
                writer.WriteAttributeString("height",Number(widthMm*h/w)+"mm");
                writer.WriteAttributeString("viewBox","0 0 "+w+" "+h);
                var mask=new bool[w*h];
                for(int i=0;i<palette.Length;i++)
                {
                    token.ThrowIfCancellationRequested();
                    int edges=0;
                    for(int j=0;j<mask.Length;j++)
                    {
                        mask[j]=bytes[j*4+3]>=128 && histogram[Key(bytes,j*4)].Index==i;
                        if((j%w==0?false:mask[j-1])!=mask[j])edges++;
                        if((j<w?false:mask[j-w])!=mask[j])edges++;
                        if(edges>350000)throw new ArgumentException("Слишком много мелких фрагментов для SVG. Упростите палитру или уменьшите кадр.");
                    }
                    var d=new StringBuilder();
                    foreach(var loop in AlphaMaskVectorizer.TraceOutline(mask,w,h,.72))
                    {
                        token.ThrowIfCancellationRequested();
                        var last=loop[loop.Length-1];
                        double start=Math.Min(.5,1.0/Math.Max(1,Math.Max(Math.Abs(last.X-loop[0].X),Math.Abs(last.Y-loop[0].Y))));
                        d.Append('M').Append(Number(loop[0].X+(last.X-loop[0].X)*start)).Append(' ').Append(Number(loop[0].Y+(last.Y-loop[0].Y)*start));
                        for(int j=0;j<loop.Length;j++)
                        {
                            var a=loop[j];var next=loop[(j+1)%loop.Length];
                            double fraction=Math.Min(.5,1.0/Math.Max(1,Math.Max(Math.Abs(a.X-next.X),Math.Abs(a.Y-next.Y))));
                            d.Append('Q').Append(a.X).Append(' ').Append(a.Y).Append(' ')
                                .Append(Number(a.X+(next.X-a.X)*fraction)).Append(' ').Append(Number(a.Y+(next.Y-a.Y)*fraction));
                            d.Append('L').Append(Number(next.X+(a.X-next.X)*fraction)).Append(' ').Append(Number(next.Y+(a.Y-next.Y)*fraction));
                        }
                        d.Append('Z');
                    }
                    if(d.Length>0)Path(writer,"ink-"+(i+1),palette[i],d.ToString(),null);
                }
                for(int i=0;i<lines.Count;i++)
                {
                    token.ThrowIfCancellationRequested();
                    var line=lines[i];
                    var shape=PathGeometry.CreateFromGeometry(line.Shape()).Clone();
                    // Serialize the transform explicitly; WPF path markup omits it.
                    var matrix=shape.Transform.Value;
                    shape.Transform=Transform.Identity;
                    string path=shape.ToString(CultureInfo.InvariantCulture);
                    if(path.StartsWith("F0")||path.StartsWith("F1"))path=path.Substring(2);
                    Path(writer,"line-"+(i+1),line.Color,path,line.Text,matrix);
                }
                writer.WriteEndElement();
            }
            return svg.ToString();
        }

        // Raster proof of the exact paths produced above. Never used to parse third-party files.
        internal static BitmapSource Preview(string svg,int width,int height,int maxSide)
        {
            double scale=(double)maxSide/Math.Max(width,height);
            return Rasterize(svg,width,height,(int)Math.Ceiling(width*scale),(int)Math.Ceiling(height*scale),96);
        }

        internal static BitmapSource PrintPng(string svg,int width,int height,double widthMm)
        {
            double w=Math.Round(widthMm*300/25.4),h=Math.Round(widthMm*300/25.4*height/width);
            if(!(w>=1 && h>=1 && w<=10000 && h<=10000 && w*h<=32000000))
                throw new ArgumentException("Для PNG при 300 ppi нужен размер от 1 до 10000 px по стороне и до 32 Мп. Измените ширину или сохраните SVG.");
            return Rasterize(svg,width,height,(int)w,(int)h,300);
        }

        private static BitmapSource Rasterize(string svg,int width,int height,int pixelsX,int pixelsY,double dpi)
        {
            var drawing=new DrawingVisual();
            var document=new XmlDocument{XmlResolver=null};
            document.LoadXml(svg);
            using(var dc=drawing.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(pixelsX*96.0/dpi/width,pixelsY*96.0/dpi/height));
                foreach(XmlElement path in document.GetElementsByTagName("path"))
                {
                    var g=Geometry.Parse(path.GetAttribute("d")).Clone();
                    string transform=path.GetAttribute("transform");
                    if(transform.Length>0)g.Transform=new MatrixTransform(Matrix.Parse(transform.Substring(7,transform.Length-8)));
                    var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(path.GetAttribute("fill")));
                    dc.DrawGeometry(brush,null,g);
                }
                dc.Pop();
            }
            var preview=new RenderTargetBitmap(pixelsX,pixelsY,dpi,dpi,PixelFormats.Pbgra32);
            preview.Render(drawing);preview.Freeze();return preview;
        }

        private static string Number(double n)=>n.ToString("0.######",CultureInfo.InvariantCulture);
        private static void Path(XmlWriter xml,string id,Color color,string data,string title,Matrix? transform=null)
        {
            xml.WriteStartElement("path","http://www.w3.org/2000/svg");
            xml.WriteAttributeString("id",id);
            xml.WriteAttributeString("fill",PrintRestorationRequest.Hex(color));
            xml.WriteAttributeString("fill-rule","evenodd");
            if(transform.HasValue)
            {
                var m=transform.Value;
                xml.WriteAttributeString("transform","matrix("+String.Join(" ",new[]{m.M11,m.M12,m.M21,m.M22,m.OffsetX,m.OffsetY}.Select(Number))+")");
            }
            xml.WriteAttributeString("d",data);
            // Nested title nodes produce extra non-curve entries in CorelDRAW 27.
            if(title!=null)xml.WriteAttributeString("aria-label",title);
            xml.WriteEndElement();
        }
        private static int Key(byte[] p,int i)=>(p[i]>>3)|((p[i+1]>>3)<<5)|((p[i+2]>>3)<<10);
        private sealed class Bin
        {
            private double r,g,b;
            internal int Count,Index;
            internal void Add(double red,double green,double blue,int count)
            {r+=red*count;g+=green*count;b+=blue*count;Count+=count;}
            internal Color Mean=>Color.FromRgb((byte)Math.Round(r/Count),(byte)Math.Round(g/Count),(byte)Math.Round(b/Count));
        }
        private static int Distance(Color a,Color b)
        {
            int r=a.R-b.R,g=a.G-b.G,blue=a.B-b.B;
            // Cloth shadows and edge mixing mostly change luminance. Give chroma
            // more weight so a small accent colour survives a limited palette.
            return r*r+g*g+blue*blue+3*((r-g)*(r-g)+(r-blue)*(r-blue)+(blue-g)*(blue-g));
        }
        private static Color[] Palette(List<Bin> bins,int count)
        {
            var seeds=new List<Color>();
            if(bins.Count==0)return seeds.ToArray();
            seeds.Add(bins.OrderByDescending(x=>x.Count).First().Mean);
            while(seeds.Count<Math.Min(count,bins.Count))
            {
                var next=bins.OrderByDescending(b=>Math.Sqrt(b.Count)*seeds.Min(c=>Distance(b.Mean,c))).First().Mean;
                if(seeds.Contains(next))break;
                seeds.Add(next);
            }
            for(int pass=0;pass<8;pass++)
            {
                var sums=seeds.Select(_=>new Bin()).ToArray();
                foreach(var bin in bins)
                {
                    Color c=bin.Mean;int best=0;
                    for(int j=1;j<seeds.Count;j++)if(Distance(c,seeds[j])<Distance(c,seeds[best]))best=j;
                    bin.Index=best;sums[best].Add(c.R,c.G,c.B,bin.Count);
                }
                for(int j=0;j<seeds.Count;j++)if(sums[j].Count>0)seeds[j]=sums[j].Mean;
            }
            return seeds.ToArray();
        }
    }
}
