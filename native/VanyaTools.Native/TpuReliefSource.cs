using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VanyaTools.Native
{
    internal sealed class TpuReliefSource
    {
        internal EmbroideryJob Job;
        internal int Width,Height;
        internal double WidthMm,HeightMm;
        internal byte[] Color,White,Clear;
        internal bool Registered;
        internal bool FromArtwork, FullRectangle;
        internal System.Windows.Media.Color FieldColor;
        internal double Alignment;
        internal static EmbroideryResult Prepare(EmbroideryJob job,BitmapSource sheet,CancellationToken cancel)
        {
            int w=sheet.PixelWidth/2,h=sheet.PixelHeight/2;
            var quadrants=new BitmapSource[4];var pixels=new byte[4][];
            for(int i=0;i<4;i++)
            {
                cancel.ThrowIfCancellationRequested();
                quadrants[i]=new CroppedBitmap(sheet,new Int32Rect(i%2*w,i/2*h,w,h));
                pixels[i]=new byte[w*h*4];quadrants[i].CopyPixels(pixels[i],w*4,0);
            }
            var white=new byte[w*h];var clear=new byte[w*h];var footprint=new bool[w*h];var colorMask=EmbroideryCheck.Mask(quadrants[0]);
            int union=0,intersection=0,colored=0,coloredClear=0,ink=0,outsideClear=0,clearInk=0;
            for(int p=0;p<white.Length;p++)
            {
                int i=p*4;byte r=pixels[1][i+2],g=pixels[1][i+1],b=pixels[1][i];
                int gray=(r*77+g*150+b*29+128)>>8;white[p]=pixels[1][i+3]>127?(byte)gray:(byte)0;
                footprint[p]=white[p]>5;
                if(footprint[p]){ink++;if(Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b))>12)colored++;}
                if(footprint[p]||colorMask[p])union++;if(footprint[p]&&colorMask[p])intersection++;
                int accent=(pixels[2][i+2]*77+pixels[2][i+1]*150+pixels[2][i]*29+128)>>8;
                if(accent>5){clearInk++;if(!footprint[p])outsideClear++;if(Math.Max(pixels[2][i],Math.Max(pixels[2][i+1],pixels[2][i+2]))-Math.Min(pixels[2][i],Math.Min(pixels[2][i+1],pixels[2][i+2]))>12)coloredClear++;}
                clear[p]=footprint[p]&&pixels[2][i+3]>127?(byte)accent:(byte)0;
            }
            var box=EmbroideryCheck.Bounds(footprint,w,h);
            double alignment=union>0?intersection/(double)union:0;
            bool blackCorners=new[]{0,w-1,(h-1)*w,h*w-1}.All(p=>white[p]<=5);
            bool valid=box.Width>=8&&box.Height>=8&&alignment>=.80&&colored<=Math.Max(4,ink*.02)&&coloredClear<=Math.Max(4,clearInk*.02)&&blackCorners;
            if(box.Width<8||box.Height<8)box=new Int32Rect(0,0,w,h);
            int left=Math.Max(0,box.X-2),top=Math.Max(0,box.Y-2),cw=Math.Min(w,box.X+box.Width+2)-left,ch=Math.Min(h,box.Y+box.Height+2)-top;
            var source=new TpuReliefSource{Job=job,Width=cw,Height=ch,Color=new byte[cw*ch*4],White=new byte[cw*ch],Clear=new byte[cw*ch],Registered=valid,Alignment=alignment};
            double mmPerPixel=Math.Min(job.Request.WidthMm/cw,job.Request.HeightMm/ch);source.WidthMm=cw*mmPerPixel;source.HeightMm=ch*mmPerPixel;
            for(int y=0;y<ch;y++)for(int x=0;x<cw;x++)
            {
                int input=(top+y)*w+left+x,p=y*cw+x;source.White[p]=footprint[input]?white[input]:(byte)0;source.Clear[p]=clear[input];
                Buffer.BlockCopy(pixels[0],input*4,source.Color,p*4,4);source.Color[p*4+3]=footprint[input]?(byte)255:(byte)0;
            }
            var result=new EmbroideryResult{Job=job,Relief=source,Frames=new EmbroideryFrame[4]};
            string[] titles={"UV/TPU · цвет","WHITE · карта высоты","CLEAR · маска акцентов","UV/TPU · мокап"};
            double dpi=25.4/mmPerPixel;
            BitmapSource[] frames={BitmapSource.Create(cw,ch,dpi,dpi,PixelFormats.Bgra32,null,source.Color,cw*4),BitmapSource.Create(cw,ch,dpi,dpi,PixelFormats.Gray8,null,source.White,cw),BitmapSource.Create(cw,ch,dpi,dpi,PixelFormats.Gray8,null,source.Clear,cw),quadrants[3]};
            for(int i=0;i<4;i++)
            {
                cancel.ThrowIfCancellationRequested();frames[i].Freeze();string file=Path.Combine(job.DirectoryPath,"frame-"+(i+1)+".png");EmbroideryImages.Save(frames[i],file);
                double scale=Math.Min(1,480d/Math.Max(frames[i].PixelWidth,frames[i].PixelHeight));var scaled=new FormatConvertedBitmap(new TransformedBitmap(frames[i],new ScaleTransform(scale,scale)),PixelFormats.Bgra32,null,0);
                // Detach small previews from CroppedBitmap/TransformedBitmap so
                // a 480px thumbnail does not keep the entire 4K sheet alive.
                var small=new byte[scaled.PixelWidth*scaled.PixelHeight*4];scaled.CopyPixels(small,scaled.PixelWidth*4,0);
                var preview=BitmapSource.Create(scaled.PixelWidth,scaled.PixelHeight,96,96,PixelFormats.Bgra32,null,small,scaled.PixelWidth*4);preview.Freeze();
                double mockupScale=Math.Min(job.Request.WidthMm/w,job.Request.HeightMm/h)/.74;
                result.Frames[i]=new EmbroideryFrame{Title=titles[i],Path=file,WidthMm=i==3?w*mockupScale:source.WidthMm,HeightMm=i==3?h*mockupScale:source.HeightMm,CanInsert=i==0&&valid||i==3,Preview=preview};
            }
            result.Notes.Add("Прямая печать без зеркала: рельеф WHITE → цвет → акценты CLEAR. Цвет и карты имеют общий кадр, обрезку, размер и начало координат.");
            result.Notes.Add("Совпадение силуэтов цвета и WHITE: "+(alignment*100).ToString("0")+"%. Это предварительная проверка, проверьте детали и отверстия в 3D.");
            if(!valid)result.Notes.Add("Карты ИИ не прошли проверку совмещения, нейтральности или чёрного фона. 3D-подготовка и печатный экспорт заблокированы; исходный ответ сохранён.");
            if(clearInk>0&&outsideClear>clearInk*.03)result.Notes.Add("Часть CLEAR выходила за WHITE; лишний лак ограничен силуэтом рельефа.");
            if(sheet.PixelWidth<3840||sheet.PixelHeight<3840)result.Notes.Add("Запрошено 4K, получено "+sheet.PixelWidth+" × "+sheet.PixelHeight+" px. Новый запрос автоматически не отправлен.");
            result.Notes.Add("WHITE/CLEAR — данные рельефа и маски, их нельзя автоматически превращать в обычные RGB-плашки. Для RIP нужна калибровка высоты и порядка слоёв; мокап не является готовым печатным профилем.");
            return result;
        }
    }
}
