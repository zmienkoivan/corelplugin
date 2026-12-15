using System;
using System.Collections.Generic;

namespace VanyaTools.Native
{
    internal static class PrintRasterResolution
    {
        // Bound uncompressed scratch files. The worker compresses image data
        // losslessly after Corel has returned control to the user.
        internal sealed class SubBitmapBudget
        {
            private const long MaxPixels = 32000000;
            private long pixels;
            private bool clippedImage;
            internal bool CanDeferCompression => clippedImage && pixels <= MaxPixels;

            internal void Include(object shape, bool clipped)
            {
                if (pixels > MaxPixels) return;
                try
                {
                    dynamic bitmap = ((dynamic)shape).Bitmap;
                    if ((object)bitmap == null) { pixels = MaxPixels + 1; return; }
                    int w = Convert.ToInt32(bitmap.SizeWidth), h = Convert.ToInt32(bitmap.SizeHeight);
                    pixels = w > 0 && h > 0 ? pixels + (long)w * h : MaxPixels + 1;
                    clippedImage |= clipped;
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException ||
                    ex is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException || ex is OverflowException ||
                    ex is InvalidCastException || ex is FormatException)
                {
                    pixels = MaxPixels + 1;
                }
            }
        }

        internal static IList<KeyValuePair<string,object>> Settings(int dpi,bool lossless,bool deferCompression=false)
        {
            if(dpi!=150 && dpi!=300 && dpi!=600)throw new ArgumentException("Выберите качество экспорта 150, 300 или 600 DPI.");
            // Compression never changes the chosen resolution.
            return new List<KeyValuePair<string,object>>{
                Pair("BitmapCompression",lossless ? (deferCompression ? 0 : 3) : 2),Pair("JPEGQualityFactor",95),
                Pair("DownsampleColor",true),Pair("ColorResolution",dpi),
                Pair("DownsampleGray",true),Pair("GrayResolution",dpi),
                Pair("DownsampleMono",true),Pair("MonoResolution",1200)
            };
        }
        private static KeyValuePair<string,object> Pair(string key,object value)=>new KeyValuePair<string,object>(key,value);
    }
}
