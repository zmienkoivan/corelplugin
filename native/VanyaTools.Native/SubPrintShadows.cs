using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace VanyaTools.Native
{
    // Corel's generated shadow companion (type 16) cannot be transferred by
    // CreateDocumentFrom. Detach and render ONLY that effect on owned clones;
    // the control, neighboring artwork and spot inks remain native objects.
    internal static class SubPrintShadows
    {
        private sealed class Shadow { internal object Effect; internal int ControlId, ShadowId; }
        internal static bool HasLive(object range)
        {
            var found=new List<Shadow>();Collect(range,found,new HashSet<int>(),new HashSet<int>(),0);
            return found.Count>0;
        }
        internal static object IncludeCompanions(object app,object range)
        {
            var shadows=new List<Shadow>();var ids=new HashSet<int>();
            Collect(range,shadows,ids,new HashSet<int>(),0);
            dynamic ready=((dynamic)app).CreateShapeRange();foreach(object root in Items(range))ready.Add((dynamic)root);
            foreach(var shadow in shadows)
                if(ids.Add(shadow.ShadowId))ready.Add(((dynamic)shadow.Effect).DropShadow.ShadowGroup);
            return (object)ready;
        }
        internal static void Preflight(object range,int dpi)
        {
            var shadows=new List<Shadow>();Collect(range,shadows,new HashSet<int>(),new HashSet<int>(),0);
            foreach(var shadow in shadows)CheckSize(Bounds((object)((dynamic)shadow.Effect).DropShadow.ShadowGroup),dpi);
        }
        internal static int Prepare(object range,int dpi)
        {
            var shadows=new List<Shadow>();Collect(range,shadows,new HashSet<int>(),new HashSet<int>(),0);
            foreach(var shadow in shadows)
            {
                dynamic separated=((dynamic)shadow.Effect).Separate();
                int rendered=0;
                foreach(object value in Items((object)separated))
                {
                    dynamic shape=value;
                    if(Convert.ToInt32(shape.StaticID)==shadow.ControlId)continue;
                    if(ContainsId(value,shadow.ControlId,new HashSet<int>(),0))
                        throw Failure("Corel объединил тень с рисунком при разделении");
                    double[] bounds=Bounds(value);CheckSize(bounds,dpi);
                    int merge=Convert.ToInt32(shape.Transparency.MergeMode);
                    // Bake the shadow's opacity/bitmap mask once. Its blending
                    // with surrounding vectors remains an independent PDF blend.
                    shape.Transparency.MergeMode=0;
                    dynamic bitmap=shape.ConvertToBitmapEx(4,false,true,dpi,1,true,false,95);
                    if(bitmap==null || Convert.ToInt32(bitmap.Type)!=CorelConstants.CdrBitmapShape ||
                        !Convert.ToBoolean(bitmap.Bitmap.Transparent))throw Failure("Corel не создал прозрачный растр тени");
                    dynamic image=bitmap.Bitmap.Image;
                    if(image==null || Math.Abs(Convert.ToDouble(image.Width)-Math.Ceiling(bounds[2]*dpi/25.4))>2 ||
                        Math.Abs(Convert.ToDouble(image.Height)-Math.Ceiling(bounds[3]*dpi/25.4))>2)
                        throw Failure("Corel изменил разрешение растра тени");
                    // Pixel alpha does not create Corel's object-transparency
                    // effect. MergeMode on a bare bitmap throws "no transparency".
                    // Add an opacity-neutral effect only for a non-normal blend.
                    if(merge!=0)
                    {
                        bitmap.Transparency.ApplyUniformTransparency(0);
                        bitmap.Transparency.Uniform=0;
                        bitmap.Transparency.MergeMode=merge;
                    }
                    bitmap.SetSize(bounds[2],bounds[3]);bitmap.SetPositionEx(CorelConstants.CdrBottomLeft,bounds[0],bounds[1]);
                    double[] after=Bounds((object)bitmap);
                    for(int i=0;i<4;i++)if(Math.Abs(bounds[i]-after[i])>PrintExportBounds.TransferToleranceMm)
                        throw Failure("Изменилось положение или размер тени");
                    rendered++;
                }
                if(rendered==0)throw Failure("Corel не вернул отдельный объект тени");
            }
            Log.Info("SUB shadow preparation: effects="+shadows.Count+", dpi="+dpi+"; transparent shadows only; vector controls retained.");
            return shadows.Count;
        }
        private static void Collect(object range,List<Shadow> result,HashSet<int> seen,HashSet<int> shadowIds,int depth)
        {
            foreach(object value in Items(range))
            {
                Guard(depth,seen.Count);dynamic shape=value;int id=Convert.ToInt32(shape.StaticID);
                if(!seen.Add(id) || !Convert.ToBoolean(shape.Visible))continue;
                int type=Convert.ToInt32(shape.Type);
                if(type==16)continue; // effect is collected from its real control
                foreach(dynamic effect in Items((object)shape.Effects))if(Convert.ToInt32(effect.Type)==5)
                {
                    int shadowId=Convert.ToInt32(effect.DropShadow.ShadowGroup.StaticID);
                    if(shadowIds.Add(shadowId))result.Add(new Shadow{Effect=(object)effect,ControlId=id,ShadowId=shadowId});
                }
                if(type==CorelConstants.CdrGroupShape)Collect((object)shape.Shapes,result,seen,shadowIds,depth+1);
                object clip=Clip(value);if(clip!=null)Collect((object)((dynamic)clip).Shapes,result,seen,shadowIds,depth+1);
            }
        }
        private static bool ContainsId(object value,int wanted,HashSet<int> seen,int depth)
        {
            Guard(depth,seen.Count);dynamic shape=value;int id=Convert.ToInt32(shape.StaticID);if(id==wanted)return true;
            if(!seen.Add(id))return false;
            if(Convert.ToInt32(shape.Type)==7)foreach(object child in Items((object)shape.Shapes))if(ContainsId(child,wanted,seen,depth+1))return true;
            object clip=Clip(value);if(clip!=null)foreach(object child in Items((object)((dynamic)clip).Shapes))if(ContainsId(child,wanted,seen,depth+1))return true;
            return false;
        }
        private static void CheckSize(double[] b,int dpi)
        {
            if(dpi!=150 && dpi!=300 && dpi!=600)throw Failure("Некорректное разрешение тени");
            double pixels=Math.Ceiling(b[2]*dpi/25.4)*Math.Ceiling(b[3]*dpi/25.4);
            if(pixels>100000000)throw Failure("Тень превышает 100 Мп; уменьшите DPI или размер задания");
            RasterCaptureMemory.EnsureAvailable(checked((long)pixels));
        }
        private static double[] Bounds(object value)
        {
            double x,y,w,h;((dynamic)value).GetBoundingBox(out x,out y,out w,out h,true);
            if(!PrintExportBounds.Finite(x+y+w+h) || w<=0 || h<=0)throw Failure("Некорректные границы тени");
            return new[]{x,y,w,h};
        }
        private static object Clip(object value)
        {
            try{return (object)((dynamic)value).PowerClip;}
            catch(COMException error)when(error.ErrorCode==unchecked((int)0x80004005) || error.ErrorCode==unchecked((int)0x80020009) || error.ErrorCode==unchecked((int)0x80070057)){return null;}
        }
        private static List<object> Items(object collection){var result=new List<object>();foreach(object item in (dynamic)collection)result.Add(item);return result;}
        private static void Guard(int depth,int count){if(depth>128 || count>100000)throw Failure("Слишком сложная структура теней");}
        private static InvalidOperationException Failure(string message)=>new InvalidOperationException("PDF не отправлен: "+message+". Исходный документ не изменён.");
    }
}
