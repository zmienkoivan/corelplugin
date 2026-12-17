using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace VanyaTools.Native
{
    internal sealed class TpuReliefMesh
    {
        internal MeshGeometry3D Top,Sides;
        internal static TpuReliefMesh Build(TpuReliefRender image,CancellationToken cancel=default(CancellationToken))
        {
            cancel.ThrowIfCancellationRequested();
            var src=image.Source;int nx=Math.Min(320,src.Width-1),ny=Math.Min(320,src.Height-1);var top=new MeshGeometry3D();var sides=new MeshGeometry3D();var valid=new bool[(nx+1)*(ny+1)];
            var height=image.Height;
            if(image.Settings.Texture==4&&Math.Max(src.WidthMm/nx,src.HeightMm/ny)>.1)
                height=TpuReliefThreads.MaskedBlur(height,src.White,src.Width,src.Height,Math.Max(1,(int)Math.Ceiling(Math.Max(src.Width/(double)nx,src.Height/(double)ny))),cancel);
            for(int y=0;y<=ny;y++)
            {
              cancel.ThrowIfCancellationRequested();for(int x=0;x<=nx;x++){
                double u=x/(double)nx,v=y/(double)ny;int px=Math.Min(src.Width-1,(int)Math.Round(u*(src.Width-1))),py=Math.Min(src.Height-1,(int)Math.Round(v*(src.Height-1))),p=py*src.Width+px;
                // The camera looks from +Z. The top bitmap row must be farthest away.
                top.Positions.Add(new Point3D((u-.5)*src.WidthMm,height[p],(v-.5)*src.HeightMm));top.TextureCoordinates.Add(new Point(u,v));valid[y*(nx+1)+x]=src.White[p]>5;
                int l=py*src.Width+Math.Max(0,px-1),r=py*src.Width+Math.Min(src.Width-1,px+1),up=Math.Max(0,py-1)*src.Width+px,down=Math.Min(src.Height-1,py+1)*src.Width+px;
                double dx=(height[r]-height[l])/(2*src.WidthMm/src.Width),dz=(height[down]-height[up])/(2*src.HeightMm/src.Height);
                var normal=new Vector3D(-dx,1,-dz);normal.Normalize();top.Normals.Add(normal);
              }
            }
            for(int y=0;y<ny;y++)
            {
              cancel.ThrowIfCancellationRequested();for(int x=0;x<nx;x++){
                int a=y*(nx+1)+x,b=a+1,c=a+nx+1,d=c+1;
                Tri(a,c,b);Tri(b,c,d);
                if(valid[a]&&valid[b]&&(y==0||!valid[a-nx-1]||!valid[b-nx-1]))Side(a,b);
                if(valid[a]&&valid[c]&&(x==0||!valid[a-1]||!valid[c-1]))Side(c,a);
                if(valid[b]&&valid[d]&&(x==nx-1||!valid[b+1]||!valid[d+1]))Side(b,d);
                if(valid[c]&&valid[d]&&(y==ny-1||!valid[c+nx+1]||!valid[d+nx+1]))Side(d,c);
              }
            }
            top.Freeze();sides.Freeze();return new TpuReliefMesh{Top=top,Sides=sides};
            void Tri(int a,int b,int c)
            {
                // A stroke may pass between every vertex of a coarse triangle.
                // Local artwork uses its full-resolution alpha to clip the surface.
                if(src.FromArtwork||valid[a]&&valid[b]&&valid[c])
                {top.TriangleIndices.Add(a);top.TriangleIndices.Add(b);top.TriangleIndices.Add(c);}
            }
            void Side(int a,int b)
            {
                int p=sides.Positions.Count;var aa=top.Positions[a];var bb=top.Positions[b];sides.Positions.Add(aa);sides.Positions.Add(bb);sides.Positions.Add(new Point3D(aa.X,0,aa.Z));sides.Positions.Add(new Point3D(bb.X,0,bb.Z));
                foreach(int index in new[]{p,p+1,p+2,p+1,p+3,p+2})sides.TriangleIndices.Add(index);
            }
        }
    }
    internal sealed class TpuReliefScene : Border
    {
        private readonly Viewport3D _viewport=new Viewport3D();private readonly Model3DGroup _model=new Model3DGroup();private readonly PerspectiveCamera _camera=new PerspectiveCamera{FieldOfView=36};
        private readonly ScaleTransform3D _scale=new ScaleTransform3D(1,1,1);
        private double _radius=40,_distance=150,_yaw=-20,_pitch=40;private Point? _previous;
        private TpuReliefRender _render;private GeometryModel3D _top;
        internal bool ShowColor=true,ShowClear=true;
        internal TpuReliefScene()
        {
            Background=new SolidColorBrush(Color.FromRgb(229,232,235));ClipToBounds=true;Child=_viewport;_viewport.Camera=_camera;_viewport.Children.Add(new ModelVisual3D{Content=_model});SizeChanged+=(_,__)=>Fit();
        }
        internal void Set(TpuReliefRender image,TpuReliefMesh mesh,bool exaggerate)
        {
            bool initial=_render==null;_render=image;_model.Children.Clear();
            if(initial&&image.Source.FromArtwork){_pitch=52;_yaw=-12;}
            _model.Children.Add(new AmbientLight(Color.FromRgb(110,110,110)));_model.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-.5,-1,-.5)));_model.Children.Add(new DirectionalLight(Color.FromRgb(140,145,150),new Vector3D(.5,-.3,1)));
            _scale.ScaleY=exaggerate?4:1;_top=new GeometryModel3D{Geometry=mesh.Top,Transform=_scale};_model.Children.Add(_top);
            var sideMaterial=new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(95,98,102)));_model.Children.Add(new GeometryModel3D(mesh.Sides,sideMaterial){BackMaterial=sideMaterial,Transform=_scale});
            Material();_radius=Math.Sqrt(image.Source.WidthMm*image.Source.WidthMm+image.Source.HeightMm*image.Source.HeightMm)/2;
            if(initial)Fit();else Camera();
        }
        internal void Material()
        {
            if(_top==null)return;
            bool threads=_render.PreviewColor!=null;
            Brush color;
            if(threads) color=new ImageBrush(ShowColor?_render.PreviewColor:_render.PreviewNeutral);
            else if(ShowColor) color=new ImageBrush(_render.Color);
            else if(_render.Source.FromArtwork)
            {
                if(_render.PreviewNeutral==null)
                {
                    var src=_render.Source;
                    var neutral=new byte[src.Width*src.Height*4];
                    for(int i=0;i<neutral.Length;i+=4)
                    {
                        neutral[i]=neutral[i+1]=neutral[i+2]=226;
                        neutral[i+3]=src.Color[i+3];
                    }
                    _render.PreviewNeutral=BitmapSource.Create(src.Width,src.Height,96,96,PixelFormats.Bgra32,null,neutral,src.Width*4);
                    _render.PreviewNeutral.Freeze();
                }
                color=new ImageBrush(_render.PreviewNeutral);
            }
            else color=new SolidColorBrush(Color.FromRgb(225,226,228));
            color.Freeze();
            var material=new MaterialGroup();
            if(threads){material.Children.Add(new DiffuseMaterial(Brushes.Black));material.Children.Add(new EmissiveMaterial(color));}
            else material.Children.Add(new DiffuseMaterial(color));
            if(ShowClear){var gloss=new ImageBrush(_render.Gloss){Stretch=Stretch.Fill};gloss.Freeze();material.Children.Add(new SpecularMaterial(gloss,70));}material.Freeze();_top.Material=_top.BackMaterial=material;
        }
        internal void Exaggerate(bool enabled){_scale.ScaleY=enabled?4:1;}
        internal void View(double pitch){_pitch=pitch;_yaw=0;Fit();}
        internal void Fit(){double aspect=ActualHeight>0?ActualWidth/ActualHeight:1;_distance=_radius/Math.Sin(Math.Atan(Math.Tan(Math.PI/10)*Math.Min(1,aspect)))*1.1;Camera();}
        private void Camera(){double a=_yaw*Math.PI/180,b=_pitch*Math.PI/180;var direction=new Vector3D(Math.Sin(a)*Math.Cos(b),Math.Sin(b),Math.Cos(a)*Math.Cos(b));_camera.Position=new Point3D(0,0,0)+direction*_distance;_camera.LookDirection=-direction*_distance;_camera.UpDirection=new Vector3D(0,1,0);_camera.NearPlaneDistance=Math.Max(.01,_distance-3*_radius);_camera.FarPlaneDistance=_distance+10*_radius;}
        protected override void OnMouseDown(MouseButtonEventArgs e){base.OnMouseDown(e);if(e.ChangedButton!=MouseButton.Left)return;_previous=e.GetPosition(this);CaptureMouse();e.Handled=true;}
        protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);if(!_previous.HasValue)return;if(e.LeftButton!=MouseButtonState.Pressed){ReleaseMouseCapture();return;}var p=e.GetPosition(this);var d=p-_previous.Value;_previous=p;_yaw-=d.X*.5;_pitch=Math.Max(3,Math.Min(87,_pitch+d.Y*.4));Camera();e.Handled=true;}
        protected override void OnMouseUp(MouseButtonEventArgs e){base.OnMouseUp(e);if(e.ChangedButton==MouseButton.Left){_previous=null;ReleaseMouseCapture();e.Handled=true;}}
        protected override void OnLostMouseCapture(MouseEventArgs e){_previous=null;base.OnLostMouseCapture(e);}
        protected override void OnMouseWheel(MouseWheelEventArgs e){_distance=Math.Max(_radius*.7,Math.Min(_radius*15,_distance*Math.Pow(.85,e.Delta/120d)));Camera();e.Handled=true;}
    }
}
