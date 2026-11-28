using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using VanyaTools.Native;

internal static partial class Program
{
    private static void MaskPreviewChecks()
    {
        var layers=new[]{new List<RasterMaskShape>()};
        for(int stroke=0;stroke<24;stroke++)
        {
            var points=Enumerable.Range(0,40).Select(i=>new RasterMaskPoint(5+i*1.5,5+stroke*1.8+Math.Sin(i*.22)*3)).ToArray();
            layers[0].Add(new RasterMaskShape(stroke%6==5?RasterMaskTool.Eraser:RasterMaskTool.Brush,points,.8));
        }
        var cached=new RasterMaskPreview(layers);cached.Committed(0);int initial=cached.GeometryBuilds;
        Check(initial==24,"Committed mask geometry was not cached once");
        for(int frame=0;frame<100;frame++)cached.Committed(0);
        Check(cached.GeometryBuilds==initial,"Viewport/cursor refresh rebuilt finished strokes");
        var active=new List<RasterMaskPoint>{new RasterMaskPoint(10,20)};cached.Begin(RasterMaskTool.Brush,.6);
        var watch=Stopwatch.StartNew();
        for(int frame=0;frame<80;frame++){active.Add(new RasterMaskPoint(10+frame*.4,20+Math.Sin(frame*.1)));cached.Committed(0);cached.Active(active);}
        watch.Stop();long incremental=watch.ElapsedMilliseconds;
        Check(cached.GeometryBuilds==initial+active.Count,"Active preview rebuilt old points instead of appending new spans");
        var committed=new RasterMaskShape(RasterMaskTool.Brush,active.ToArray(),.6);int built=cached.GeometryBuilds;cached.End(committed,active);layers[0].Add(committed);cached.Committed(0);
        Check(cached.GeometryBuilds==built,"Mouse-up widened the already drawn stroke again");
        watch.Restart();for(int frame=0;frame<80;frame++)foreach(var shape in layers[0])PreviousMaskGeometry(shape);watch.Stop();
        Console.WriteLine("Mask geometry benchmark: 80 moves, 24 finished strokes; incremental="+incremental+" ms, previous full rebuild="+watch.ElapsedMilliseconds+" ms.");

        layers[0].Clear();cached.Invalidate();
        layers[0].Add(new RasterMaskShape(RasterMaskTool.Brush,new[]{new RasterMaskPoint(3,10),new RasterMaskPoint(18,10)},2));
        layers[0].Add(new RasterMaskShape(RasterMaskTool.Eraser,new[]{new RasterMaskPoint(10,6),new RasterMaskPoint(10,14)},1));
        layers[0].Add(new RasterMaskShape(RasterMaskTool.Brush,new[]{new RasterMaskPoint(10,10)},.5));
        Geometry expected=new GeometryGroup{FillRule=FillRule.Nonzero};foreach(var shape in layers[0])expected=RasterMaskPreview.Apply(expected,RasterMaskPreview.Draw(shape),shape.Tool);
        Geometry actual=cached.Committed(0);for(int y=1;y<60;y++)for(int x=1;x<85;x++){var at=new Point(x*.25,y*.25);Check(actual.FillContains(at)==expected.FillContains(at),"Cached mask changed brush/eraser operation order");}
        var removed=layers[0].Last();layers[0].RemoveAt(layers[0].Count-1);Check(!cached.Committed(0).FillContains(new Point(10,10)),"Undo cache retained the restored dot");layers[0].Add(removed);Check(cached.Committed(0).FillContains(new Point(10,10)),"Redo cache failed to restore dot");

        active=new List<RasterMaskPoint>{new RasterMaskPoint(5,5),new RasterMaskPoint(11,7),new RasterMaskPoint(7,13),new RasterMaskPoint(16,14)};
        foreach(var tool in new[]{RasterMaskTool.Brush,RasterMaskTool.Eraser})
        {
            cached.Begin(tool,1.2);
            var screenA=new GeometryGroup{FillRule=FillRule.Nonzero,Transform=new ScaleTransform(100,100)};
            screenA.Children.Add(cached.Active(active));
            var screenB=new GeometryGroup{FillRule=FillRule.Nonzero,Transform=new ScaleTransform(100,100)};
            screenB.Children.Add(RasterMaskPreview.Draw(new RasterMaskShape(tool,active.ToArray(),1.2)));
            // Test at preview-pixel scale, including overlaps at sharp turns.
            for(int y=0;y<35;y++)for(int x=0;x<40;x++)
            {
                var at=new Point(x*.5+.17,y*.5+.13);double distance=DistanceToStroke(active,at);
                if(Math.Abs(distance-1.2)<.025)continue;
                var pixel=new Point(at.X*100,at.Y*100);
                Check(screenA.FillContains(pixel,.0001,ToleranceType.Absolute)==(distance<1.2)&&screenB.FillContains(pixel,.0001,ToleranceType.Absolute)==(distance<1.2),"Round-join preview disagrees with analytic brush coverage at "+at+"; distance="+distance);
            }
            cached.End(null,active);
        }
    }
    private static double DistanceToStroke(IList<RasterMaskPoint> points,Point at)
    {
        double distance=Double.MaxValue;
        for(int p=1;p<points.Count;p++)
        {
            var a=points[p-1];var b=points[p];double dx=b.X-a.X,dy=b.Y-a.Y;
            double t=Math.Max(0,Math.Min(1,((at.X-a.X)*dx+(at.Y-a.Y)*dy)/(dx*dx+dy*dy)));
            distance=Math.Min(distance,Math.Sqrt(Math.Pow(at.X-a.X-t*dx,2)+Math.Pow(at.Y-a.Y-t*dy,2)));
        }
        return distance;
    }
    private static Geometry PreviousMaskGeometry(RasterMaskShape shape)
    {
        var line=new StreamGeometry();using(var context=line.Open()){context.BeginFigure(new Point(shape.Points[0].X,shape.Points[0].Y),false,false);foreach(var point in shape.Points.Skip(1))context.LineTo(new Point(point.X,point.Y),true,false);}
        return line.GetWidenedPathGeometry(new Pen(Brushes.Black,shape.Radius*2){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round},.01,ToleranceType.Absolute);
    }
}
