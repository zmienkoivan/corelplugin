[CmdletBinding()]
param([string]$AssemblyPath='')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationCore,WindowsBase
$repo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if(-not $AssemblyPath){$AssemblyPath=Join-Path $repo 'native\VanyaTools.Native\bin\x64\Release\net48\VanyaTools.Native.dll'}
$assembly=[Reflection.Assembly]::LoadFrom($AssemblyPath)
$refs=@([Windows.Media.Geometry].Assembly.Location,[Windows.Point].Assembly.Location,[System.Linq.Enumerable].Assembly.Location)
Add-Type -ReferencedAssemblies $refs -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
public static class LoftRenderingChecks {
    public static int Run(Assembly assembly) {
        var method=assembly.GetType("VanyaTools.Native.LoftPartitionScene").GetMethod("Extrude",BindingFlags.Static|BindingFlags.NonPublic);
        int checks=0;
        Action<bool,string> check=(ok,message)=>{if(!ok)throw new Exception(message);checks++;};
        Func<Geometry,Func<double,double,double,Point3D>,double[],bool,MeshGeometry3D> extrude=(geometry,map,levels,smooth)=>{
            var mesh=new MeshGeometry3D();method.Invoke(null,new object[]{mesh,geometry,2.0,map,levels,smooth,null});return mesh;
        };
        Func<MeshGeometry3D,double> area=mesh=>{
            double sum=0;
            var triangles=new HashSet<string>();
            for(int i=0;i<mesh.TriangleIndices.Count;i+=3) {
                var indices=new[]{mesh.TriangleIndices[i],mesh.TriangleIndices[i+1],mesh.TriangleIndices[i+2]};
                var a=mesh.Positions[indices[0]];var b=mesh.Positions[indices[1]];var c=mesh.Positions[indices[2]];
                var cross=Vector3D.CrossProduct(b-a,c-a);sum+=cross.Length/2;
                foreach(int j in indices)check(Math.Abs(mesh.Normals[j].Length-1)<1e-8,"Invalid normal length");
                var normal=mesh.Normals[indices[0]]+mesh.Normals[indices[1]]+mesh.Normals[indices[2]];
                check(Vector3D.DotProduct(cross,normal)>0,"Triangle winding disagrees with normal");
                string key=String.Join(";",indices.Select(j=>String.Format(System.Globalization.CultureInfo.InvariantCulture,"{0:F6},{1:F6},{2:F6}",mesh.Positions[j].X,mesh.Positions[j].Y,mesh.Positions[j].Z)).OrderBy(s=>s));
                check(triangles.Add(key),"Duplicate internal triangle");
            }
            return sum;
        };
        var plate=Geometry.Combine(new RectangleGeometry(new Rect(0,0,10,8)),new RectangleGeometry(new Rect(3,3,4,2)),GeometryCombineMode.Exclude,null);
        var flat=extrude(plate,(u,v,s)=>new Point3D(u,v,s),Enumerable.Range(1,15).Select(i=>i*.5).ToArray(),true);
        check(Math.Abs(area(flat)-240)<.0001,"Internal subdivision caps changed physical surface area");
        var edgeMethod=assembly.GetType("VanyaTools.Native.LoftPartitionScene").GetMethod("EdgeLines",BindingFlags.Static|BindingFlags.NonPublic);
        var cutEdges=(Point3DCollection)edgeMethod.Invoke(null,new object[]{plate,2.0,new Func<double,double,double,Point3D>((u,v,s)=>new Point3D(u,v,s)),new[]{1.0,2,3,4,5,6,7},null});
        check(cutEdges.IsFrozen && cutEdges.Count>0 && cutEdges.Count%2==0,"Invalid physical contour collection");
        for(int i=0;i<cutEdges.Count;i+=2) {
            var p=cutEdges[i];var q=cutEdges[i+1];var middle=new Point((p.X+q.X)/2,(p.Y+q.Y)/2);var normal=new Vector(-(q.Y-p.Y),q.X-p.X);normal.Normalize();
            bool left=plate.FillContains(middle+normal*.02,.00001,ToleranceType.Absolute),right=plate.FillContains(middle-normal*.02,.00001,ToleranceType.Absolute);
            check(left!=right,"Contour includes an internal tessellation seam");
        }
        for(int i=0;i<flat.TriangleIndices.Count;i+=3) {
            int a=flat.TriangleIndices[i],b=flat.TriangleIndices[i+1],c=flat.TriangleIndices[i+2];var normal=flat.Normals[a];
            if(Math.Abs(normal.Z)>.1)continue;
            var p=flat.Positions[a];var q=flat.Positions[b];var r=flat.Positions[c];var center=new Point((p.X+q.X+r.X)/3,(p.Y+q.Y+r.Y)/3);
            check(!plate.FillContains(center+new Vector(normal.X,normal.Y)*.02,.00001,ToleranceType.Absolute),"Cut-edge normal points into solid");
            check(plate.FillContains(center-new Vector(normal.X,normal.Y)*.02,.00001,ToleranceType.Absolute),"Cut-edge normal points away from its wall");
        }
        double angle=Math.PI/2;
        var bend=extrude(new RectangleGeometry(new Rect(0,0,10,angle)),(u,v,s)=>new Point3D(u,(3+s)*Math.Sin(v),(3+s)*Math.Cos(v)),
            Enumerable.Range(1,23).Select(i=>angle*i/24).ToArray(),true);
        check(Math.Abs(area(bend)-(60*angle+12*angle+40))<.15,"Bend surface has internal walls");
        int smoothVertices=0;
        for(int i=0;i<bend.TriangleIndices.Count;i+=3) {
            var indices=new[]{bend.TriangleIndices[i],bend.TriangleIndices[i+1],bend.TriangleIndices[i+2]};
            var radii=indices.Select(j=>Math.Sqrt(bend.Positions[j].Y*bend.Positions[j].Y+bend.Positions[j].Z*bend.Positions[j].Z)).ToArray();
            if(radii.Max()-radii.Min()>1e-5)continue;
            foreach(int j in indices) {
                var p=bend.Positions[j];var radial=new Vector3D(0,p.Y,p.Z);radial.Normalize();if(radii[0]<3)radial=-radial;
                check(Vector3D.DotProduct(radial,bend.Normals[j])>1-1e-10,"Bend shading uses a flat facet normal");smoothVertices++;
            }
        }
        check(smoothVertices>=24*12,"Bend smoothing not exercised");return checks;
    }
}
'@
$count=[LoftRenderingChecks]::Run($assembly)
Write-Output "Passed $count physical-surface, outward-normal and smooth-bend checks."
