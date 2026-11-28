using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VanyaTools.Native
{
    internal sealed class SportsKitOverlay
    {
        internal string Text,File,Preview,Name;
        internal double X,Y,Height,MaxWidth;
    }
    internal static class SportsKitOverlays
    {
        internal static List<SportsKitOverlay> Plan(SportsKitProject project,SportsKitRun run)
        {
            var result=new List<SportsKitOverlay>();var options=project.Overlay;var team=project.Marks.FirstOrDefault(m=>!m.Sponsor);var sponsors=project.Marks.Where(m=>m.Sponsor).ToArray();
            if(run.Part==null&&run.BakedMarks)return result;
            if(run.Part!=null)Part(run.Part.Id,0,0,1,1);
            else
            {
                int rows=project.Options.Outfit==2?2:1;for(int row=0;row<rows;row++)for(int side=0;side<2;side++)
                {
                    double x=side*.5,y=row/(double)rows,w=.5,h=1d/rows;
                    // Matches the fixed front/back board requested from the model.
                    string gender=project.Options.Outfit==1||(project.Options.Outfit==2&&row==1)?"women":"men";
                    Part(gender+(side==0?"-board-front":"-board-back"),x+w*.12,y+h*.07,w*.76,h*(project.Options.Shorts?.60:.84));
                    if(project.Options.Shorts)Part(side==0?"board-short-front-right":"board-short-back-right",x+w*.18,y+h*.70,w*.64,h*.22);
                    if(project.Options.Shorts&&side==0)Part("board-short-front-left",x+w*.18,y+h*.70,w*.64,h*.22);
                }
            }
            return result;
            void Part(string id,double x,double y,double w,double h)
            {
                bool shorts=id.Contains("short"),front=id.Contains("front"),back=id.Contains("back");
                if(shorts){if(front&&id.EndsWith("right",StringComparison.Ordinal))Text(options.Number,"Номер · шорты",.60,.65,.18,.30);if(front&&id.EndsWith("left",StringComparison.Ordinal))Team(.40,.65,.10,.40);return;}
                int slot=project.Options.MarkSlot(run.Variant);
                if(front){Team(slot==0?.70:slot==1?.30:.50,.18,.09,.35);if(options.FrontNumber)Text(options.Number,"Номер · грудь",slot==0?.28:slot==1?.72:.50,slot==2?.34:.18,.09,.25);}
                if(back){Text(options.Surname,"Фамилия",.50,.13,.065,.86);Text(options.Number,"Номер · спина",.50,.46,.38,.64);}
                if(sponsors.Length>0&&((front&&options.SponsorLayout==0)||(back&&options.SponsorLayout==1)||(options.SponsorLayout==2&&(front||back))||(id.Contains("sleeve")&&options.SponsorLayout==3)||(front&&options.SponsorLayout==3&&id.StartsWith("women"))))
                {
                    var marks=options.SponsorLayout==2?(front?sponsors.Take(1):sponsors.Skip(1)).ToArray():sponsors;
                    for(int i=0;i<marks.Length;i++)Mark(marks[i],(i+.5)/Math.Max(1,marks.Length),back?.80:.33,.065,.8/Math.Max(1,marks.Length));
                }
                void Team(double xx,double yy,double hh,double mw){if(team!=null)Mark(team,xx,yy,hh,mw);else Text(options.Team,"Название команды",xx,yy,hh,mw);}
                void Text(string text,string name,double xx,double yy,double hh,double mw){if(!String.IsNullOrWhiteSpace(text))result.Add(new SportsKitOverlay{Text=text,Name=name,X=x+xx*w,Y=y+yy*h,Height=hh*h,MaxWidth=mw*w});}
                void Mark(SportsKitMark mark,double xx,double yy,double hh,double mw)=>result.Add(new SportsKitOverlay{File=project.Resolve(mark.File),Preview=String.IsNullOrEmpty(mark.Preview)?null:project.Resolve(mark.Preview),Name=mark.Name,X=x+xx*w,Y=y+yy*h,Height=hh*h,MaxWidth=mw*w});
            }
        }
        internal static BitmapSource Preview(SportsKitProject project,SportsKitRun run)
        {
            BitmapSource source;using(var stream=File.OpenRead(project.Resolve(run.File))){var small=new BitmapImage();small.BeginInit();small.DecodePixelWidth=780;small.CacheOption=BitmapCacheOption.OnLoad;small.StreamSource=stream;small.EndInit();small.Freeze();source=small;}double scale=Math.Min(1,780d/Math.Max(source.PixelWidth,source.PixelHeight));int w=Math.Max(1,(int)(source.PixelWidth*scale)),h=Math.Max(1,(int)(source.PixelHeight*scale));
            var visual=new DrawingVisual();using(var dc=visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White,null,new Rect(0,0,w,h));dc.DrawImage(source,new Rect(0,0,w,h));
                foreach(var item in Plan(project,run))
                {
                    double maxW=item.MaxWidth*w,maxH=item.Height*h;double ww,hh;
                    if(item.File!=null){if(item.Preview==null||!File.Exists(item.Preview))continue;var logo=EmbroideryImages.Load(item.Preview);double factor=Math.Min(maxW/logo.PixelWidth,maxH/logo.PixelHeight);ww=logo.PixelWidth*factor;hh=logo.PixelHeight*factor;dc.DrawImage(logo,new Rect(item.X*w-ww/2,item.Y*h-hh/2,ww,hh));}
                    else
                    {
                        var text=new FormattedText(item.Text,System.Globalization.CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface(new FontFamily(project.Overlay.Font),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal),100,(Brush)new BrushConverter().ConvertFromString(project.Overlay.TextColor),1);
                        var glyph=text.BuildGeometry(new Point(0,0));var bounds=glyph.Bounds;if(bounds.IsEmpty||bounds.Width<=0||bounds.Height<=0)continue;double factor=Math.Min(maxW/bounds.Width,maxH/bounds.Height);dc.PushTransform(new TranslateTransform(item.X*w-bounds.Width*factor/2,item.Y*h-bounds.Height*factor/2));dc.PushTransform(new ScaleTransform(factor,factor));dc.PushTransform(new TranslateTransform(-bounds.X,-bounds.Y));dc.DrawGeometry((Brush)new BrushConverter().ConvertFromString(project.Overlay.TextColor),null,glyph);dc.Pop();dc.Pop();dc.Pop();
                    }
                }
            }
            var output=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);output.Render(visual);output.Freeze();return output;
        }
    }
    internal static class SportsKitCorel
    {
        internal static SportsKitMark CaptureLogo(string directory,bool sponsor)
        {
            dynamic app=CorelApp.Get(),doc=app.ActiveDocument,range=app.ActiveSelectionRange;if(doc==null||range==null||Convert.ToInt32(range.Count)==0)throw new InvalidOperationException("Выделите исходный логотип в Corel.");
            Directory.CreateDirectory(directory);string id="mark-"+Guid.NewGuid().ToString("N").Substring(0,8),file=id+".cdr",preview=id+".png";int unit=Convert.ToInt32(doc.Unit);
            try
            {
                doc.Unit=CorelConstants.CdrMillimeter;
                using(var workspace=PrintSelectionWorkspace.Create((object)app,(object)doc,(object)doc.ActivePage,(object)range))
                {
                    dynamic owned=workspace.Document;owned.ActivePage.Shapes.All().CreateSelection();CorelDocumentSaver.SaveAs(owned,Path.Combine(directory,file));
                    string png=AiSelectionCapture.Capture(1000,1000000);try{File.Copy(png,Path.Combine(directory,preview));}finally{try{File.Delete(png);}catch(IOException){}catch(UnauthorizedAccessException){}}
                }
            }
            finally{try{doc.Unit=unit;}catch{}}
            return new SportsKitMark{File=file,Preview=preview,Sponsor=sponsor,Name=sponsor?"Спонсор":"Логотип команды"};
        }
        internal static void Insert(SportsKitProject project,SportsKitRun run)
        {
            string file=project.Resolve(run.File);BitmapSource image=EmbroideryImages.Load(file);
            double width=run.Part?.Width??300,height=run.Part?.Height??(width*image.PixelHeight/image.PixelWidth);
            EmbroideryCorel.Insert(new EmbroideryFrame{Path=file,Title=run.Part?.Name??"Вариант формы "+(run.Variant+1),WidthMm=width,HeightMm=height,CanInsert=true},"Vanya · Форма · "+(run.Part?.Name??"вариант "+(run.Variant+1)));
            dynamic app=CorelApp.Get(),doc=app.ActiveDocument,selection=app.ActiveSelectionRange;dynamic raster=selection[1];int oldUnit=Convert.ToInt32(doc.Unit);
            try{doc.Unit=CorelConstants.CdrMillimeter;double left,bot,w,h;raster.GetBoundingBox(out left,out bot,out w,out h,false);dynamic layer=Apply((object)app,(object)doc,project.Overlay,SportsKitOverlays.Plan(project,run),left,bot,w,h);dynamic all=app.CreateShapeRange();all.Add(raster);foreach(dynamic shape in layer.Shapes)all.Add(shape);all.CreateSelection();}
            finally{doc.Unit=oldUnit;}
        }
        internal static object Apply(object application,object document,SportsKitOptions options,IEnumerable<SportsKitOverlay> items,double left,double bottom,double width,double height)
        {
            dynamic app=application,doc=document,layer=null;int unit=Convert.ToInt32(doc.Unit);bool started=false;
            try
            {
                doc.Unit=CorelConstants.CdrMillimeter;doc.BeginCommandGroup("Форма · редактируемые нанесения");started=true;layer=doc.ActivePage.CreateLayer("Форма · тексты и логотипы");layer.Visible=true;layer.Editable=true;layer.Printable=true;
                foreach(var item in items)
                {
                    dynamic shape;
                    if(item.File==null)
                    {
                        shape=layer.CreateArtisticTextWide(0d,0d,item.Text,0,-1,options.Font,12d);shape.Text.Story.Bold=true;
                        var color=(Color)ColorConverter.ConvertFromString(options.TextColor);shape.Fill.ApplyUniformFill(app.CreateRGBColor((int)color.R,(int)color.G,(int)color.B));shape.Outline.SetNoOutline();
                    }
                    else
                    {
                        dynamic imported=doc.ActivePage.CreateLayer("Vanya · временный логотип");
                        try
                        {
                            object target=imported;dynamic filter=target.GetType().InvokeMember("ImportEx",BindingFlags.InvokeMethod,null,target,new object[]{new BStrWrapper(item.File),0,(object)app.CreateStructImportOptions()});filter.Finish();
                            dynamic all=imported.Shapes.All();int count=Convert.ToInt32(all.Count);if(count==0)throw new InvalidOperationException("Не удалось импортировать логотип.");shape=count==1?all[1]:all.Group();shape.MoveToLayer(layer);
                        }
                        finally{imported.Delete();}
                    }
                    double x,y,sw,sh;shape.GetBoundingBox(out x,out y,out sw,out sh,true);if(sw<=0||sh<=0)throw new InvalidOperationException("Пустой объект нанесения.");double scale=Math.Min(width*item.MaxWidth/sw,height*item.Height/sh);shape.SetSize(sw*scale,sh*scale);shape.GetBoundingBox(out x,out y,out sw,out sh,true);shape.Move(left+item.X*width-x-sw/2,bottom+(1-item.Y)*height-y-sh/2);shape.Name=item.Name;
                }
                doc.EndCommandGroup();started=false;return (object)layer;
            }
            catch{try{if(layer!=null)layer.Delete();}catch{}throw;}
            finally{try{if(started)doc.EndCommandGroup();}catch{}try{doc.Unit=unit;}catch{}try{app.Refresh();}catch{}}
        }
    }
}
