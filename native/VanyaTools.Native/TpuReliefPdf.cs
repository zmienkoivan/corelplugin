using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VanyaTools.Native
{
    // One PDF page, three optional content groups, two *named* ink separations.
    // PDF painting order follows the sticker workflow. Physical pass order is a RIP setting.
    internal static class TpuReliefPdf
    {
        private static readonly string WhiteInk = StickerPrintPlateModel.Ink(StickerPrintPlateKind.White);
        private static readonly string ClearInk = StickerPrintPlateModel.Ink(StickerPrintPlateKind.Clear);
        private static readonly string White = "[/Separation /" + WhiteInk + " /DeviceRGB << /FunctionType 2 /Domain [0 1] /C0 [1 1 1] /C1 [0 1 0] /N 1 >>]";
        private static readonly string Clear = "[/Separation /" + ClearInk + " /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0.6 0 0 0] /N 1 >>]";
        private static string Points(double mm)
        {
            if (!(mm > 0 && mm <= 5080)) throw new InvalidDataException("Проверьте размер страницы UV/TPU.");
            return (mm * 72 / 25.4).ToString("0.######", CultureInfo.InvariantCulture);
        }

        internal static void Save(TpuReliefRender render, string path)
        {
            if (!render.Source.Registered) throw new InvalidOperationException("Карты не совмещены.");
            render.Settings.Validate();
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    Write(render, stream);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        private static void Write(TpuReliefRender render, Stream output)
        {
            var source = render.Source;
            int w = source.Width, h = source.Height, count = checked(w * h);
            string width = Points(source.WidthMm), height = Points(source.HeightMm);
            string image = "/Type /XObject /Subtype /Image /Width " + w + " /Height " + h +
                " /BitsPerComponent 8 /Interpolate false /ColorSpace ";
            var offsets = new long[13];
            void Print(string value)
            {
                byte[] data = Encoding.ASCII.GetBytes(value);
                output.Write(data, 0, data.Length);
            }
            void Obj(int id, string dict, byte[] bytes = null)
            {
                offsets[id] = output.Position;
                Print(id + " 0 obj\n<< " + dict);
                if (bytes != null)
                {
                    Print(" /Length " + bytes.Length + " >>\nstream\n");
                    output.Write(bytes, 0, bytes.Length);
                    Print("\nendstream");
                }
                else Print(" >>");
                Print("\nendobj\n");
            }
            void Plate(int id, string space, BitmapSource map)
            {
                if (map.Format != PixelFormats.Gray8 || map.PixelWidth != w || map.PixelHeight != h)
                    throw new InvalidDataException("Размер или формат плашечного канала не совпадает с макетом.");
                var pixels = new byte[count];
                map.CopyPixels(pixels, w, 0);
                Obj(id, image + space, pixels);
            }

            Print("%PDF-1.6\n%");
            output.Write(new byte[] { 226, 227, 207, 211, 10 }, 0, 5);
            const string layers = "[5 0 R 6 0 R 7 0 R]";
            Obj(1, "/Type /Catalog /Pages 2 0 R /OCProperties << /OCGs " + layers +
                " /D << /Name (UV-TPU) /BaseState /ON /Order " + layers + " /ON " + layers + " >> >>");
            Obj(2, "/Type /Pages /Kids [3 0 R] /Count 1");
            Obj(3, "/Type /Page /Parent 2 0 R /MediaBox [0 0 " + width + " " + height + "] /Contents 4 0 R " +
                "/Resources << /Properties << /W 5 0 R /C 6 0 R /V 7 0 R >> " +
                "/ExtGState << /Ink << /Type /ExtGState /OP true /op true /OPM 1 >> >> " +
                "/XObject << /ColorImage 8 0 R /WhitePlate 10 0 R /ClearPlate 11 0 R /Back 12 0 R >> >>");
            Obj(4, "", Encoding.ASCII.GetBytes("q\n" + width + " 0 0 " + height + " 0 0 cm\n" +
                "/OC /C BDC 0 0 0 0 k /Back Do /ColorImage Do EMC\n/Ink gs\n/OC /W BDC /WhitePlate Do EMC\n/OC /V BDC /ClearPlate Do EMC\nQ\n"));
            const string group = "/Type /OCG /Usage << /Print << /PrintState /ON >> >> /Name ";
            Obj(5, group + "(" + WhiteInk + ")");
            Obj(6, group + "(COLOR)");
            Obj(7, group + "(" + ClearInk + ")");
            var rgb = new byte[3 * count];
            var alpha = new byte[count];
            // Composite fractional RGB edges against zero process ink before
            // overprinting. Otherwise some RIPs drop color at partial opacity.
            // A 1-bit stencil leaves transparent holes and margins untouched.
            int stride = (w + 7) / 8;
            var stencil = new byte[stride * h];
            for (int p = 0; p < count; p++)
            {
                rgb[p * 3] = source.Color[p * 4 + 2];
                rgb[p * 3 + 1] = source.Color[p * 4 + 1];
                rgb[p * 3 + 2] = source.Color[p * 4];
                alpha[p] = source.Color[p * 4 + 3];
                if (alpha[p] == 0) stencil[p / w * stride + (p % w) / 8] |= (byte)(128 >> ((p % w) & 7));
            }
            Obj(8, image + "/DeviceRGB /SMask 9 0 R", rgb);
            Obj(9, image + "/DeviceGray", alpha);
            Plate(10, White, render.White8);
            Plate(11, Clear, render.Clear);
            Obj(12, "/Type /XObject /Subtype /Image /ImageMask true /Width " + w +
                " /Height " + h + " /BitsPerComponent 1 /Interpolate false", stencil);
            long xref = output.Position;
            Print("xref\n0 " + offsets.Length + "\n0000000000 65535 f \n");
            for (int i = 1; i < offsets.Length; i++)
                Print(offsets[i].ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
            Print("trailer\n<< /Size " + offsets.Length + " /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
        }
    }
}
