[CmdletBinding()]
param([string]$AssemblyPath='')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase,System.Xaml
$repo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if(-not $AssemblyPath){$AssemblyPath=Join-Path $repo 'native\VanyaTools.Native\bin\x64\Release\net48\VanyaTools.Native.dll'}
$a=[Reflection.Assembly]::LoadFrom($AssemblyPath)
$o=[Activator]::CreateInstance($a.GetType('VanyaTools.Native.LoftPartitionOptions'),$true)
$w=[Activator]::CreateInstance($a.GetType('VanyaTools.Native.LoftPartition3DWindow'),[Reflection.BindingFlags]'Instance,Public,NonPublic',$null,@($o,$null),$null)
$references=@([Windows.Window].Assembly.Location,[Windows.Media.Media3D.Point3D].Assembly.Location,[Windows.Point].Assembly.Location,[System.Xaml.XamlReader].Assembly.Location,[System.Linq.Enumerable].Assembly.Location)
Add-Type -ReferencedAssemblies $references -TypeDefinition @'
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
public static class LoftViewChecks {
    public static int Run(Window w, Assembly assembly, object options) {
        var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        Func<string,object> get=name=>w.GetType().GetField(name,flags).GetValue(w);
        Action<string,object> set=(name,value)=>w.GetType().GetField(name,flags).SetValue(w,value);
        Action<string,object[]> invoke=(name,args)=>w.GetType().GetMethod(name,flags).Invoke(w,args);
        int checks=0;
        Action<bool,string> check=(ok,message)=>{if(!ok)throw new Exception(message);checks++;};
        Action<double,double,string> near=(actual,expected,message)=>check(Math.Abs(actual-expected)<.00001,message+": "+actual+" != "+expected);
        var root=(FrameworkElement)w.Content;
        root.Measure(new Size(1200,800));root.Arrange(new Rect(0,0,1200,800));root.UpdateLayout();
        var viewport=(Viewport3D)get("_viewport");var camera=(PerspectiveCamera)get("_camera");
        Func<Point3D,Point> project=p=>{
            var forward=camera.LookDirection;forward.Normalize();
            var right=Vector3D.CrossProduct(forward,camera.UpDirection);right.Normalize();
            var up=Vector3D.CrossProduct(right,forward);up.Normalize();
            var v=p-camera.Position;double depth=Vector3D.DotProduct(v,forward);
            double focal=viewport.ActualWidth/(2*Math.Tan(camera.FieldOfView*Math.PI/360));
            return new Point(viewport.ActualWidth/2+focal*Vector3D.DotProduct(v,right)/depth,
                viewport.ActualHeight/2-focal*Vector3D.DotProduct(v,up)/depth);
        };
        invoke("Fit",new object[0]);
        foreach(double yaw in new[]{-150.0,-25,0,80,179})foreach(double pitch in new[]{-70.0,0,18,70}) {
            set("_yaw",yaw);set("_pitch",pitch);invoke("Fit",new object[0]);
            var pivot=new Point3D(700,1800,37);var before=project(pivot);double radius=(camera.Position-pivot).Length;
            invoke("Orbit",new object[]{pivot,71.0,-33.0});var after=project(pivot);
            near(after.X,before.X,"Orbit moved cursor anchor X");near(after.Y,before.Y,"Orbit moved cursor anchor Y");
            near((camera.Position-pivot).Length,radius,"Orbit changed pivot radius");
            foreach(double factor in new[]{.84,1.3,.01,100.0}) {
                before=project(pivot);invoke("Zoom",new object[]{pivot,factor});after=project(pivot);
                near(after.X,before.X,"Zoom moved anchor X");near(after.Y,before.Y,"Zoom moved anchor Y");
            }
        }
        set("_yaw",0.0);set("_pitch",0.0);invoke("Fit",new object[0]);
        check(project(new Point3D(0,1000,0)).X<project(new Point3D(3000,1000,0)).X,"Front view mirrors drawing left/right");
        var target=(Point3D)get("_target");
        var models=(IDictionary)get("_models");var visible=(IList)get("_visible");var alpha=(IDictionary)get("_alpha");var objects=(Model3DGroup)get("_objects");
        var mesh=new MeshGeometry3D();
        foreach(var p in new[]{new Point3D(target.X-200,target.Y-120,target.Z),new Point3D(target.X+200,target.Y-120,target.Z),new Point3D(target.X+200,target.Y+120,target.Z),new Point3D(target.X-200,target.Y+120,target.Z)})mesh.Positions.Add(p);
        foreach(int i in new[]{0,2,1,0,3,2})mesh.TriangleIndices.Add(i);
        var gm=new GeometryModel3D(mesh,new DiffuseMaterial(Brushes.Blue));gm.BackMaterial=gm.Material;gm.Transform=new TranslateTransform3D(40,-30,-120);
        var itemType=assembly.GetType("VanyaTools.Native.LoftSceneItem");var item=Activator.CreateInstance(itemType,true);
        models.Add(gm,item);visible.Add(gm);alpha.Add(gm,(byte)128);invoke("Camera",new object[0]);
        var bitmap=new RenderTargetBitmap(1200,800,96,96,PixelFormats.Pbgra32);bitmap.Render(root);
        var expectedPoint=gm.Transform.Transform(target);var pixel=project(expectedPoint);
        var hit=w.GetType().GetMethod("Hit",flags).Invoke(w,new object[]{pixel});
        check(hit!=null,"No hit on transformed test surface");
        var picked=(Point3D)w.GetType().GetMethod("PivotAt",flags).Invoke(w,new object[]{pixel});
        near((picked-expectedPoint).Length,0,"Picked point was transformed twice");
        objects.Children.Clear();models.Clear();visible.Clear();alpha.Clear();
        var blankPixel=new Point(57,113);
        var planePoint=(Point3D)w.GetType().GetMethod("PivotAt",flags).Invoke(w,new object[]{blankPixel});
        var projection=project(planePoint);near(projection.X,blankPixel.X,"Empty-space pivot X");near(projection.Y,blankPixel.Y,"Empty-space pivot Y");
        var scene=assembly.GetType("VanyaTools.Native.LoftPartitionScene").GetMethod("Build").Invoke(null,new object[]{options,true});
        set("_scene",scene);
        foreach(var obj in (IEnumerable)scene.GetType().GetField("Items").GetValue(scene)) {
            var geometry=(MeshGeometry3D)itemType.GetField("Mesh").GetValue(obj);
            foreach(var normal in geometry.Normals)check(!Double.IsNaN(normal.LengthSquared) && Math.Abs(normal.LengthSquared-1)<1e-6,"Non-unit or invalid render normal");
            models.Add(new GeometryModel3D{Geometry=geometry},obj);
        }
        invoke("RefreshModels",new object[0]);invoke("Fit",new object[0]);
        var metal=(Slider)get("_metalTransparency");var glass=(Slider)get("_glassTransparency");
        check(metal.Value==0,"Default solid view must be opaque");
        var outlines=(GeometryModel3D)get("_contours");var edgeToggle=(CheckBox)get("_edges");
        check(outlines.Geometry!=null && ((MeshGeometry3D)outlines.Geometry).TriangleIndices.Count>0,"Physical cut contours missing");
        Action edgeWidth=()=>{
            var edges=(MeshGeometry3D)outlines.Geometry;var p=project(edges.Positions[0]);var q=project(edges.Positions[1]);
            check(Math.Abs((p-q).Length-1)<.002,"Contour width changes with perspective scale");
        };
        edgeWidth();invoke("Zoom",new object[]{target,.8});edgeWidth();
        edgeToggle.IsChecked=false;check(outlines.Geometry==null,"Contour toggle ignored");edgeToggle.IsChecked=true;
        var keyLight=(DirectionalLight)get("_keyLight");
        Func<double> lightAngle=()=>{var direction=keyLight.Direction;direction.Normalize();var view=camera.LookDirection;view.Normalize();return Vector3D.DotProduct(direction,view);};
        double angleBefore=lightAngle();invoke("Orbit",new object[]{target,90.0,20.0});near(lightAngle(),angleBefore,"Key light moved away from the viewing angle");
        metal.Value=65;glass.Value=90;
        foreach(DictionaryEntry pair in models) {
            var model=(GeometryModel3D)pair.Key;string kind=(string)itemType.GetField("Kind").GetValue(pair.Value);
            var material=(MaterialGroup)model.Material;var color=((SolidColorBrush)((DiffuseMaterial)material.Children[0]).Brush).Color;
            check(color.A==(byte)Math.Round(255*(kind=="glass"?.1:.35)),"Transparency ignored for "+kind);
            check(material.IsFrozen,"Material not cached/frozen");
            if(kind!="glass")check(!material.Children.OfType<SpecularMaterial>().Any(),"Metal has a hard specular highlight");
            if(kind=="vertical")check(color.B>color.R && color.B>180,"Frame material is not bright blue");
        }
        Action ordered=()=>{
            var forward=camera.LookDirection;forward.Normalize();double previous=double.MaxValue;
            foreach(GeometryModel3D model in objects.Children) {
                var b=model.Bounds;var center=new Point3D(b.X+b.SizeX/2,b.Y+b.SizeY/2,b.Z+b.SizeZ/2);
                double depth=Vector3D.DotProduct(center-camera.Position,forward);
                check(depth<=previous+.00001,"Translucent parts not sorted by camera depth");previous=depth;
            }
        };
        ordered();invoke("Orbit",new object[]{target,170.0,20.0});ordered();
        metal.Value=0;bool sawTransparent=false;
        foreach(GeometryModel3D model in objects.Children) {
            byte a=(byte)alpha[model];if(a<255)sawTransparent=true;else check(!sawTransparent,"Opaque geometry drawn after translucent glass");
        }
        check(objects.Children.Count==192,"View lost parts after appearance changes");
        return checks;
    }
}
'@
try{$count=[LoftViewChecks]::Run($w,$a,$o);Write-Output "Passed $count cursor-orbit, hit-test, zoom and transparency checks."}finally{$w.Close()}
