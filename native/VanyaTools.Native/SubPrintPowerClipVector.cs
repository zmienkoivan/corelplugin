using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace VanyaTools.Native
{
    // OWNED export documents only. Detaching an ordinary cloned perimeter
    // avoids Corel's live PowerClip-outline PDF bug without compositing its art.
    internal static class SubPrintPowerClipVector
    {
        private sealed class Parents { internal int Group, Clip; }
        private sealed class Child
        {
            internal object Shape;
            internal int Id;
            internal double[] Geometry, Ink;
        }
        private sealed class BoundsMismatchException : InvalidOperationException
        { internal BoundsMismatchException(string message):base(message){} }
        private sealed class Original
        {
            internal Child Value;internal int Type,Outline;internal double Width;internal Parents Parent;
            internal HashSet<int> GroupChildren,ClipChildren;
        }
        private sealed class NewCurve {internal object Shape;internal int Id;internal bool Deleted;}
        private sealed class Style {internal object Frame,Outline;internal int Id;}
        private sealed class Transaction
        {
            private readonly object page,outer;
            private readonly HashSet<int> originalPage;
            private readonly HashSet<int> pending = new HashSet<int>();
            private readonly List<Original> originals=new List<Original>();
            private readonly List<NewCurve> created=new List<NewCurve>();
            private readonly List<Style> styles=new List<Style>();
            internal Transaction(object page,object outer,HashSet<int> pageIds)
            {
                this.page=page;this.outer=outer;
                originalPage=pageIds;
                Snapshot(outer,new HashSet<int>(),0);
            }
            internal void Commit()
            {
                foreach (var row in created)
                    if (!row.Deleted) originalPage.Add(row.Id);
            }
            internal void CheckNew(object shape,int allowedId=0) => RequireNew(shape,originalPage,pending,allowedId);
            private void Snapshot(object value,HashSet<int> seen,int depth)
            {
                Guard(depth,seen.Count);int id=Id(value);if(!seen.Add(id))return;dynamic shape=value;
                var row=new Original{Value=new Child{Shape=value,Id=id,Geometry=Bounds(value,false),Ink=Bounds(value,true)},
                    Type=Convert.ToInt32(shape.Type),Parent=ReadParents(value),Outline=Convert.ToInt32(shape.Outline.Type),Width=Convert.ToDouble(shape.Outline.Width)};
                if(row.Type==7)row.GroupChildren=DirectIds((object)shape.Shapes);
                object clip=Clip(value);if(clip!=null)row.ClipChildren=DirectIds((object)((dynamic)clip).Shapes);
                originals.Add(row);
                if(row.Type==7)foreach(object child in Items((object)shape.Shapes))Snapshot(child,seen,depth+1);
                if(clip!=null)foreach(object child in Items((object)((dynamic)clip).Shapes))Snapshot(child,seen,depth+1);
            }
            internal void Register(object curve)
            {
                int id=Id(curve);foreach(var row in created)if(row.Id==id){row.Shape=curve;return;}
                if(originalPage.Contains(id))throw Failure("Новый контур совпал с существующим объектом");
                created.Add(new NewCurve{Shape=curve,Id=id});pending.Add(id);
            }
            internal void Deleted(int id){foreach(var row in created)if(row.Id==id){row.Deleted=true;return;}}
            internal void Changing(object frame,object outline)
            {styles.Add(new Style{Frame=frame,Id=Id(frame),Outline=outline});}
            internal void Rollback()
            {
                // Restore every nested perimeter before discarding its separate
                // curve. Never delete an implicit group containing old artwork.
                for(int i=styles.Count-1;i>=0;i--)
                {
                    var row=styles[i];if(Id(row.Frame)!=row.Id || !originalPage.Contains(row.Id))throw Failure("Недоступна исходная рамка при восстановлении");
                    ((dynamic)row.Frame).Outline.CopyAssign((dynamic)row.Outline);
                }
                for(int i=created.Count-1;i>=0;i--)
                {
                    var row=created[i];if(row.Deleted)continue;
                    if(Id(row.Shape)!=row.Id || Convert.ToInt32(((dynamic)row.Shape).Type)!=3)throw Failure("Изменилась служебная кривая при восстановлении");
                    RequireNew(row.Shape,originalPage);
                    object clip=Clip(row.Shape);
                    if(clip!=null && Convert.ToInt32(((dynamic)clip).Shapes.Count)>0)throw Failure("В служебной кривой найден рисунок");
                    ((dynamic)row.Shape).Delete();row.Deleted=true;
                }
                var currentPage=new HashSet<int>();
                foreach(object root in Items((object)((dynamic)page).Shapes))CollectIds(root,currentPage,0);
                if(!originalPage.SetEquals(currentPage))throw Failure("Не восстановлен состав служебной страницы");
                var currentBranch=new HashSet<int>();CollectIds(outer,currentBranch,0);
                var expectedBranch=new HashSet<int>();foreach(var row in originals)expectedBranch.Add(row.Value.Id);
                if(!expectedBranch.SetEquals(currentBranch))throw Failure("Не восстановлен состав ветви PowerClip");
                foreach(var row in originals)
                {
                    dynamic shape=row.Value.Shape;
                    if(Id(row.Value.Shape)!=row.Value.Id || Convert.ToInt32(shape.Type)!=row.Type)throw Failure("Изменился исходный объект ветви PowerClip");
                    SameParents(row.Parent,row.Value.Shape,row.Value.Shape);
                    Same(row.Value.Geometry,Bounds(row.Value.Shape,false),"геометрия при восстановлении PowerClip");
                    Same(row.Value.Ink,Bounds(row.Value.Shape,true),"границы при восстановлении PowerClip");
                    if(Convert.ToInt32(shape.Outline.Type)!=row.Outline || Math.Abs(Convert.ToDouble(shape.Outline.Width)-row.Width)>PrintExportBounds.TransferToleranceMm)
                        throw Failure("Не восстановлен абрис PowerClip");
                    if(row.GroupChildren!=null && !row.GroupChildren.SetEquals(DirectIds((object)shape.Shapes)))throw Failure("Не восстановлена группа PowerClip");
                    object clip=Clip(row.Value.Shape);
                    if((clip==null)!=(row.ClipChildren==null) || (clip!=null && !row.ClipChildren.SetEquals(DirectIds((object)((dynamic)clip).Shapes))))
                        throw Failure("Не восстановлено содержимое PowerClip");
                }
            }
        }

        internal static bool IsEligible(object outer) => IsEligible(outer, out _);

        internal static bool IsEligible(object outer, out bool hasOutline)
        {
            hasOutline = false;
            try { return Eligible(outer,new HashSet<int>(),0,ref hasOutline); }
            catch(COMException) { return false; } // Unsupported native metadata keeps the established renderer.
        }

        // A successful vector edit can only add the registered rings. Keep
        // those IDs for the next branch, and rescan after a native raster edit.
        internal static HashSet<int> PageIds(object page)
        {
            var ids = new HashSet<int>();
            foreach (object root in Items((object)((dynamic)page).Shapes)) CollectIds(root,ids,0);
            return ids;
        }

        internal static bool TryPrepare(object page,object outer,HashSet<int> pageIds,out int outlines)
        {
            // Only a verified rollback of a final union mismatch permits the
            // established per-outer composite. Other native failures abort.
            object app=(object)((dynamic)page).Application;
            var transaction=new Transaction(page,outer,pageIds);
            try
            {
                outlines=Detach(app,page,outer,new HashSet<int>(),0,transaction);
                transaction.Commit();
                return true;
            }
            catch(BoundsMismatchException error)
            {
                try{transaction.Rollback();}
                catch(Exception rollback){throw new InvalidOperationException("PDF не отправлен: не удалось проверить восстановление PowerClip после подготовки обводки. Исходный документ не изменён.",rollback);}
                Log.Info("SUB vector perimeter fallback: outer_id="+Id(outer)+"; original branch restored; reason="+error.Message);
                outlines=0;return false;
            }
        }

        private static bool Eligible(object value,HashSet<int> seen,int depth,ref bool hasOutline)
        {
            Guard(depth,seen.Count);dynamic shape=value;int id=Id(value);
            if(!seen.Add(id))return true;
            int type=Convert.ToInt32(shape.Type);
            if(type!=1 && type!=2 && type!=3 && type!=5 && type!=7)return false;
            if(Convert.ToInt32(shape.Effects.Count)!=0 || Convert.ToInt32(shape.Transparency.Type)!=0)return false;
            object clip=Clip(value);
            if(clip!=null && Convert.ToInt32(((dynamic)clip).Shapes.Count)>0)
            {
                if(type!=3 || !Convert.ToBoolean(shape.Curve.Closed) || Convert.ToInt32(shape.Fill.Type)!=0 ||
                    Convert.ToBoolean(shape.OverprintOutline))return false;
                double[] geometry=Bounds(value,false);
                if(geometry[2]<=0 || geometry[3]<=0)return false;
                int outline=Convert.ToInt32(shape.Outline.Type);
                if(outline!=0 && outline!=1)return false;
                if(outline!=0)
                {
                    hasOutline = true;
                    double width=Convert.ToDouble(shape.Outline.Width);
                    if(!PrintExportBounds.Finite(width) || width<=0 || Convert.ToBoolean(shape.Outline.Color.IsSpot))return false;
                }
                foreach(object child in Items((object)((dynamic)clip).Shapes))
                    if(!Eligible(child,seen,depth+1,ref hasOutline))return false;
            }
            if(type==7)foreach(object child in Items((object)shape.Shapes))
                if(!Eligible(child,seen,depth+1,ref hasOutline))return false;
            return true;
        }

        private static int Detach(object app,object page,object value,HashSet<int> seen,int depth,Transaction transaction)
        {
            Guard(depth,seen.Count);if(!seen.Add(Id(value)))return 0;
            dynamic frame=value;int count=0;
            if(Convert.ToInt32(frame.Type)==7)
                foreach(object child in Items((object)frame.Shapes))count+=Detach(app,page,child,seen,depth+1,transaction);
            object clip=Clip(value);
            if(clip==null || Convert.ToInt32(((dynamic)clip).Shapes.Count)==0)return count;
            foreach(object child in Items((object)((dynamic)clip).Shapes))count+=Detach(app,page,child,seen,depth+1,transaction);
            if(Convert.ToInt32(frame.Outline.Type)==0)return count;

            double[] geometry=Bounds(value,false), ink=Bounds(value,true);
            var parents=ReadParents(value);
            var children=new List<Child>();var childIds=new HashSet<int>();
            foreach(object child in Items((object)((dynamic)clip).Shapes))
            {
                childIds.Add(Id(child));Capture(child,children,new HashSet<int>(),0);
            }
            bool behind=Convert.ToBoolean(frame.Outline.BehindFill);
            object style=(object)frame.Outline.GetCopy();
            dynamic plain=frame.Layer.CreateCurve(frame.DisplayCurve.GetCopy());
            if(plain==null)throw Failure("Corel не создал отдельную копию обводки PowerClip");
            transaction.CheckNew((object)plain);
            int plainId=Id((object)plain);
            transaction.Register((object)plain);
            object plainClip=Clip((object)plain);
            if(plainClip!=null && Convert.ToInt32(((dynamic)plainClip).Shapes.Count)>0)
                throw Failure("В копии обводки осталось содержимое PowerClip");
            plain.Fill.ApplyNoFill();
            plain.Outline.CopyAssign((dynamic)style);
            // These are shape attributes, not part of Outline.CopyAssign.
            // Eligibility requires an ordinary non-overprinting perimeter.
            plain.OverprintFill=false;plain.OverprintOutline=false;
            Place((object)plain,value,behind);
            SameParents(parents,(object)plain,value);
            Same(geometry,Bounds((object)plain,false),"геометрия копии рамки");
            Same(ink,Bounds((object)plain,true),"границы копии обводки");
            dynamic ring=plain.Outline.ConvertToObject();
            if(ring==null || Convert.ToInt32(ring.Type)!=3 || Convert.ToInt32(ring.Outline.Type)!=0 ||
                Convert.ToInt32(ring.Fill.Type)!=1)throw Failure("Corel не создал обычную векторную обводку");
            transaction.CheckNew((object)ring,plainId);
            transaction.Register((object)ring);
            double[] ringGeometry=Bounds((object)ring,false);
            if(ringGeometry[2]<=0 || ringGeometry[3]<=0 || !Convert.ToBoolean(ring.Curve.Closed))
                throw Failure("Corel создал пустую векторную обводку");
            ring.OverprintFill=false;
            if(Id((object)ring)!=Id((object)plain))
            {
                if(Convert.ToInt32(plain.Type)!=3 || Convert.ToInt32(plain.Fill.Type)!=0 ||
                    Convert.ToInt32(plain.Outline.Type)!=0)throw Failure("Изменилась структура копии рамки");
                transaction.CheckNew((object)plain,plainId);
                int deletedId=Id((object)plain);
                plain.Delete();
                transaction.Deleted(deletedId);
            }
            Place((object)ring,value,behind);
            SameParents(parents,(object)ring,value);
            transaction.Changing(value,style);
            frame.Outline.SetNoOutline();
            Same(geometry,Bounds(value,false),"геометрия исходной рамки в копии");
            object afterClip=Clip(value);
            if(afterClip==null || !childIds.SetEquals(DirectIds((object)((dynamic)afterClip).Shapes)))
                throw Failure("Изменился состав рисунка PowerClip");
            foreach(var child in children)
            {
                if(Id(child.Shape)!=child.Id)throw Failure("Изменился объект рисунка PowerClip");
                Same(child.Geometry,Bounds(child.Shape,false),"геометрия рисунка PowerClip");
                Same(child.Ink,Bounds(child.Shape,true),"границы рисунка PowerClip");
            }
            dynamic pair=((dynamic)app).CreateShapeRange();pair.Add(frame);pair.Add(ring);
            double[] pairInk=Bounds((object)pair,true);
            if(!SameEdges(ink,pairInk))
            {
                Log.Info("SUB vector perimeter mismatch: frame="+Convert.ToString(frame.Name)+", id="+Id(value)+
                    ", old="+Numbers(ink)+", pair="+Numbers(pairInk)+", geometry="+Numbers(geometry)+
                    ", ring="+Numbers(Bounds((object)ring,true))+", width="+Convert.ToString(((dynamic)style).Width)+
                    ", justification="+Convert.ToString(((dynamic)style).Justification));
                throw new BoundsMismatchException("Изменились совместные границы рамки и обводки");
            }
            return count+1;
        }

        private static void Place(object ring,object frame,bool behind)
        { if(behind)((dynamic)ring).OrderBackOf((dynamic)frame);else ((dynamic)ring).OrderFrontOf((dynamic)frame); }
        private static void SameParents(Parents original,object shape,object frame)
        {
            var current=ReadParents(frame);var actual=ReadParents(shape);
            // Corel rebuilds an implicit PowerClip contents group when children
            // are extracted/deleted. Its StaticID is not a stable parent token.
            if(current.Clip!=original.Clip || (original.Clip==0 && current.Group!=original.Group) ||
                actual.Clip!=current.Clip || actual.Group!=current.Group)
                throw Failure("Изменился контейнер векторной обводки");
        }
        private static Parents ReadParents(object value)
        {
            dynamic shape=value;
            object group=Optional(()=> (object)shape.ParentGroup),clip=Optional(()=> (object)shape.PowerClipParent);
            return new Parents{Group=group==null?0:Id(group),Clip=clip==null?0:Id(clip)};
        }
        private static void RequireNew(object shape,HashSet<int> existing,HashSet<int> pending=null,int allowedId=0)
        {
            var ids=new HashSet<int>();CollectIds(shape,ids,0);
            foreach(int id in ids)
                if(existing.Contains(id) || (pending!=null && id!=allowedId && pending.Contains(id)))
                    throw Failure("Копия обводки содержит существующий объект");
        }
        private static void Capture(object value,List<Child> result,HashSet<int> seen,int depth)
        {
            Guard(depth,seen.Count);int id=Id(value);if(!seen.Add(id))return;
            result.Add(new Child{Shape=value,Id=id,Geometry=Bounds(value,false),Ink=Bounds(value,true)});
            dynamic shape=value;
            if(Convert.ToInt32(shape.Type)==7)foreach(object child in Items((object)shape.Shapes))Capture(child,result,seen,depth+1);
            object clip=Clip(value);if(clip!=null)foreach(object child in Items((object)((dynamic)clip).Shapes))Capture(child,result,seen,depth+1);
        }
        private static void CollectIds(object value,HashSet<int> ids,int depth)
        {
            Guard(depth,ids.Count);if(!ids.Add(Id(value)))return;dynamic shape=value;
            if(Convert.ToInt32(shape.Type)==7)foreach(object child in Items((object)shape.Shapes))CollectIds(child,ids,depth+1);
            object clip=Clip(value);if(clip!=null)foreach(object child in Items((object)((dynamic)clip).Shapes))CollectIds(child,ids,depth+1);
        }
        private static HashSet<int> DirectIds(object shapes)
        {var ids=new HashSet<int>();foreach(object shape in Items(shapes))ids.Add(Id(shape));return ids;}
        private static double[] Bounds(object value,bool outline)
        {
            double x,y,w,h;((dynamic)value).GetBoundingBox(out x,out y,out w,out h,outline);
            // Native clipped leaves can report an empty visible-ink rectangle
            // while their un-clipped geometry remains valid. Compare it exactly.
            if(!PrintExportBounds.Finite(x+y+w+h) || w<0 || h<0)
                throw Failure("Некорректные границы векторного PowerClip");
            return new[]{x,y,w,h};
        }
        private static void Same(double[] before,double[] after,string label)
        {for(int i=0;i<4;i++)if(Math.Abs(before[i]-after[i])>PrintExportBounds.TransferToleranceMm)throw Failure("Изменилась "+label);}
        private static bool SameEdges(double[] before,double[] after)
        {
            double tolerance=PrintExportBounds.TransferToleranceMm;
            return Math.Abs(before[0]-after[0])<=tolerance && Math.Abs(before[1]-after[1])<=tolerance &&
                Math.Abs((before[0]+before[2])-(after[0]+after[2]))<=tolerance &&
                Math.Abs((before[1]+before[3])-(after[1]+after[3]))<=tolerance;
        }
        private static string Numbers(double[] values)=>String.Join(",",Array.ConvertAll(values,v=>v.ToString("0.######",System.Globalization.CultureInfo.InvariantCulture)));
        private static object Clip(object value)=>Optional(()=> (object)((dynamic)value).PowerClip);
        private static object Optional(Func<object> read)
        {
            try{return read();}
            catch(COMException error)when(error.ErrorCode==unchecked((int)0x80004005) || error.ErrorCode==unchecked((int)0x80020009) || error.ErrorCode==unchecked((int)0x80070057)){return null;}
        }
        private static int Id(object value)
        {int id=Convert.ToInt32(((dynamic)value).StaticID);if(id<=0)throw Failure("Corel вернул недоступный объект обводки");return id;}
        private static List<object> Items(object collection){var values=new List<object>();foreach(object value in (dynamic)collection)values.Add(value);return values;}
        private static void Guard(int depth,int count){if(depth>128 || count>=100000)throw Failure("Слишком сложная структура PowerClip");}
        private static InvalidOperationException Failure(string message)=>new InvalidOperationException("PDF не отправлен: "+message+". Исходный документ не изменён.");
    }
}
