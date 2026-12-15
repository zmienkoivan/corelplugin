using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VanyaTools.Native
{
    internal sealed class SubPrintRasterOptions
    {
        public bool Enabled { get; set; }
        public bool UvEnabled { get; set; }
        public bool Cmyk { get; set; }
        public int Dpi { get; set; } = 300;
        internal SubPrintRasterOptions Copy() => new SubPrintRasterOptions { Enabled=Enabled, UvEnabled=UvEnabled, Cmyk=Cmyk, Dpi=Dpi };
        internal SubPrintRasterOptions ForProcess(string process)
        {
            var job = Copy();
            job.UvEnabled = UvEnabled && String.Equals(process, "UV", StringComparison.OrdinalIgnoreCase);
            job.Enabled = job.UvEnabled || (Enabled && String.Equals(process, "SUB", StringComparison.OrdinalIgnoreCase));
            return job;
        }
        internal void Validate()
        {
            if (Dpi != 150 && Dpi != 300 && Dpi != 600)
                throw new InvalidOperationException("Для растра выберите 150, 300 или 600 DPI.");
        }
    }

    // Only an owned duplicate range in a fully editable document may be passed.
    // Ordinary SUB gets white paper. With technical inks keep the background
    // transparent until the PDF helper converts it to a clipping path.
    internal static class SubPrintRaster
    {
        private const long MaxPixels = 100000000;
        internal static object PrintableRange(object application,object sourceRange)
        {
            dynamic result=((dynamic)application).CreateShapeRange();
            foreach(dynamic shape in Items(sourceRange))
                if(Convert.ToBoolean(shape.Visible) && Convert.ToBoolean(shape.Layer.Visible) && Convert.ToBoolean(shape.Layer.Printable))result.Add(shape);
            return (object)result;
        }
        // Keep separate technical shapes out of the color composite. They
        // are passed read-only to CreateDocumentFrom alongside the bitmap.
        // Nested inks still go through the ordinary clipping/effects guards.
        internal static object SeparatePlates(object application, object range, List<object> plates, List<object> cuts, ISet<string> inks)
        {
            dynamic art=((dynamic)application).CreateShapeRange();
            int count=0;
            foreach(dynamic shape in Items(range))
            {
                int type=Convert.ToInt32(shape.Type);
                if(type>=1 && type<=4 && Convert.ToInt32(shape.Fill.Type)==0 && Convert.ToInt32(shape.Outline.Type)!=0)
                {
                    dynamic color=shape.Outline.Color;
                    if(Convert.ToBoolean(color.IsSpot))
                    {
                        string name=(Convert.ToString(color.SpotColorName)??"").Trim();
                        if(String.Equals(name,"CUT",StringComparison.OrdinalIgnoreCase) || String.Equals(name,"CutContour",StringComparison.OrdinalIgnoreCase))
                        {
                            if(Clip((object)shape)!=null)throw Failure("Вынесите CUT из PowerClip перед сведением цвета");
                            cuts.Add((object)shape);
                            inks.Add(name);
                            continue;
                        }
                    }
                }
                if(type>=1 && type<=4 && Convert.ToInt32(shape.Fill.Type)==1)
                {
                    dynamic color=shape.Fill.UniformColor;
                    if(Convert.ToBoolean(color.IsSpot))
                    {
                        string name=Convert.ToString(color.SpotColorName);
                        if(name=="WHITE" || name=="CLEAR")
                        {
                            if(Clip((object)shape)!=null)
                                throw Failure("Вынесите "+name+" из PowerClip перед сведением цвета");
                            plates.Add((object)shape);
                            inks.Add(name);
                            continue;
                        }
                    }
                }
                art.Add(shape);count++;
            }
            if(cuts.Count>0 && plates.Count==0)throw Failure("Для сведения с CUT выберите отдельную подложку WHITE или лак CLEAR либо отключите растр");
            if(count==0 && plates.Count>0)throw Failure("Выделены только плашки. Добавьте цветной рисунок или отключите растр");
            return plates.Count==0 ? range : (object)art;
        }
        internal static void Preflight(object range,SubPrintRasterOptions options,PrintExportBounds crop)
        {
            options.Validate();PrintExportBounds measured=Measure(range);CheckSize(crop??measured,options.Dpi);
        }
        internal static PrintExportBounds Measure(object range)
        {
            PrintExportBounds bounds=null;var seen=new HashSet<int>();
            foreach(object shape in Items(range))Inspect(shape,seen,0,ref bounds);
            if(bounds==null)throw Failure("Нет видимых печатных объектов для растра");
            return bounds;
        }
        internal static object Prepare(object application, object pageObject, SubPrintRasterOptions options,
            PrintExportBounds cropFrame = null, object sourceRange = null, Action<object> layerCreated = null,
            bool separatePlates = false)
        {
            options.Validate(); var watch=Stopwatch.StartNew();
            dynamic app=application, page=pageObject;
            var roots=new List<object>();
            foreach(dynamic shape in Items(sourceRange ?? (object)page.Shapes))
                if(Convert.ToInt32(shape.Type)!=16 && Convert.ToBoolean(shape.Visible) && Convert.ToBoolean(shape.Layer.Visible) && Convert.ToBoolean(shape.Layer.Printable))
                    roots.Add((object)shape);
            if(roots.Count==0) throw Failure("Нет видимых печатных объектов для растра");
            var seen=new HashSet<int>(); PrintExportBounds ink=null;
            foreach(object shape in roots) Inspect(shape,seen,0,ref ink);
            PrintExportBounds bounds=cropFrame ?? ink;
            string process = options.UvEnabled ? "UV" : "SUB";
            double pw=Math.Ceiling(bounds.Width*options.Dpi/25.4),ph=Math.Ceiling(bounds.Height*options.Dpi/25.4);
            CheckSize(bounds,options.Dpi);
            dynamic layer=page.CreateLayer("Vanya · "+process+" · растр");
            layerCreated?.Invoke((object)layer);
            layer.Visible=true;layer.Printable=true;layer.Editable=true;
            dynamic range=app.CreateShapeRange();foreach(object root in roots)range.Add((dynamic)root);
            range.MoveToLayer(layer);
            dynamic paper=null;
            if(!separatePlates || cropFrame!=null)
            {
                paper=layer.CreateRectangle2(bounds.Left,bounds.Bottom,bounds.Width,bounds.Height);
                if(separatePlates)paper.Fill.ApplyNoFill();
                else paper.Fill.ApplyUniformFill(app.CreateRGBColor(255,255,255));
                paper.Outline.SetNoOutline();paper.OrderToBack();
            }
            dynamic composite;
            if(cropFrame!=null)
            {
                // Page export crops off-page artwork before rendering, rather
                // than allocating a huge bitmap for desktop objects.
                dynamic art=separatePlates && roots.Count==1 ? (dynamic)roots[0] : range.Group();
                art.AddToPowerClip(paper,0);composite=paper;
            }
            else if(separatePlates)composite=roots.Count==1 ? (dynamic)roots[0] : range.Group();
            else { range.Add(paper);composite=range.Group(); }
            Log.Info(process+" full raster started: mode="+(options.Cmyk?"CMYK":"RGB")+", dpi="+options.Dpi+
                ", pixels="+(long)pw+"x"+(long)ph+", separate plates="+separatePlates);
            dynamic raster=composite.ConvertToBitmapEx(options.Cmyk?5:4,false,separatePlates,options.Dpi,1,true,false,95);
            if(raster==null || Convert.ToInt32(raster.Type)!=CorelConstants.CdrBitmapShape)
                throw Failure("Corel не создал общий растр");
            dynamic image=raster.Bitmap.Image;
            if(image==null || Math.Abs(Convert.ToDouble(image.Width)-pw)>2 || Math.Abs(Convert.ToDouble(image.Height)-ph)>2)
                throw Failure("Corel изменил разрешение общего растра");
            if(Convert.ToBoolean(raster.Bitmap.Transparent)!=separatePlates)
                throw Failure("Corel изменил прозрачность растра");
            raster.SetSize(bounds.Width,bounds.Height);raster.SetPositionEx(CorelConstants.CdrBottomLeft,bounds.Left,bounds.Bottom);
            var after=Bounds((object)raster);
            if(Math.Abs(after.Left-bounds.Left)>.02 || Math.Abs(after.Bottom-bounds.Bottom)>.02 ||
                Math.Abs(after.Width-bounds.Width)>.02 || Math.Abs(after.Height-bounds.Height)>.02)
                throw Failure("При растеризации изменились размер или положение рисунка");
            Log.Info(process+" full raster complete: elapsed_ms="+watch.ElapsedMilliseconds+", artwork 1:1, separate plates="+separatePlates);
            return (object)raster;
        }

        private static void Inspect(object value,HashSet<int> seen,int depth,ref PrintExportBounds bounds)
        {
            if(depth>128 || seen.Count>=100000)throw Failure("Слишком сложная вложенность рисунка");
            dynamic shape=value;if(!seen.Add(Convert.ToInt32(shape.StaticID)) || !Convert.ToBoolean(shape.Visible))return;
            Union(ref bounds,Bounds(value));
            int type=Convert.ToInt32(shape.Type);
            if(type!=16){
                if(Convert.ToInt32(shape.Fill.Type)==1)CheckInk((object)shape.Fill.UniformColor);
                if(Convert.ToInt32(shape.Outline.Type)!=0)CheckInk((object)shape.Outline.Color);
            }
            foreach(dynamic effect in Items((object)shape.Effects))
                if(Convert.ToInt32(effect.Type)==5) // cdrDropShadow
                    Union(ref bounds,Bounds((object)effect.DropShadow.ShadowGroup));
            if(type==16)Union(ref bounds,Bounds((object)shape.Effect.DropShadow.ShadowGroup));
            if(type==CorelConstants.CdrGroupShape)
                foreach(object child in Items((object)shape.Shapes))Inspect(child,seen,depth+1,ref bounds);
            // PowerClip children are already cropped to the frame. Do not union
            // their off-frame bounds, but still preflight named technical inks.
            object clip=Clip(value);
            if(clip!=null)foreach(object child in Items((object)((dynamic)clip).Shapes))CheckClippedInks(child,new HashSet<int>(),depth+1);
        }
        private static void CheckClippedInks(object value,HashSet<int> seen,int depth)
        {
            if(depth>128 || seen.Count>=100000)throw Failure("Слишком сложная вложенность рисунка");
            dynamic shape=value;if(!seen.Add(Convert.ToInt32(shape.StaticID)) || !Convert.ToBoolean(shape.Visible))return;
            if(Convert.ToInt32(shape.Type)==16)return; // generated shadow companion, control inspected separately
            if(Convert.ToInt32(shape.Fill.Type)==1)CheckInk((object)shape.Fill.UniformColor);
            if(Convert.ToInt32(shape.Outline.Type)!=0)CheckInk((object)shape.Outline.Color);
            int type=Convert.ToInt32(shape.Type);
            if(type==7 || type==16)foreach(object child in Items((object)shape.Shapes))CheckClippedInks(child,seen,depth+1);
            object clip=Clip(value);
            if(clip!=null)foreach(object child in Items((object)((dynamic)clip).Shapes))CheckClippedInks(child,seen,depth+1);
        }
        private static void CheckInk(object value)
        {
            dynamic color=value;if(!Convert.ToBoolean(color.IsSpot))return;
            string ink=(Convert.ToString(color.SpotColorName)??"").Trim();
            foreach(string technical in new[]{"WHITE","CLEAR","CUT","CutContour"})
                if(String.Equals(ink,technical,StringComparison.OrdinalIgnoreCase))
                    throw Failure("Выделите "+ink+" отдельным объектом вместе с рисунком или отключите сведение в растр");
        }
        private static PrintExportBounds Bounds(object shape)
        {
            double x,y,w,h;((dynamic)shape).GetBoundingBox(out x,out y,out w,out h,true);
            if(!PrintExportBounds.Finite(x+y+w+h) || w<0 || h<0)throw Failure("Некорректные границы рисунка");
            return new PrintExportBounds{Left=x,Bottom=y,Width=w,Height=h};
        }
        private static void CheckSize(PrintExportBounds bounds,int dpi)
        {
            PrintExportBounds.RequirePage(bounds.Width,bounds.Height,"Растр");
            double pw=Math.Ceiling(bounds.Width*dpi/25.4),ph=Math.Ceiling(bounds.Height*dpi/25.4);
            if(pw*ph>MaxPixels)throw Failure("Растр превышает 100 Мп. Уменьшите DPI или разделите задание");
            RasterCaptureMemory.EnsureAvailable(checked((long)pw*(long)ph));
        }
        private static void Union(ref PrintExportBounds total,PrintExportBounds value)
        {
            if(total==null){total=value;return;}
            double right=Math.Max(total.Left+total.Width,value.Left+value.Width),top=Math.Max(total.Bottom+total.Height,value.Bottom+value.Height);
            total.Left=Math.Min(total.Left,value.Left);total.Bottom=Math.Min(total.Bottom,value.Bottom);
            total.Width=right-total.Left;total.Height=top-total.Bottom;
        }
        private static object Clip(object value)
        {
            try{return (object)((dynamic)value).PowerClip;}
            catch(COMException error)when(error.ErrorCode==unchecked((int)0x80004005) || error.ErrorCode==unchecked((int)0x80020009) || error.ErrorCode==unchecked((int)0x80070057)){return null;}
        }
        private static List<object> Items(object collection){var result=new List<object>();foreach(object item in (dynamic)collection)result.Add(item);return result;}
        private static InvalidOperationException Failure(string text)=>new InvalidOperationException("PDF не отправлен: "+text+". Исходный документ не изменён.");
    }
}
