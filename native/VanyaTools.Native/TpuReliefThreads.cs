using System;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VanyaTools.Native
{
    // Input is the AI's separate geometric stitch map. Colour luminance never
    // enters height preparation; preview lighting never enters print channels.
    internal static class TpuReliefThreads
    {
        internal static float[] Prepare(TpuReliefSource source,TpuReliefSettings settings,CancellationToken cancel,out string note)
        {
            cancel.ThrowIfCancellationRequested();
            int w=source.Width,h=source.Height,n=checked(w*h);double mm=source.WidthMm/w;
            var input=new float[n];for(int i=0;i<n;i++)input[i]=source.White[i]/255f;
            int clean=(int)Math.Round(settings.SmoothMm/mm),radius=Math.Max(1,(int)Math.Round(settings.TrendMm/mm));
            var fine=clean>0?MaskedBlur(input,source.White,w,h,clean,cancel):input;
            var trend=MaskedBlur(fine,source.White,w,h,radius,cancel);
            var edge=EdgeDistance(source.White,w,h,cancel);
            var histogram=new int[4096];int count=Histogram(radius);
            if(count<32){Array.Clear(histogram,0,histogram.Length);count=Histogram(-1);}
            double low=Percentile(histogram,count,.02),high=Percentile(histogram,count,.98);
            bool contrast=high-low>2d/255;
            note=contrast?"Стежки и их направления взяты из ИИ-карты; крупный тон отделён от фактуры.":"В карте не различимы стежки. Новые нити не выдумываются: проверьте исходную карту ИИ.";
            var result=new float[n];double bevel=settings.EdgeBevelMm/mm;
            for(int y=0;y<h;y++)
            {
                cancel.ThrowIfCancellationRequested();
                for(int x=0;x<w;x++)
                {
                    int p=y*w+x;if(source.White[p]<=5)continue;
                    double stitch=contrast?Clamp((fine[p]-trend[p]-low)/(high-low)):.5;
                    stitch=.5+settings.Detail*(Math.Pow(stitch,settings.Gamma)-.5);
                    double body=1-settings.FormRetention+settings.FormRetention*Clamp(trend[p]);
                    double value=(1-settings.ThreadDepth)*body+settings.ThreadDepth*stitch;
                    // Do not inflate low-tone edge antialiasing into a raised rim.
                    double support=Clamp((source.White[p]-5)/27d);value*=support*support*(3-2*support);
                    if(bevel>0){double t=Clamp((edge[p]-.5)/bevel);value*=t*t*(3-2*t);}
                    result[p]=(float)Math.Max(.0001,Math.Min(1,value));
                }
            }
            return result;
            int Histogram(double inset)
            {
                int samples=0;
                for(int y=0;y<h;y++){cancel.ThrowIfCancellationRequested();for(int x=0;x<w;x++){int p=y*w+x;if(source.White[p]<=5||edge[p]<inset)continue;int bin=(int)Math.Round(Clamp((fine[p]-trend[p]+1)*.5)*4095);histogram[bin]++;samples++;}}return samples;
            }
        }
        private static double Percentile(int[] histogram,int count,double fraction)
        {
            if(count==0)return 0;int target=Math.Max(1,(int)Math.Ceiling(count*fraction)),total=0;
            for(int i=0;i<histogram.Length;i++){total+=histogram[i];if(total>=target)return 2*i/(double)(histogram.Length-1)-1;}return 1;
        }
        private static double Clamp(double value)=>Math.Max(0,Math.Min(1,value));
        internal static float[] MaskedBlur(float[] input,byte[] mask,int w,int h,int radius,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            radius=Math.Min(Math.Max(w,h),Math.Max(0,radius));if(radius==0)return (float[])input.Clone();
            var sums=new float[input.Length];var weights=new float[input.Length];var result=new float[input.Length];
            for(int y=0;y<h;y++)
            {
                cancel.ThrowIfCancellationRequested();double sum=0,weight=0;
                for(int x=-radius;x<w;x++)
                {
                    int add=x+radius,remove=x-radius-1;
                    if(add<w&&mask[y*w+add]>5){sum+=input[y*w+add];weight++;}
                    if(remove>=0&&mask[y*w+remove]>5){sum-=input[y*w+remove];weight--;}
                    if(x>=0){sums[y*w+x]=(float)sum;weights[y*w+x]=(float)weight;}
                }
            }
            for(int x=0;x<w;x++)
            {
                cancel.ThrowIfCancellationRequested();double sum=0,weight=0;
                for(int y=-radius;y<h;y++)
                {
                    int add=y+radius,remove=y-radius-1;
                    if(add<h){sum+=sums[add*w+x];weight+=weights[add*w+x];}
                    if(remove>=0){sum-=sums[remove*w+x];weight-=weights[remove*w+x];}
                    if(y>=0)result[y*w+x]=weight>0?(float)(sum/weight):0;
                }
            }
            return result;
        }
        internal static float[] EdgeDistance(byte[] mask,int w,int h,CancellationToken cancel)
        {
            var distance=new float[mask.Length];for(int i=0;i<distance.Length;i++)distance[i]=mask[i]>5?1e9f:0;
            for(int y=0;y<h;y++)
            {
                cancel.ThrowIfCancellationRequested();for(int x=0;x<w;x++)
                {
                    int p=y*w+x;if(mask[p]<=5)continue;float d=x==0||y==0?1:distance[p];
                    if(x>0)d=Math.Min(d,distance[p-1]+1);if(y>0)d=Math.Min(d,distance[p-w]+1);
                    if(x>0&&y>0)d=Math.Min(d,distance[p-w-1]+1.414214f);if(x+1<w&&y>0)d=Math.Min(d,distance[p-w+1]+1.414214f);distance[p]=d;
                }
            }
            for(int y=h-1;y>=0;y--)
            {
                cancel.ThrowIfCancellationRequested();for(int x=w-1;x>=0;x--)
                {
                    int p=y*w+x;if(mask[p]<=5)continue;float d=x==w-1||y==h-1?Math.Min(1,distance[p]):distance[p];
                    if(x+1<w)d=Math.Min(d,distance[p+1]+1);if(y+1<h)d=Math.Min(d,distance[p+w]+1);
                    if(x+1<w&&y+1<h)d=Math.Min(d,distance[p+w+1]+1.414214f);if(x>0&&y+1<h)d=Math.Min(d,distance[p+w-1]+1.414214f);distance[p]=d;
                }
            }
            return distance;
        }
        internal static void Preview(TpuReliefRender render,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var src=render.Source;int w=src.Width,h=src.Height;var colour=new byte[w*h*4];var neutral=new byte[colour.Length];double mm=src.WidthMm/w;
            // Fixed world-space light, matching the preview's key light. Fine
            // thread normals are sampled from full-resolution height data.
            for(int y=0;y<h;y++)
            {
                cancel.ThrowIfCancellationRequested();for(int x=0;x<w;x++)
                {
                    int p=y*w+x,i=p*4;if(src.White[p]<=5)continue;
                    double left=Sample(x-1,y,p),right=Sample(x+1,y,p),up=Sample(x,y-1,p),down=Sample(x,y+1,p);
                    double nx=-(right-left)/(2*mm),nz=(up-down)/(2*mm),length=Math.Sqrt(nx*nx+nz*nz+1);nx/=length;nz/=length;double ny=1/length;
                    double diffuse=Math.Max(0,(nx*.5+ny+nz*.5)/Math.Sqrt(1.5));double light=.38+.62*diffuse;
                    double sheen=9*Math.Pow(Math.Max(0,nx*.2+ny*.96+nz*.2),14);
                    for(int c=0;c<3;c++){colour[i+c]=(byte)Math.Max(0,Math.Min(255,src.Color[i+c]*light+sheen));neutral[i+c]=(byte)Math.Min(255,220*light+sheen);}
                    colour[i+3]=neutral[i+3]=255;
                }
            }
            double dpi=25.4/mm;render.PreviewColor=Freeze(BitmapSource.Create(w,h,dpi,dpi,PixelFormats.Bgra32,null,colour,w*4));render.PreviewNeutral=Freeze(BitmapSource.Create(w,h,dpi,dpi,PixelFormats.Bgra32,null,neutral,w*4));
            double Sample(int x,int y,int fallback)=>x<0||y<0||x>=w||y>=h||src.White[y*w+x]<=5?render.Height[fallback]:render.Height[y*w+x];
        }
        private static BitmapSource Freeze(BitmapSource image){image.Freeze();return image;}
    }
}
