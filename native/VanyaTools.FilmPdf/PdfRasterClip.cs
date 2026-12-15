using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;

namespace VanyaTools.FilmPdf
{
    // Only the explicitly flattened color plane of a technical print job.
    // Corel writes it as a single rotated/scaled image and a grayscale SMask.
    // Replace that mask with one nonzero clip in the image's own coordinates.
    // The following spot operators, tint, overprint state and page stay intact.
    internal static class PdfRasterClip
    {
        private static PdfItem Value(PdfItem value) => value is PdfReference r ? r.Value : value;
        private static InvalidDataException Error(string reason) =>
            new InvalidDataException("Проверка растра с WHITE/CLEAR. "+reason);
        private static PdfDictionary Images(PdfPage page) =>
            Value(page.Resources.Elements["/XObject"]) as PdfDictionary ?? throw Error("Нет цветного растра.");
        private static void RequireSpots(PdfPage page,string[] expected)
        {
            if(!expected.Contains("WHITE") && !expected.Contains("CLEAR"))
                throw Error("Нет плашек WHITE или CLEAR для сведения.");
            var missing=new HashSet<string>(expected,StringComparer.Ordinal);
            var spaces=Value(page.Resources.Elements["/ColorSpace"]) as PdfDictionary;
            if(spaces!=null)foreach(string key in spaces.Elements.Keys)
                if(Value(spaces.Elements[key]) is PdfArray a && a.Elements.Count==4 &&
                    (Value(a.Elements[0]) as PdfName)?.Value=="/Separation" &&
                    Value(a.Elements[1]) is PdfName ink)missing.Remove(ink.Value.TrimStart('/'));
            if(missing.Count!=0)throw Error("В PDF отсутствуют плашечные каналы " + string.Join(", ",missing) + ".");
        }
        internal static byte[] Apply(PdfPage page,string[] expected)
        {
            RequireSpots(page,expected);
            var images=Images(page);
            string key=null;
            PdfDictionary image=null,mask=null;
            foreach(string name in images.Elements.Keys)
            {
                if(!(Value(images.Elements[name]) is PdfDictionary item) || item.Elements.GetName("/Subtype")!="/Image")
                    throw Error("Неожиданный тип рисунка после сведения.");
                if(!item.Elements.ContainsKey("/SMask"))continue;
                if(image!=null)throw Error("Corel разбил цветной растр на несколько частей.");
                key=name;image=item;mask=Value(item.Elements["/SMask"]) as PdfDictionary;
            }
            if(image==null || mask?.Stream==null || image.Elements.ContainsKey("/Mask") ||
                mask.Elements.GetName("/ColorSpace")!="/DeviceGray" || mask.Elements.GetInteger("/BitsPerComponent")!=8 ||
                mask.Elements.ContainsKey("/Matte") || mask.Elements.ContainsKey("/DecodeParms"))
                throw Error("Corel не создал обычную восьмибитную маску рисунка.");
            int width=image.Elements.GetInteger("/Width"),height=image.Elements.GetInteger("/Height");
            if(width<=0 || height<=0 || (long)width*height>100100000 ||
                width!=mask.Elements.GetInteger("/Width") || height!=mask.Elements.GetInteger("/Height"))
                throw Error("Размер маски не совпадает с растром.");
            if(mask.Elements.ContainsKey("/Decode") &&
                (!(Value(mask.Elements["/Decode"]) is PdfArray decode) || decode.Elements.Count!=2 ||
                decode.Elements.GetReal(0)!=0 || decode.Elements.GetReal(1)!=1))
                throw Error("Неизвестный порядок прозрачности маски.");
            byte[] alpha=mask.Stream.UnfilteredValue;
            if(alpha.Length!=width*height)throw Error("Неполная маска цветного растра.");
            // Transparent gradients and shadows are not cutout edges. Keep
            // their original 8-bit coverage instead of silently binarizing it.
            if (HasSoftArea(alpha, width, height))
            {
                Console.WriteLine("Print PDF helper: soft transparency retained.");
                using (var hash = SHA256.Create()) return hash.ComputeHash(alpha);
            }
            var encoding=Encoding.GetEncoding(28591);
            string content=encoding.GetString(page.Contents.CreateSingleContent().Stream.UnfilteredValue);
            string draw=key+" Do";
            int index=content.IndexOf(draw,StringComparison.Ordinal);
            if(index<0 || (index>0 && content[index-1]!='\n') ||
                (index+draw.Length<content.Length && content[index+draw.Length]!='\r' && content[index+draw.Length]!='\n') ||
                content.IndexOf(draw,index+draw.Length,StringComparison.Ordinal)>=0)
                throw Error("Не удалось однозначно определить положение растра.");
            string clip=Clip(alpha,width,height);
            var data=encoding.GetBytes(content.Substring(0,index)+clip+draw+"\nQ\n"+content.Substring(index+draw.Length));
            foreach(string name in images.Elements.Keys.ToArray())
            {
                var obj=Value(images.Elements[name]);
                if(ReferenceEquals(obj,mask))images.Elements.Remove(name);
                else if(name!=key)throw Error("Помимо цветного растра есть другие изображения.");
            }
            image.Elements.Remove("/SMask");
            page.Contents.Elements.Clear();
            var stream=page.Contents.AppendContent();
            stream.CreateStream(data);
            stream.Stream.Zip();
            Console.WriteLine("Print PDF helper: color clip "+width+"x"+height+", vector spots preserved.");
            return null;
        }

        // A 5x5 interior separates real coverage from narrow antialiasing and
        // low-level noise along an opaque sticker. Also preserve faint art
        // with no opaque core, even if it is only a single pixel wide.
        internal static bool HasSoftArea(byte[] alpha, int width, int height)
        {
            bool visible = false, opaque = false;
            var runs = new byte[width];
            for (int y = 0, i = 0; y < height; y++)
            {
                int columns = 0;
                for (int x = 0; x < width; x++, i++)
                {
                    int a = alpha[i];
                    visible |= a != 0;
                    opaque |= a >= 248;
                    if (a < 8 || a >= 248) runs[x] = 0;
                    else if (runs[x] < 5) runs[x]++;
                    columns = runs[x] == 5 ? columns + 1 : 0;
                    if (columns >= 5) return true;
                }
            }
            return visible && !opaque;
        }

        // Join identical spans vertically. Emit all rectangles as one path so
        // adjoining rows cannot leave seams between separate drawing calls.
        internal static string Clip(byte[] alpha,int width,int height)
        {
            var sb=new StringBuilder("q\n");
            sb.AppendFormat(CultureInfo.InvariantCulture,"{0:0.###############} 0 0 {1:0.###############} 0 0 cm\n",1.0/width,1.0/height);
            var prev=new Dictionary<long,int>();var next=new Dictionary<long,int>();
            int count=0;
            for(int y=0;y<=height;y++)
            {
                if(y<height)
                {
                    int row=y*width;
                    for(int x=0;x<width;)
                    {
                        if(alpha[row+x]<128){x++;continue;}
                        int start=x;
                        do{x++;}while(x<width && alpha[row+x]>=128);
                        long key=((long)start<<32)|(uint)(x-start);
                        if(prev.TryGetValue(key,out int first))prev.Remove(key);
                        else first=y;
                        next.Add(key,first);
                    }
                }
                foreach(var span in prev)
                {
                    if(++count>700000)throw Error("Слишком много разрозненных фрагментов маски.");
                    sb.Append(span.Key>>32).Append(' ').Append(height-y).Append(' ').Append((int)(span.Key & 0xffffffffL))
                      .Append(' ').Append(y-span.Value).Append(" re\n");
                }
                var swap=prev;prev=next;next=swap;next.Clear();
            }
            if(count==0)throw Error("После отсечения прозрачности рисунок пуст.");
            return sb.Append("W n\n").Append(width).Append(" 0 0 ").Append(height).Append(" 0 0 cm\n").ToString();
        }

        internal static void Verify(PdfPage page,string[] expected,byte[] retainedMask)
        {
            RequireSpots(page,expected);
            var images=Images(page);
            if (retainedMask != null)
            {
                var art = images.Elements.Keys.Select(k => Value(images.Elements[k]) as PdfDictionary)
                    .SingleOrDefault(i => i != null && i.Elements.ContainsKey("/SMask"));
                if (art?.Stream == null || !(Value(art.Elements["/SMask"]) is PdfDictionary mask) || mask.Stream == null)
                    throw Error("После записи потеряна маска полупрозрачности.");
                using (var hash = SHA256.Create())
                    if (!retainedMask.SequenceEqual(hash.ComputeHash(mask.Stream.UnfilteredValue)))
                        throw Error("После записи изменилась маска полупрозрачности.");
                return;
            }
            if(images.Elements.Count!=1 || !(Value(images.Elements[images.Elements.Keys.First()]) is PdfDictionary item) ||
                item.Elements.ContainsKey("/SMask") || item.Stream==null)
                throw Error("После записи не удалось подтвердить отделение фона.");
        }
    }
}
