using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace VanyaTools.Native
{
    // Live Corel shadows cannot be transferred intact by CreateDocumentFrom.
    // Prepare a guarded same-document duplicate first: either render just its
    // shadows or explicitly flatten it all. Originals are never rasterized.
    internal sealed class SubPrintSourceSnapshot : IDisposable
    {
        private readonly object _app,_document,_page,_oldLayer;
        private readonly HashSet<int> _before=new HashSet<int>();
        private object _layer;
        private bool _group,_disposed,_dirty;
        internal object Range {get;private set;}
        internal int PlateCount {get;private set;}
        internal string Inks {get;private set;}
        internal bool CleanupFailed {get;private set;}
        private SubPrintSourceSnapshot(object app,object document,object page)
        {
            _app=app;_document=document;_page=page;
            _oldLayer=(object)((dynamic)document).ActiveLayer;_dirty=Convert.ToBoolean(((dynamic)document).Dirty);
            foreach(object shape in Items((object)((dynamic)page).Shapes))CollectIds(shape,_before,0);
        }
        internal static SubPrintSourceSnapshot Prepare(object app,object document,object page,object range,
            SubPrintRasterOptions options,PrintExportBounds crop,bool shadowsOnly=false,int dpi=300)
        {
            var result=new SubPrintSourceSnapshot(app,document,page);
            try
            {
                // Preflight effects/technical inks before changing any objects.
                range=SubPrintRaster.PrintableRange(app,range);
                var plates=new List<object>();
                var cuts=new List<object>();
                if(!shadowsOnly)
                {
                    var inks=new HashSet<string>(StringComparer.Ordinal);
                    range=SubPrintRaster.SeparatePlates(app,range,plates,cuts,inks);
                    if(options.UvEnabled && plates.Count==0)
                        throw new InvalidOperationException("Выделите WHITE или CLEAR отдельными объектами вместе с рисунком либо отключите сведение цвета UV.");
                    result.PlateCount=plates.Count;
                    if(plates.Count>0)result.Inks=String.Join(",",inks);
                }
                range=SubPrintShadows.IncludeCompanions(app,range);
                if(shadowsOnly)SubPrintShadows.Preflight(range,dpi);
                else SubPrintRaster.Preflight(range,options,crop);
                foreach(object shape in Items(range))CollectIds(shape,result._before,0);
                ((dynamic)document).BeginCommandGroup("Vanya Tools — подготовка печати");result._group=true;
                object duplicates;
                try {duplicates=(object)((dynamic)range).Duplicate(0d,0d);}
                catch(Exception error){result.CleanupFailed=true;throw new PrintTextCleanupException(error);}
                foreach(object shape in Items(duplicates))result.RequireOwnedTree(shape);
                if(shadowsOnly)
                {
                    SubPrintShadows.Prepare(duplicates,dpi);
                    dynamic prepared=((dynamic)app).CreateShapeRange();var seen=new HashSet<int>();
                    foreach(object shape in Items((object)((dynamic)page).Shapes))result.FindOwned(shape,(object)prepared,seen,0);
                    result.Range=PrintTextSnapshot.OutlineOwned(app,document,(object)prepared);
                    return result;
                }
                object raster=SubPrintRaster.Prepare(app,page,options,crop,duplicates,layer=>result._layer=layer,result.PlateCount>0);
                dynamic ready=((dynamic)app).CreateShapeRange();ready.Add((dynamic)raster);
                foreach(dynamic cut in cuts)ready.Add(cut);
                foreach(dynamic plate in plates)ready.Add(plate);
                if(Convert.ToInt32(ready.Count)!=plates.Count+cuts.Count+1)throw new InvalidOperationException("Не все плашки или контуры попали в копию для печати.");
                result.Range=(object)ready;
                return result;
            }
            catch {result.Dispose();throw;}
        }
        public void Dispose()
        {
            if(_disposed)return;_disposed=true;if(!_group)return;
            Exception failure=null;
            try
            {
                ((dynamic)_document).Activate();
                if(_layer!=null)
                {
                    foreach(object shape in Items((object)((dynamic)_layer).Shapes))RequireOwnedTree(shape);
                    ((dynamic)_layer).Delete();
                }
                // A focused leaf's duplicate may still be inside an ORIGINAL
                // group if a native move failed. Walk the original containers
                // as well, collecting only new subtrees with no original IDs.
                dynamic cleanup=((dynamic)_app).CreateShapeRange();
                var seen=new HashSet<int>();
                foreach(object shape in Items((object)((dynamic)_page).Shapes))FindOwned(shape,(object)cleanup,seen,0);
                if(Convert.ToInt32(cleanup.Count)>0)cleanup.Delete();
            }
            catch(Exception error){failure=error;CleanupFailed=true;}
            finally
            {
                try{((dynamic)_oldLayer).Activate();}catch(Exception error){failure=failure??error;CleanupFailed=true;}
                try{((dynamic)_document).EndCommandGroup();}catch(Exception error){failure=failure??error;CleanupFailed=true;}
                try{((dynamic)_document).Dirty=_dirty || CleanupFailed;}catch(Exception error){failure=failure??error;CleanupFailed=true;}
            }
            if(failure!=null)throw new PrintTextCleanupException(failure);
        }
        private void RequireOwnedTree(object shape)
        {
            var ids=new HashSet<int>();CollectIds(shape,ids,0);
            foreach(int id in ids)if(_before.Contains(id))
                    throw new InvalidOperationException("В служебной копии найден исходный объект. Изменение и удаление остановлены.");
        }
        private void FindOwned(object value,object range,HashSet<int> seen,int depth)
        {
            Guard(depth,seen.Count);dynamic shape=value;int id=Convert.ToInt32(shape.StaticID);if(!seen.Add(id))return;
            if(!_before.Contains(id)){RequireOwnedTree(value);((dynamic)range).Add(shape);return;}
            if(Convert.ToInt32(shape.Type)==7)foreach(object child in Items((object)shape.Shapes))FindOwned(child,range,seen,depth+1);
            object clip=Clip(value);if(clip!=null)foreach(object child in Items((object)((dynamic)clip).Shapes))FindOwned(child,range,seen,depth+1);
        }
        private static void CollectIds(object value,HashSet<int> ids,int depth)
        {
            Guard(depth,ids.Count);dynamic shape=value;if(!ids.Add(Convert.ToInt32(shape.StaticID)))return;
            if(Convert.ToInt32(shape.Type)==7)foreach(object child in Items((object)shape.Shapes))CollectIds(child,ids,depth+1);
            object clip=Clip(value);if(clip!=null)foreach(object child in Items((object)((dynamic)clip).Shapes))CollectIds(child,ids,depth+1);
        }
        private static object Clip(object value)
        {
            try{return (object)((dynamic)value).PowerClip;}
            catch(COMException error)when(error.ErrorCode==unchecked((int)0x80004005) || error.ErrorCode==unchecked((int)0x80020009) || error.ErrorCode==unchecked((int)0x80070057)){return null;}
        }
        private static void Guard(int depth,int count){if(depth>128 || count>100000)throw new InvalidOperationException("Слишком сложная структура исходника для безопасной подготовки SUB.");}
        private static List<object> Items(object collection){var result=new List<object>();foreach(object item in (dynamic)collection)result.Add(item);return result;}
    }
}
