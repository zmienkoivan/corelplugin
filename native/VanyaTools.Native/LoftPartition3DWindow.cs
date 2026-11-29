using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace VanyaTools.Native
{
    internal sealed class LoftPartition3DWindow : Window
    {
        private readonly Viewport3D _viewport;
        private readonly PerspectiveCamera _camera;
        private readonly ModelVisual3D _visual;
        private readonly CheckBox _frame, _glass, _front, _rear, _ears, _isolate, _edges;
        private readonly Slider _explode, _metalTransparency, _glassTransparency;
        private readonly ListBox _parts;
        private readonly TextBlock _status;
        private readonly Dictionary<GeometryModel3D, LoftSceneItem> _models = new Dictionary<GeometryModel3D, LoftSceneItem>();
        private readonly Dictionary<string, Material> _materials = new Dictionary<string, Material>();
        private readonly Dictionary<GeometryModel3D, byte> _alpha = new Dictionary<GeometryModel3D, byte>();
        private readonly List<GeometryModel3D> _visible = new List<GeometryModel3D>();
        private readonly Model3DGroup _objects = new Model3DGroup();
        private readonly DirectionalLight _keyLight, _fillLight, _rimLight;
        private readonly GeometryModel3D _contours = new GeometryModel3D();
        private readonly Func<LoftPartitionOptions> _readOptions;
        private LoftPartitionOptions _options;
        private LoftPartitionScene _scene;
        private LoftSceneItem _selected;
        private Point3D _target, _orbitPivot;
        private double _yaw = -25, _pitch = 18, _distance = 5000;
        private Point _last;
        private bool _drag, _pan, _ready;
        private int _generation;

        public LoftPartition3DWindow(LoftPartitionOptions options, Func<LoftPartitionOptions> readOptions = null)
        {
            _options = options.Copy(); _readOptions = readOptions;
            Title = "Лофт-перегородка · 3D сборка"; Width = 1250; Height = 850; MinWidth = 850; MinHeight = 600;
            var root = new DockPanel { Margin = new Thickness(8), Background = Brushes.WhiteSmoke }; Content = root; DockerTheme.Apply(root);
            var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 5) }; DockPanel.SetDock(toolbar, Dock.Top); root.Children.Add(toolbar);
            AddButton(toolbar, "Общий вид", (_, __) => { _yaw = -25; _pitch = 18; Fit(); });
            AddButton(toolbar, "Спереди", (_, __) => { _yaw = 0; _pitch = 0; Fit(); });
            AddButton(toolbar, "Сзади", (_, __) => { _yaw = 180; _pitch = 0; Fit(); });
            AddButton(toolbar, "Слева", (_, __) => { _yaw = -90; _pitch = 0; Fit(); });
            AddButton(toolbar, "Сверху", (_, __) => { _yaw = 0; _pitch = 80; Fit(); });
            AddButton(toolbar, "Снизу", (_, __) => { _yaw = 0; _pitch = -80; Fit(); });
            AddButton(toolbar, "Обновить", async (_, __) =>
            {
                try { await Reload(_readOptions == null ? _options : _readOptions()); }
                catch (Exception error) { _status.Text = "Проверьте параметры: " + error.GetBaseException().Message; }
            });
            var controls = new WrapPanel { Margin = new Thickness(0, 0, 0, 5) }; DockPanel.SetDock(controls, Dock.Top); root.Children.Add(controls);
            _frame = Check(controls, "Рама", true); _glass = Check(controls, "Стекло", true);
            _front = Check(controls, "Лицевые штапики", true); _rear = Check(controls, "Задние штапики", true);
            _ears = Check(controls, "Ушки отогнуты", true);
            _ears.Checked += async (_, __) => { if (_ready) await Reload(_options); };
            _ears.Unchecked += async (_, __) => { if (_ready) await Reload(_options); };
            controls.Children.Add(new TextBlock { Text = "Раздвижка", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 5, 0) });
            _explode = new Slider { Minimum = 0, Maximum = 120, Width = 150, Value = 0, VerticalAlignment = VerticalAlignment.Center };
            _explode.ValueChanged += (_, __) => RefreshModels(); controls.Children.Add(_explode);
            var appearance = new WrapPanel { Margin = new Thickness(0, 0, 0, 5) }; DockPanel.SetDock(appearance, Dock.Top); root.Children.Add(appearance);
            _metalTransparency = Transparency(appearance, "Прозрачность металла", 0);
            _glassTransparency = Transparency(appearance, "Прозрачность стекла", 85);
            AddButton(appearance, "Металл непрозрачный", (_, __) => _metalTransparency.Value = 0);
            AddButton(appearance, "Просветить узлы", (_, __) => _metalTransparency.Value = 65);
            _edges = Check(appearance, "Контуры", true);
            var hint = new TextBlock { Text = "ЛКМ — вращать вокруг точки под курсором · ПКМ — перемещать · колесо — масштаб к курсору · двойной щелчок — приблизить узел. Ушки условно под 50°.",
                FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);
            _status = new TextBlock { Text = "Строю 3D…", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0) };
            DockPanel.SetDock(_status, Dock.Bottom); root.Children.Add(_status);
            var side = new DockPanel { Width = 230, Margin = new Thickness(8, 0, 0, 0) }; DockPanel.SetDock(side, Dock.Right); root.Children.Add(side);
            _isolate = new CheckBox { Content = "Только выбранная деталь", Margin = new Thickness(0, 4, 0, 7) };
            _isolate.Checked += (_, __) => RefreshModels(); _isolate.Unchecked += (_, __) => RefreshModels();
            DockPanel.SetDock(_isolate, Dock.Top); side.Children.Add(_isolate);
            var label = new TextBlock { Text = "Код детали · позиция", Margin = new Thickness(0, 0, 0, 5) }; DockPanel.SetDock(label, Dock.Top); side.Children.Add(label);
            _parts = new ListBox { FontSize = 11 };
            _parts.SelectionChanged += (_, __) => { _selected = _parts.SelectedItem as LoftSceneItem; RefreshModels(); }; side.Children.Add(_parts);
            _viewport = new Viewport3D();
            var background = new Border { Background = new LinearGradientBrush(Color.FromRgb(57, 65, 76), Color.FromRgb(33, 40, 51), 90), Child = _viewport }; root.Children.Add(background);
            _camera = new PerspectiveCamera { FieldOfView = 45, NearPlaneDistance = .2, FarPlaneDistance = 100000, UpDirection = new Vector3D(0, 1, 0) }; _viewport.Camera = _camera;
            _visual = new ModelVisual3D(); _viewport.Children.Add(_visual);
            var lighting = new Model3DGroup();
            lighting.Children.Add(new AmbientLight(Color.FromRgb(90, 90, 90)));
            _keyLight = new DirectionalLight(Color.FromRgb(230, 230, 230), new Vector3D(-.9, -1.2, -.7));
            _fillLight = new DirectionalLight(Color.FromRgb(90, 90, 90), new Vector3D(.9, .2, -1));
            _rimLight = new DirectionalLight(Color.FromRgb(70, 70, 70), new Vector3D(-.3, -.4, 1));
            lighting.Children.Add(_keyLight); lighting.Children.Add(_fillLight); lighting.Children.Add(_rimLight);
            lighting.Children.Add(_objects); lighting.Children.Add(_contours); _visual.Content = lighting;
            _viewport.MouseDown += MouseDown3D; _viewport.MouseMove += MouseMove3D;
            _viewport.MouseUp += (_, __) => { _drag = false; _viewport.ReleaseMouseCapture(); };
            _viewport.LostMouseCapture += (_, __) => _drag = false;
            _viewport.MouseWheel += (_, e) => { Zoom(PivotAt(e.GetPosition(_viewport)), Math.Pow(.84, e.Delta / 120.0)); e.Handled = true; };
            _ready = true; Loaded += async (_, __) => await Reload(_options); Closed += (_, __) => _generation++;
        }
        internal async Task Reload(LoftPartitionOptions options)
        {
            int generation = ++_generation; _status.Text = "Строю раму, отверстия и штапики…";
            try
            {
                var snapshot = options.Copy(); bool ears = _ears.IsChecked == true;
                var scene = await Task.Run(() => LoftPartitionScene.Build(snapshot, ears));
                if (generation != _generation) return;
                _options = snapshot; _scene = scene; _models.Clear();
                foreach (var item in scene.Items) _models.Add(new GeometryModel3D { Geometry = item.Mesh }, item);
                _parts.ItemsSource = scene.Items; _selected = null; _parts.SelectedItem = null;
                RefreshModels(); Fit();
            }
            catch (Exception e) { if (generation == _generation) _status.Text = "Не удалось построить 3D: " + e.GetBaseException().Message; }
        }
        private void RefreshModels()
        {
            if (_scene == null || _explode == null || _metalTransparency == null || _glassTransparency == null) return;
            _visible.Clear(); _alpha.Clear();
            foreach (var pair in _models)
            {
                var item = pair.Value; bool glass = item.Kind == "glass", front = item.Kind == "front-bead", rear = item.Kind == "rear-stop";
                if (glass ? _glass.IsChecked != true : front ? _front.IsChecked != true : rear ? _rear.IsChecked != true : _frame.IsChecked != true) continue;
                if (_isolate.IsChecked == true && _selected != null && item != _selected) continue;
                byte alpha = (byte)Math.Round(255 * (100 - (glass ? _glassTransparency.Value : _metalTransparency.Value)) / 100, MidpointRounding.AwayFromZero);
                pair.Key.Material = pair.Key.BackMaterial = MaterialFor(item.Kind, alpha, item == _selected);
                double z = front ? _explode.Value : rear ? -_explode.Value : glass ? _explode.Value * .2 : item.Kind == "horizontal" ? -_explode.Value * .55 : 0;
                pair.Key.Transform = new TranslateTransform3D(0, 0, z); _visible.Add(pair.Key); _alpha.Add(pair.Key, alpha);
            }
            SortModels();
            UpdateContours();
            _status.Text = _selected == null ? _scene.Fabrication.Model.Cells.Count + " ячеек · " + _scene.Fabrication.Parts.Count + " деталей · " + _scene.Fabrication.Groups.Count + " уникальных кодов · крепёж Ø" + _options.MountHoleDiameter + " мм" :
                _selected.Code + " · позиция " + _selected.Id + " · " + _selected.Kind;
        }
        private Material MaterialFor(string kind, byte alpha, bool selected)
        {
            string key = kind + ":" + alpha + ":" + selected;
            if (_materials.TryGetValue(key, out var cached)) return cached;
            Color color = kind == "glass" ? Color.FromRgb(150, 205, 220) : kind == "front-bead" ? Color.FromRgb(225, 167, 70) :
                kind == "rear-stop" ? Color.FromRgb(115, 185, 135) : kind == "horizontal" ? Color.FromRgb(50, 165, 160) : Color.FromRgb(64, 145, 210);
            if (selected) color = Color.FromRgb(255, 105, 80);
            color.A = alpha;
            var material = new MaterialGroup(); material.Children.Add(new DiffuseMaterial(new SolidColorBrush(color)));
            if (kind == "glass") material.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb((byte)(alpha / 4), 90, 90, 90)), 32));
            material.Freeze(); _materials.Add(key, material); return material;
        }
        private void SortModels()
        {
            // Draw opaque parts first, then translucent parts from far to near.
            // Re-sort after camera movement as well as after changing transparency.
            var forward = _camera.LookDirection; if (forward.LengthSquared < 1e-10) return; forward.Normalize();
            double Depth(GeometryModel3D model)
            {
                var b = model.Bounds; var center = new Point3D(b.X + b.SizeX / 2, b.Y + b.SizeY / 2, b.Z + b.SizeZ / 2);
                return Vector3D.DotProduct(center - _camera.Position, forward);
            }
            _objects.Children.Clear();
            foreach (var model in _visible.Where(m => _alpha[m] == 255)) _objects.Children.Add(model);
            foreach (var model in _visible.Where(m => _alpha[m] < 255).OrderByDescending(Depth)) _objects.Children.Add(model);
        }
        private void Fit()
        {
            _target = new Point3D(_options.Width / 2, _options.Height / 2, -_options.HorizontalOffset - _options.HorizontalDepth / 2);
            double aspect = Math.Max(.8, _viewport.ActualWidth / Math.Max(1, _viewport.ActualHeight));
            _distance = Math.Max(_options.Width, _options.Height * aspect) / (2 * Math.Tan(Math.PI / 8)) * 1.18; Camera();
        }
        private void Camera()
        {
            double yaw = _yaw * Math.PI / 180, pitch = _pitch * Math.PI / 180;
            var eye = new Vector3D(_distance * Math.Sin(yaw) * Math.Cos(pitch), _distance * Math.Sin(pitch), _distance * Math.Cos(yaw) * Math.Cos(pitch));
            _camera.Position = _target + eye; _camera.LookDirection = -eye;
            _camera.NearPlaneDistance = Math.Max(.05, _distance * .01);
            _camera.FarPlaneDistance = Math.Max(_distance * 4, _distance + 2 * Math.Max(_options.Width, _options.Height));
            Basis(_yaw, _pitch, out var right, out var up, out var back);
            _keyLight.Direction = -back * .7 - right * .9 - up * 1.2;
            _fillLight.Direction = -back + right * .9 + up * .2;
            _rimLight.Direction = back - right * .3 - up * .4;
            SortModels();
            UpdateContours();
        }
        private void UpdateContours()
        {
            if (_scene == null || _edges.IsChecked != true) { _contours.Geometry = null; return; }
            Basis(_yaw, _pitch, out var right, out var up, out var back); var forward = -back;
            double width = Math.Max(1, _viewport.ActualWidth), height = Math.Max(1, _viewport.ActualHeight);
            double focal = width / (2 * Math.Tan(_camera.FieldOfView * Math.PI / 360));
            var mesh = new MeshGeometry3D();
            foreach (var model in _visible)
            {
                var edges = _models[model].CutEdges; if (edges == null) continue;
                for (int i = 0; i + 1 < edges.Count; i += 2)
                {
                    var a = model.Transform.Transform(edges[i]); var b = model.Transform.Transform(edges[i + 1]);
                    double za = Vector3D.DotProduct(a - _camera.Position, forward), zb = Vector3D.DotProduct(b - _camera.Position, forward);
                    double near = _camera.NearPlaneDistance * 1.05;
                    if (za < near && zb < near) continue;
                    if (za < near) { a += (b - a) * ((near - za) / (zb - za)); za = near; }
                    if (zb < near) { b += (a - b) * ((near - zb) / (za - zb)); zb = near; }
                    var av = a - _camera.Position; var bv = b - _camera.Position;
                    double ax = width / 2 + focal * Vector3D.DotProduct(av, right) / za, ay = height / 2 - focal * Vector3D.DotProduct(av, up) / za;
                    double bx = width / 2 + focal * Vector3D.DotProduct(bv, right) / zb, by = height / 2 - focal * Vector3D.DotProduct(bv, up) / zb;
                    if (Math.Max(ax, bx) < -2 || Math.Min(ax, bx) > width + 2 || Math.Max(ay, by) < -2 || Math.Min(ay, by) > height + 2) continue;
                    double dx = bx - ax, dy = by - ay, length = Math.Sqrt(dx * dx + dy * dy); if (length < .6) continue;
                    var offset = (right * (-dy) - up * dx) * (.5 / length);
                    a -= forward * (za / focal * .025); b -= forward * (zb / focal * .025);
                    int n = mesh.Positions.Count;
                    mesh.Positions.Add(a + offset * (za / focal)); mesh.Positions.Add(a - offset * (za / focal));
                    mesh.Positions.Add(b + offset * (zb / focal)); mesh.Positions.Add(b - offset * (zb / focal));
                    foreach (int index in new[] { n, n + 1, n + 2, n + 2, n + 1, n + 3 }) mesh.TriangleIndices.Add(index);
                }
            }
            mesh.Freeze(); _contours.Geometry = mesh;
            byte alpha = (byte)Math.Round(210 * (100 - _metalTransparency.Value) / 100);
            var material = new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(alpha, 8, 16, 24))); material.Freeze();
            _contours.Material = _contours.BackMaterial = material;
        }
        private static void Basis(double yaw, double pitch, out Vector3D right, out Vector3D up, out Vector3D back)
        {
            yaw *= Math.PI / 180; pitch *= Math.PI / 180;
            back = new Vector3D(Math.Sin(yaw) * Math.Cos(pitch), Math.Sin(pitch), Math.Cos(yaw) * Math.Cos(pitch));
            right = Vector3D.CrossProduct(new Vector3D(0, 1, 0), back); right.Normalize();
            up = Vector3D.CrossProduct(back, right); up.Normalize();
        }
        private void Orbit(Point3D pivot, double dx, double dy)
        {
            Basis(_yaw, _pitch, out var oldRight, out var oldUp, out var oldBack);
            _yaw = (_yaw - dx * .45) % 360; _pitch = Math.Max(-85, Math.Min(85, _pitch + dy * .45));
            Basis(_yaw, _pitch, out var right, out var up, out var back);
            var offset = _target - pivot;
            // Rotate both the eye and its look-at target around the picked point.
            // Picking a pivot does not move the camera or recenter the image.
            _target = pivot + right * Vector3D.DotProduct(offset, oldRight) + up * Vector3D.DotProduct(offset, oldUp) + back * Vector3D.DotProduct(offset, oldBack);
            Camera();
        }
        private void Zoom(Point3D pivot, double factor)
        {
            double distance = Math.Max(20, Math.Min(100000, _distance * factor)), ratio = distance / _distance;
            _target = pivot + (_target - pivot) * ratio; _distance = distance; Camera();
        }
        private RayMeshGeometry3DHitTestResult Hit(Point point)
        {
            RayMeshGeometry3DHitTestResult found = null;
            VisualTreeHelper.HitTest(_viewport, null, result =>
            {
                if (result is RayMeshGeometry3DHitTestResult hit && hit.ModelHit is GeometryModel3D model && _models.ContainsKey(model))
                { found = hit; return HitTestResultBehavior.Stop; }
                return HitTestResultBehavior.Continue;
            }, new PointHitTestParameters(point));
            return found;
        }
        private Point3D PivotAt(Point point)
        {
            var hit = Hit(point);
            // WPF PointHit is already in Visual3D coordinates, including Model3D.Transform.
            // https://source.dot.net/presentationcore/System/Windows/Media3D/RayMeshGeometry3DHitTestResult.cs.html
            if (hit != null) return hit.PointHit;
            // Empty space: intersect the cursor ray with the current viewing plane.
            Basis(_yaw, _pitch, out var right, out var up, out var back);
            double width = Math.Max(1, _viewport.ActualWidth), height = Math.Max(1, _viewport.ActualHeight);
            double halfWidth = _distance * Math.Tan(_camera.FieldOfView * Math.PI / 360);
            return _target + right * ((2 * point.X / width - 1) * halfWidth) + up * ((height - 2 * point.Y) / width * halfWidth);
        }
        private void MouseDown3D(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
            {
                var hit = Hit(e.GetPosition(_viewport));
                if (hit != null && hit.ModelHit is GeometryModel3D model && _models.TryGetValue(model, out var item))
                {
                    _parts.SelectedItem = item; _parts.ScrollIntoView(item);
                    _target = hit.PointHit; _distance = 250; Camera();
                }
                e.Handled = true; return;
            }
            if (e.ChangedButton != MouseButton.Left && e.ChangedButton != MouseButton.Right) return;
            _pan = e.ChangedButton == MouseButton.Right; _last = e.GetPosition(_viewport);
            if (!_pan) _orbitPivot = PivotAt(_last);
            _drag = true; _viewport.CaptureMouse(); e.Handled = true;
        }
        private void MouseMove3D(object sender, MouseEventArgs e)
        {
            if (!_drag) return;
            var current = e.GetPosition(_viewport); var delta = current - _last; _last = current;
            if (_pan)
            {
                var view = _camera.LookDirection; view.Normalize(); var right = Vector3D.CrossProduct(view, new Vector3D(0, 1, 0)); right.Normalize();
                var up = Vector3D.CrossProduct(right, view); up.Normalize();
                double scale = 2 * _distance * Math.Tan(_camera.FieldOfView * Math.PI / 360) / Math.Max(1, _viewport.ActualWidth);
                _target += right * (-delta.X * scale) + up * (delta.Y * scale);
                Camera();
            }
            else Orbit(_orbitPivot, delta.X, delta.Y);
        }
        private Slider Transparency(Panel parent, string title, double initial)
        {
            parent.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
            var slider = new Slider { Minimum = 0, Maximum = 90, Value = initial, Width = 115, TickFrequency = 5, SmallChange = 5,
                VerticalAlignment = VerticalAlignment.Center, ToolTip = "0% — непрозрачно; 90% — почти прозрачно" };
            var value = new TextBlock { Width = 42, Text = initial + "%", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 12, 0) };
            slider.ValueChanged += (_, __) => { value.Text = Math.Round(slider.Value) + "%"; if (_ready) RefreshModels(); };
            parent.Children.Add(slider); parent.Children.Add(value); return slider;
        }
        private CheckBox Check(Panel parent, string title, bool value)
        {
            var check = new CheckBox { Content = title, IsChecked = value, Margin = new Thickness(0, 3, 10, 3), VerticalAlignment = VerticalAlignment.Center };
            check.Checked += (_, __) => { if (_ready) RefreshModels(); }; check.Unchecked += (_, __) => { if (_ready) RefreshModels(); }; parent.Children.Add(check); return check;
        }
        private static void AddButton(Panel parent, string title, RoutedEventHandler click)
        {
            var button = new Button { Content = title, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 5, 3) }; button.Click += click; parent.Children.Add(button);
        }
    }
}
