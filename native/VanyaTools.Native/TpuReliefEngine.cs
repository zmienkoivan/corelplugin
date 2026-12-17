using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VanyaTools.Native
{
    internal sealed class TpuReliefSettings
    {
        public int Version {get;set;}=1;
        public double HeightMm {get;set;}=.65;
        public double WhitePercent {get;set;}=100;
        public double WhiteBasePercent {get;set;}
        public int ArtworkMode {get;set;}
        public double RimMm {get;set;}=1;
        public double FieldTolerance {get;set;}=45;
        public bool AccentClear {get;set;}=true;
        public double Detail {get;set;}=1;
        public double Gamma {get;set;}=1;
        public double SmoothMm {get;set;}=.04;
        public int Texture {get;set;}=4;
        public double ThreadDepth {get;set;}=.28;
        public double TrendMm {get;set;}=.8;
        public double FormRetention {get;set;}
        public double EdgeBevelMm {get;set;}=.18;
        public double ThreadMm {get;set;}=.38;
        public double PitchMm {get;set;}=.48;
        public double Angle {get;set;}=30;
        public double ClearPercent {get;set;}=100;
        internal void Validate()
        {
            if(Version!=1||Texture<0||Texture>4)throw new ArgumentException("Неверная версия или фактура рельефа.");
            Check(WhitePercent,0,100,"Максимум WHITE");Check(WhiteBasePercent,0,100,"Подложка WHITE");
            if(ArtworkMode<0||ArtworkMode>3)throw new ArgumentException("Неверный способ построения рельефа.");
            Check(RimMm,0,3,"Ширина канта");Check(FieldTolerance,1,255,"Допуск цвета поля");
            Check(HeightMm,.01,3,"Высота");Check(Detail,0,1,"Выраженность фактуры");Check(Gamma,.25,4,"Кривая высоты");Check(SmoothMm,0,.5,"Сглаживание");
            Check(ThreadMm,.1,2,"Толщина нити");Check(PitchMm,.1,3,"Шаг нити");Check(Angle,0,180,"Угол");Check(ClearPercent,0,100,"Плотность лака");
            Check(ThreadDepth,0,.8,"Высота фактуры");Check(TrendMm,.15,3,"Отделение крупного тона");Check(FormRetention,0,1,"Объём формы");Check(EdgeBevelMm,0,1,"Скругление края");
        }
        private static void Check(double value,double min,double max,string label)
        {if(Double.IsNaN(value)||Double.IsInfinity(value)||value<min||value>max)throw new ArgumentException("Проверьте параметр «"+label+"».");}
        internal static TpuReliefSettings Load(EmbroideryJob job)
        {
            string path=Path.Combine(job.DirectoryPath,"relief-project.json");if(!File.Exists(path))return new TpuReliefSettings();
            if(new FileInfo(path).Length>16000)throw new InvalidDataException("Повреждены настройки рельефа.");
            var settings=new JavaScriptSerializer().Deserialize<TpuReliefSettings>(File.ReadAllText(path));if(settings==null)throw new InvalidDataException("Не найдены настройки рельефа.");settings.Validate();return settings;
        }
        internal void Save(EmbroideryJob job)
        {
            Validate();string file=Path.Combine(job.DirectoryPath,"relief-project.json"),tmp=file+".tmp";
            File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(this));if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
        }
        internal TpuReliefSettings Copy()=>new JavaScriptSerializer().Deserialize<TpuReliefSettings>(new JavaScriptSerializer().Serialize(this));
    }
    internal sealed class TpuReliefRender
    {
        internal TpuReliefSource Source;
        internal TpuReliefSettings Settings;
        internal BitmapSource Color,White16,White8,Clear,Gloss,PreviewColor,PreviewNeutral;
        internal float[] Height;
        internal string TextureNote;
    }
    internal static class TpuReliefEngine
    {
        internal static TpuReliefRender Render(TpuReliefSource source,TpuReliefSettings settings,CancellationToken cancel)
        {
            if(!source.Registered)throw new InvalidOperationException("Карты не прошли проверку совмещения. Подготовка печати запрещена.");
            cancel.ThrowIfCancellationRequested();
            settings=settings.Copy();settings.Validate();int w=source.Width,h=source.Height,n=checked(w*h);
            double pxMm=source.WidthMm/w;
            int radius=Math.Min(24,(int)Math.Round(settings.SmoothMm/pxMm));
            float[] data;
            byte[] varnish=source.Clear;
            string textureNote=null;
            if(source.FromArtwork)
            {
                if(settings.Texture!=0)throw new ArgumentException("Для готового рисунка выберите локальную карту высоты.");
                data=TpuReliefArtwork.Surface(source,settings,radius,cancel,out varnish);
                textureNote=source.FullRectangle?"Нет прозрачного фона. Контур нашивки совпадает с прямоугольником изображения.":"Прозрачные участки исключены из печати.";
            }
            else if(settings.Texture==4)data=TpuReliefThreads.Prepare(source,settings,cancel,out textureNote);
            else {data=new float[n];for(int i=0;i<n;i++)data[i]=source.White[i]/255f;if(radius>0)data=Blur(data,w,h,radius,cancel);}
            var height=new float[n];var white16=new byte[n*2];var white8=new byte[n];var clear=new byte[n];var gloss=new byte[n*4];
            double floor=Math.Min(settings.WhiteBasePercent,settings.WhitePercent);
            double minimum=source.FromArtwork ? 0 : settings.Texture==4 ? .0001 : .04;
            double angle=settings.Angle*Math.PI/180,cos=Math.Cos(angle),sin=Math.Sin(angle),thread=Math.Min(settings.ThreadMm,settings.PitchMm*.98);
            for(int y=0;y<h;y++)
            {
                cancel.ThrowIfCancellationRequested();
                for(int x=0;x<w;x++)
                {
                    int p=y*w+x;if(source.White[p]<=5)continue;
                    double ai=settings.Texture==4?data[p]:Math.Pow(Math.Max(0,Math.Min(1,data[p])),settings.Gamma);
                    double detail=ai;
                    if(settings.Texture>0&&settings.Texture<4)
                    {
                        double xx=(x+.5)*pxMm,yy=(h-y-.5)*pxMm,t=xx*cos+yy*sin;
                        double fraction=t/settings.PitchMm-Math.Floor(t/settings.PitchMm),d=Math.Abs(fraction-.5)*settings.PitchMm;
                        double rib=Math.Sqrt(Math.Max(0,1-Math.Pow(2*d/thread,2)));
                        detail=settings.Texture==3?.8:settings.Texture==2?.35+.35*rib:.15+.85*rib;
                        // Retain the broad shape while replacing fine texture.
                        detail*=Math.Min(1,ai*4);
                    }
                    double value=settings.Texture==4?ai:(.7*(1-settings.Detail)+detail*settings.Detail);
                    value=Math.Max(minimum,Math.Min(1,value));
                    // The ink limit changes the actual plate. HeightMm only sets
                    // the physical scale of the preview at a full tint of WHITE.
                    if(floor!=0||settings.WhitePercent!=100)value=(floor+(settings.WhitePercent-floor)*value)/100;
                    if(source.FromArtwork)value*=source.Color[p*4+3]/255d;
                    height[p]=(float)(value*settings.HeightMm);
                    int encoded=(int)Math.Round(value*65535);white16[p*2]=(byte)encoded;white16[p*2+1]=(byte)(encoded>>8);white8[p]=(byte)Math.Round(value*255);
                    clear[p]=(byte)Math.Round(varnish[p]*settings.ClearPercent/100);
                    // Specular strength is RGB, not just brush opacity. A black
                    // texel must add no varnish highlight over matte threads.
                    gloss[p*4]=gloss[p*4+1]=gloss[p*4+2]=clear[p];gloss[p*4+3]=255;
                }
            }
            double dpi=25.4/pxMm;
            var result=new TpuReliefRender{Source=source,Settings=settings,Height=height,TextureNote=textureNote,
                Color=Frozen(BitmapSource.Create(w,h,dpi,dpi,PixelFormats.Bgra32,null,source.Color,w*4)),
                White16=Frozen(BitmapSource.Create(w,h,dpi,dpi,PixelFormats.Gray16,null,white16,w*2)),White8=Frozen(BitmapSource.Create(w,h,dpi,dpi,PixelFormats.Gray8,null,white8,w)),
                Clear=Frozen(BitmapSource.Create(w,h,dpi,dpi,PixelFormats.Gray8,null,clear,w)),Gloss=Frozen(BitmapSource.Create(w,h,dpi,dpi,PixelFormats.Bgra32,null,gloss,w*4))};
            if(settings.Texture==4)TpuReliefThreads.Preview(result,cancel);
            return result;
        }
        private static BitmapSource Frozen(BitmapSource source){source.Freeze();return source;}
        private static float[] Blur(float[] input,int w,int h,int radius,CancellationToken cancel)
        {
            var tmp=new float[input.Length];var output=new float[input.Length];
            for(int y=0;y<h;y++){cancel.ThrowIfCancellationRequested();double sum=0;int count=0;for(int x=-radius;x<w;x++){int add=x+radius,remove=x-radius-1;if(add<w){sum+=input[y*w+add];count++;}if(remove>=0){sum-=input[y*w+remove];count--;}if(x>=0)tmp[y*w+x]=(float)(sum/count);}}
            for(int x=0;x<w;x++){cancel.ThrowIfCancellationRequested();double sum=0;int count=0;for(int y=-radius;y<h;y++){int add=y+radius,remove=y-radius-1;if(add<h){sum+=tmp[add*w+x];count++;}if(remove>=0){sum-=tmp[remove*w+x];count--;}if(y>=0)output[y*w+x]=(float)(sum/count);}}
            return output;
        }
        internal static void Export(TpuReliefRender result,string directory)
        {
            result.Settings.Validate();if(!result.Source.Registered)throw new InvalidOperationException("Карты не совмещены.");
            // Only a new, owned export directory; never overwrite user artwork.
            if(Directory.Exists(directory)||File.Exists(directory))throw new IOException("Выберите новое имя папки экспорта.");
            Directory.CreateDirectory(directory);
            EmbroideryImages.Save(result.Color,Path.Combine(directory,"02-color.png"));
            EmbroideryImages.Save(result.White8,Path.Combine(directory,"01-WHITE-height-8bit.png"));
            var tiff=new TiffBitmapEncoder{Compression=TiffCompressOption.Zip};tiff.Frames.Add(BitmapFrame.Create(result.White16));using(var stream=File.Create(Path.Combine(directory,"01-WHITE-height-16bit.tif")))tiff.Save(stream);
            EmbroideryImages.Save(result.Clear,Path.Combine(directory,"03-CLEAR-mask.png"));
            var manifest=new{schema=1,workflow="direct TPU, no mirror",order=new[]{"WHITE relief","color","CLEAR accents"},width_px=result.Source.Width,height_px=result.Source.Height,width_mm=result.Source.WidthMm,height_mm=result.Source.HeightMm,
                relief_max_mm=result.Settings.HeightMm*result.Settings.WhitePercent/100,white_zero=0,white_max=65535,white_space="linear geometric height, no ICC transform",printer_calibrated=false,texture_pipeline=result.Source.FromArtwork?"local artwork":result.Settings.Texture==4?"AI stitch topology, masked tone separation, local relief and edge bevel":"legacy/raw",preview_lighting_in_print=false,settings=result.Settings};
            File.WriteAllText(Path.Combine(directory,"relief.json"),new JavaScriptSerializer().Serialize(manifest),Encoding.UTF8);
            File.WriteAllText(Path.Combine(directory,"README.txt"),
                "Прямая печать на TPU. Без зеркала.\r\nПорядок печати WHITE → цвет → CLEAR.\r\n"+
                "Все карты имеют одинаковый размер, DPI и начало координат. Не подгоняйте их по отдельности.\r\n"+
                "WHITE 0% оставляет основу без белого. Предел WHITE в макете "+EmbroideryRequest.F(result.Settings.WhitePercent)+
                "%. При 100% высота в 3D составляет "+EmbroideryRequest.F(result.Settings.HeightMm)+" мм.\r\n"+
                "Для перевода процентов в реальную высоту нужна пробная шкала с теми же настройками RIP и числом проходов.\r\n"+
                "Не применяйте цветовой ICC-профиль к карте высоты и маске лака. TIFF 16 бит и PNG 8 бит содержат одну карту WHITE. Выберите один из них.\r\n"+
                "CLEAR задаёт плотность лака. Проверьте совмещение, надписи и отверстия на пробном отпечатке.\r\n",Encoding.UTF8);
        }
    }
}
