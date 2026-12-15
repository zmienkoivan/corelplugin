using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace VanyaTools.Native
{
    // Use this Corel version's own SAFEARRAY record type. The plugin and
    // installer have no build-time dependency on any one version of VGCore.
    internal sealed class StickerPrintPlateArray
    {
        private readonly Type element;
        private readonly MethodInfo create;
        private readonly FieldInfo x, y, kind, flags;
        private readonly object start, line;
        private bool disabled;
        internal int Created { get; private set; }

        private StickerPrintPlateArray(Assembly sdk)
        {
            element=sdk.GetType("Corel.Interop.VGCore.CurveElement",true);
            create=sdk.GetType("Corel.Interop.VGCore.IVGDocument",true).GetMethod("CreateCurveFromArray",
                new[]{element.MakeArrayType().MakeByRefType(),typeof(int)});
            x=element.GetField("PositionX");y=element.GetField("PositionY");
            kind=element.GetField("ElementType");flags=element.GetField("Flags");
            if(create==null || x?.FieldType!=typeof(double) || y?.FieldType!=typeof(double) ||
                kind==null || flags?.FieldType!=typeof(byte))throw new NotSupportedException("VGCore CurveElement");
            start=Enum.Parse(kind.FieldType,"cdrElementStart");
            line=Enum.Parse(kind.FieldType,"cdrElementLine");
        }

        internal static StickerPrintPlateArray For(object doc)
        {
            if(!Marshal.IsComObject(doc))return null;
            try
            {
                var sdk=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>a.GetName().Name=="Corel.Interop.VGCore");
                if(sdk==null)
                {
                    using(var process=Process.GetCurrentProcess())
                    {
                        if(!String.Equals(process.ProcessName,"CorelDRW",StringComparison.OrdinalIgnoreCase))return null;
                        var path=Path.Combine(Path.GetDirectoryName(process.MainModule.FileName),"Assemblies","Corel.Interop.VGCore.dll");
                        if(!File.Exists(path))return null;
                        sdk=Assembly.LoadFrom(path);
                    }
                }
                return new StickerPrintPlateArray(sdk);
            }
            catch(Exception e) when(!(e is OutOfMemoryException))
            {
                Log.Info("Plate array API unavailable: "+e.Message);
                return null;
            }
        }

        internal object TryCreate(object doc,IReadOnlyList<PathFigure> figures,double left,double top)
        {
            if(disabled)return null;
            try
            {
                int count=0;
                foreach(var f in figures)
                {
                    if(f.Segments.Count!=1 || !(f.Segments[0] is PolyLineSegment poly) || poly.Points.Count<2)return null;
                    count+=poly.Points.Count+2;
                }
                var array=Array.CreateInstance(element,count);
                int i=0;
                void Put(Point p,object type,byte bits)
                {
                    var r=Activator.CreateInstance(element);
                    x.SetValue(r,left+p.X);y.SetValue(r,top-p.Y);kind.SetValue(r,type);flags.SetValue(r,bits);
                    array.SetValue(r,i++);
                }
                // Mirror Corel GetCurveInfo for a closed straight-line subpath:
                // the last user vertex starts the path and repeats at the end.
                const byte valid=128,user=4,closed=8;
                foreach(var f in figures)
                {
                    var points=((PolyLineSegment)f.Segments[0]).Points;
                    var last=points[points.Count-1];
                    Put(last,start,valid|user|closed);
                    Put(f.StartPoint,line,valid|user);
                    for(int j=0;j<points.Count-1;j++)Put(points[j],line,valid|user);
                    Put(last,line,valid|closed);
                }
                dynamic result=create.Invoke(doc,new object[]{array,count});
                if(result==null || !Convert.ToBoolean(result.Closed) ||
                    Convert.ToInt32(result.Nodes.Count)!=count-figures.Count ||
                    Convert.ToInt32(result.SubPaths.Count)!=figures.Count)
                    throw new InvalidOperationException("VGCore returned an incomplete curve");
                Created++;
                return (object)result;
            }
            catch(Exception e) when(!(e.GetBaseException() is OutOfMemoryException))
            {
                // Both paths build only detached curves. Retry this batch
                // using individual line segments and keep that mode for the job.
                disabled=true;
                Log.Info("Plate array fallback: "+e.GetBaseException().Message);
                return null;
            }
        }
    }
}
