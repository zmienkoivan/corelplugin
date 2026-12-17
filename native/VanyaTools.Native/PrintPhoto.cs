using System;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VanyaTools.Native
{
    // Coordinates are at pixel boundaries, clockwise from the top left.
    internal static class PrintPhoto
    {
        internal static BitmapSource Rectify(BitmapSource image, Point[] corners, CancellationToken token, int previewLimit=0)
        {
            if(corners==null || corners.Length!=4) throw new ArgumentException("Укажите четыре угла.");
            int sw=image.PixelWidth, sh=image.PixelHeight;
            for(int i=0;i<4;i++)
            {
                var a=corners[i];var b=corners[(i+1)%4];var c=corners[(i+2)%4];
                if(!(a.X>=0 && a.X<=sw && a.Y>=0 && a.Y<=sh && Vector.CrossProduct(b-a,c-b)>1))
                    throw new ArgumentException("Укажите выпуклую рамку по часовой стрелке с левого верхнего угла.");
            }
            Point tl=corners[0],tr=corners[1],br=corners[2],bl=corners[3];
            double width=((tr-tl).Length+(br-bl).Length)/2;
            double height=((bl-tl).Length+(br-tr).Length)/2;
            if(width<8 || height<8) throw new ArgumentException("Рамка слишком мала.");
            double factor=previewLimit>0 ? Math.Min(1,previewLimit/Math.Max(width,height)) : 1;
            int w=Math.Max(1,(int)Math.Round(width*factor)),h=Math.Max(1,(int)Math.Round(height*factor));
            if((long)w*h>64000000) throw new ArgumentException("Выберите область до 64 Мп.");
            // Inverse mapping from a unit square to the photographed trapezoid.
            Vector u=tr-br,v=bl-br,d=(tl-tr)+(br-bl);
            double det=Vector.CrossProduct(u,v);
            double g=Vector.CrossProduct(d,v)/det, k=Vector.CrossProduct(u,d)/det;
            Vector xAxis=tr-tl+g*(Vector)tr, yAxis=bl-tl+k*(Vector)bl;
            token.ThrowIfCancellationRequested();
            var pixels=Read(image);
            byte[] result=new byte[checked(w*h*4)];
            for(int y=0;y<h;y++)
            {
                token.ThrowIfCancellationRequested();
                double t=(y+.5)/h;
                for(int x=0;x<w;x++)
                {
                    double s=(x+.5)/w, z=1+g*s+k*t;
                    double sx=Math.Min(sw-1,Math.Max(0,(tl.X+s*xAxis.X+t*yAxis.X)/z-.5));
                    double sy=Math.Min(sh-1,Math.Max(0,(tl.Y+s*xAxis.Y+t*yAxis.Y)/z-.5));
                    int ix=(int)sx,iy=(int)sy, p=(iy*sw+ix)*4, q=(y*w+x)*4;
                    int right=ix==sw-1?0:4,down=iy==sh-1?0:4*sw;
                    double dx=sx-ix,dy=sy-iy;
                    double a=(1-dx)*(1-dy)*pixels[p+3], b=dx*(1-dy)*pixels[p+right+3];
                    double c=(1-dx)*dy*pixels[p+down+3], e=dx*dy*pixels[p+right+down+3];
                    double alpha=a+b+c+e;
                    if(alpha<.5)continue;
                    result[q+3]=(byte)Math.Round(alpha);
                    for(int i=0;i<3;i++)
                        result[q+i]=(byte)Math.Round((a*pixels[p+i]+b*pixels[p+right+i]+c*pixels[p+down+i]+e*pixels[p+right+down+i])/alpha);
                }
            }
            return Make(w,h,image.DpiX*w/width,image.DpiY*h/height,result);
        }

        // Only used when black was explicitly chosen as the substrate. Keep the
        // original model output for review and recovery if the background differs.
        internal static BitmapSource FromBlack(BitmapSource image,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Color edge=PrintRestorationImages.BorderColor(image);
            if(Math.Max(edge.R,Math.Max(edge.G,edge.B))>48)return null;
            return Ink(image,124,false,token);
        }

        // Separate bright pigment from dark fabric. Max channel preserves saturated red.
        // A higher cutoff keeps more of the worn holes; no synthetic distress is added.
        internal static BitmapSource Ink(BitmapSource image, int cutoff, bool flat, CancellationToken token)
        {
            byte[] data=Read(image);
            int visible=0;
            for(int p=0;p<data.Length;p+=4)
            {
                if((p&65535)==0)token.ThrowIfCancellationRequested();
                int b=data[p],g=data[p+1],r=data[p+2], light=Math.Max(r,Math.Max(g,b));
                if(light<cutoff || data[p+3]==0)
                {data[p]=data[p+1]=data[p+2]=data[p+3]=0;continue;}
                visible++;
                if(!flat)continue;
                int low=Math.Min(r,Math.Min(g,b));
                if(light-low<light*.30)
                    data[p]=data[p+1]=data[p+2]=255;
                else
                {
                    // Quantize hue into twelve ink families, independent of fabric shading.
                    double span=light-low;
                    double hue=light==r?(g-b)/span:light==g?2+(b-r)/span:4+(r-g)/span;
                    int step=((int)Math.Round(hue*2)+12)%12;
                    data[p+2]=Tone(step); data[p+1]=Tone((step+8)%12); data[p]=Tone((step+4)%12);
                }
            }
            if(visible==0)throw new InvalidOperationException("Краска не найдена. Уменьшите порог или оставьте фото.");
            return Make(image.PixelWidth,image.PixelHeight,image.DpiX,image.DpiY,data);
        }

        private static byte Tone(int step) => (byte)(step<=2 || step>=10 ? 255 : step==3 || step==9 ? 128 : 0);
        private static byte[] Read(BitmapSource image)
        {
            var bgra=image.Format==PixelFormats.Bgra32?image:new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);
            byte[] pixels=new byte[checked(image.PixelWidth*image.PixelHeight*4)];
            bgra.CopyPixels(pixels,image.PixelWidth*4,0);
            return pixels;
        }
        private static BitmapSource Make(int w,int h,double dx,double dy,byte[] pixels)
        {
            var result=BitmapSource.Create(w,h,dx,dy,PixelFormats.Bgra32,null,pixels,w*4);
            result.Freeze();
            return result;
        }
    }
}
