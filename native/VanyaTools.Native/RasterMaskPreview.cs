using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace VanyaTools.Native
{
    // Preview geometry stays in physical coordinates. Zoom changes only the
    // outer transform; finished strokes are never widened again on mouse move.
    internal sealed class RasterMaskPreview
    {
        private sealed class Entry { internal RasterMaskShape Shape; internal Geometry Geometry; }
        private sealed class Layer
        {
            internal readonly List<Entry> Entries=new List<Entry>();
            internal Geometry Geometry=new GeometryGroup{FillRule=FillRule.Nonzero};
        }
        private readonly Layer[] _cache;
        private readonly List<RasterMaskShape>[] _layers;
        private GeometryGroup _active;
        private RasterMaskTool _tool;
        private double _radius;
        private int _points;
        private RasterMaskShape _finished;
        private Geometry _finishedGeometry;
        internal int GeometryBuilds {get;private set;}
        internal RasterMaskPreview(List<RasterMaskShape>[] layers)
        {
            _layers=layers;_cache=new Layer[layers.Length];for(int i=0;i<layers.Length;i++)_cache[i]=new Layer();
        }
        internal void Begin(RasterMaskTool tool,double radius)
        { _tool=tool;_radius=radius;_points=0;_active=new GeometryGroup{FillRule=FillRule.Nonzero}; }
        internal Geometry Active(IList<RasterMaskPoint> points)
        {
            if(_active==null)return null;
            if(!Freehand(_tool))return Build(new RasterMaskShape(_tool,new[]{points[0],points[1]},_radius));
            for(int i=_points;i<points.Count;i++)
            {
                if(i==1)_active.Children.Clear(); // first span already includes the starting round cap
                var part=i==0?new[]{points[0]}:new[]{points[i-1],points[i]};
                _active.Children.Add(Build(new RasterMaskShape(_tool,part,_radius)));
            }
            _points=points.Count;return _active;
        }
        internal void End(RasterMaskShape committed,IList<RasterMaskPoint> points)
        {
            if(committed!=null){_finished=committed;_finishedGeometry=Active(points);if(_finishedGeometry.CanFreeze)_finishedGeometry.Freeze();}
            _active=null;_points=0;
        }
        internal Geometry Committed(int index)
        {
            var layer=_layers[index];var cache=_cache[index];int common=Math.Min(layer.Count,cache.Entries.Count);
            if(common>0&&!ReferenceEquals(layer[common-1],cache.Entries[common-1].Shape))common=0;
            if(common<cache.Entries.Count)
            {
                cache.Entries.RemoveRange(common,cache.Entries.Count-common);cache.Geometry=new GeometryGroup{FillRule=FillRule.Nonzero};
                foreach(var item in cache.Entries)cache.Geometry=Apply(cache.Geometry,item.Geometry,item.Shape.Tool);
            }
            for(int i=cache.Entries.Count;i<layer.Count;i++)
            {
                var shape=layer[i];Geometry geometry=ReferenceEquals(shape,_finished)?_finishedGeometry:Build(shape);
                cache.Entries.Add(new Entry{Shape=shape,Geometry=geometry});cache.Geometry=Apply(cache.Geometry,geometry,shape.Tool);
                if(ReferenceEquals(shape,_finished)){_finished=null;_finishedGeometry=null;}
            }
            return cache.Geometry;
        }
        internal void Invalidate()
        {
            foreach(var cache in _cache){cache.Entries.Clear();cache.Geometry=new GeometryGroup{FillRule=FillRule.Nonzero};}_finished=null;_finishedGeometry=null;
        }
        internal static Geometry Apply(Geometry before,Geometry part,RasterMaskTool tool)
        {
            if(part==null)return before;
            if(tool==RasterMaskTool.Eraser)return new CombinedGeometry(GeometryCombineMode.Exclude,before,part);
            if(before is GeometryGroup group&&!group.IsFrozen){group.Children.Add(part);return group;}
            var added=new GeometryGroup{FillRule=FillRule.Nonzero};added.Children.Add(before);added.Children.Add(part);return added;
        }
        private Geometry Build(RasterMaskShape shape)
        {
            GeometryBuilds++;var geometry=Draw(shape);if(geometry.CanFreeze)geometry.Freeze();return geometry;
        }
        private static bool Freehand(RasterMaskTool tool)=>tool==RasterMaskTool.Brush||tool==RasterMaskTool.Eraser;
        internal static Geometry Draw(RasterMaskShape shape)
        {
            var points=shape.Points;var first=new Point(points[0].X,points[0].Y);
            if(!Freehand(shape.Tool))
            {
                var bounds=new Rect(first,new Point(points[1].X,points[1].Y));return shape.Tool==RasterMaskTool.Rectangle?(Geometry)new RectangleGeometry(bounds):new EllipseGeometry(bounds);
            }
            if(points.Length==1)return new EllipseGeometry(first,shape.Radius,shape.Radius);
            if(points.Length>2)
            {
                var spans=new GeometryGroup{FillRule=FillRule.Nonzero};for(int i=1;i<points.Length;i++)spans.Children.Add(Draw(new RasterMaskShape(shape.Tool,new[]{points[i-1],points[i]},shape.Radius)));return spans;
            }
            double dx=points[1].X-points[0].X,dy=points[1].Y-points[0].Y,length=Math.Sqrt(dx*dx+dy*dy);
            if(length==0)return new EllipseGeometry(first,shape.Radius,shape.Radius);
            // An exact stadium avoids widening/flattening a stroked path on the
            // UI thread. Its rounded ends match the analytic rasterizer's disks.
            return new RectangleGeometry(new Rect(-shape.Radius,-shape.Radius,length+2*shape.Radius,2*shape.Radius),shape.Radius,shape.Radius)
            {Transform=new MatrixTransform(dx/length,dy/length,-dy/length,dx/length,first.X,first.Y)};
        }
    }
}
