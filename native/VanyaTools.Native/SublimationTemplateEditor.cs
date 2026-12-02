using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace VanyaTools.Native
{
    internal sealed class SublimationTemplateEditor : Window
    {
        private readonly SublimationTemplate _template;
        private readonly Action<SublimationTemplate> _saved;
        private readonly TextBox _name, _allowance, _band, _bleed, _seamName;
        private readonly ComboBox _piece, _contour, _rotation, _sourceA, _targetB;
        private readonly CheckBox _mirror;
        private readonly TextBlock _info, _lengths;
        private readonly ListBox _seams;
        private readonly SublimationPatternView _pieceView, _a, _b;
        private readonly LoftEditorKeyboard _keyboard;

        public SublimationTemplateEditor(SublimationTemplate template, Action<SublimationTemplate> saved)
        {
            _template = template == null ? new SublimationTemplate() : SublimationTemplate.FromJson(template.ToJson());
            _saved = saved;
            _keyboard = new LoftEditorKeyboard(this);
            Title = "Шаблон спортивной формы"; Width = 840; Height = 800; MinWidth = 680; MinHeight = 700;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var root = new DockPanel { Margin = new Thickness(12), Background = Brushes.WhiteSmoke };
            DockerTheme.Apply(root); Content = root;
            var footer = new StackPanel(); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
            _info = Note("Назначьте четыре детали: отдельные контуры или группы лекал. Верх на превью — верх детали в готовом изделии."); footer.Children.Add(_info);
            footer.Children.Add(Button("Сохранить шаблон", (_, __) => Safe(Save)));
            var header = new StackPanel(); DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
            header.Children.Add(Note("Название комплекта / размер")); _name = Field(_template.Name); header.Children.Add(_name);
            var tabs = new TabControl(); root.Children.Add(tabs);

            var pieces = new Grid { Margin = new Thickness(8) };
            pieces.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
            pieces.ColumnDefinitions.Add(new ColumnDefinition());
            var settings = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            pieces.Children.Add(new ScrollViewer { Content = settings, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            _piece = Choice(settings, "Назначить деталь", SublimationTemplate.Ids.Select(SublimationTemplate.PartName).ToArray());
            _contour = Choice(settings, "Выделяемое лекало", "Контур реза: припуск уже внутри", "Линия стачивания: добавить припуск", "Группа: рез + линия стачивания");
            settings.Children.Add(Note("Припуск для одного контура, мм")); _allowance = Field("7"); settings.Children.Add(_allowance);
            settings.Children.Add(Note("Для пары контуров сохраняются исходные припуски, в том числе разный припуск по низу."));
            _rotation = Choice(settings, "Повернуть лекало на превью", "0°", "90° по часовой", "180°", "270° по часовой");
            _mirror = new CheckBox { Content = "Отразить лекало по горизонтали", Margin = new Thickness(0, 5, 0, 5) }; settings.Children.Add(_mirror);
            settings.Children.Add(Button("Назначить выделение из Corel", (_, __) => Safe(() => Apply(true))));
            settings.Children.Add(Button("Применить припуск и поворот", (_, __) => Safe(() => Apply(false))));
            settings.Children.Add(Note("Выберите группу только одной детали или один замкнутый контур в CorelDRAW. Исходное лекало сохраняется; надсечки берутся из коротких штрихов на контурах."));
            settings.Children.Add(Note("Изменение контура, припуска или поворота удаляет связанные с деталью швы: их нужно отметить заново."));
            settings.Children.Add(Note("Полоса подгонки внутрь от шва, мм")); _band = Field(SublimationTemplate.N(_template.MatchBand)); settings.Children.Add(_band);
            settings.Children.Add(Note("Вылет печати за контур реза, мм")); _bleed = Field(SublimationTemplate.N(_template.PrintBleed)); settings.Children.Add(_bleed);
            _pieceView = new SublimationPatternView { Template = _template }; Grid.SetColumn(_pieceView, 1); pieces.Children.Add(_pieceView);
            tabs.Items.Add(new TabItem { Header = "1. Лекала и припуски", Content = pieces });

            var seams = new DockPanel { Margin = new Thickness(8) };
            var seamFooter = new StackPanel(); DockPanel.SetDock(seamFooter, Dock.Bottom); seams.Children.Add(seamFooter);
            _lengths = Note(""); seamFooter.Children.Add(_lengths);
            seamFooter.Children.Add(Note("Начало 1 соответствует началу 1, конец 2 — концу 2. Колесо — масштаб, средняя кнопка — сдвиг. При посадке разделите шов по контрольным меткам. Совмещаются только назначенные участки."));
            var addRow = new Grid(); addRow.ColumnDefinitions.Add(new ColumnDefinition()); addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _seamName = Field("Шов 1"); addRow.Children.Add(_seamName);
            var add = Button("Добавить пару", (_, __) => Safe(AddSeam)); Grid.SetColumn(add, 1); addRow.Children.Add(add); seamFooter.Children.Add(addRow);
            _seams = new ListBox { Height = 110, Margin = new Thickness(0, 6, 0, 0) }; seamFooter.Children.Add(_seams);
            seamFooter.Children.Add(Button("Удалить выбранную пару", (_, __) => {
                if (_seams.SelectedIndex >= 0) { _template.Seams.RemoveAt(_seams.SelectedIndex); RefreshSeams(); }
            }));
            var pair = new UniformGrid { Columns = 2 }; seams.Children.Add(pair);
            var left = new DockPanel { Margin = new Thickness(0, 0, 5, 0) }; pair.Children.Add(left);
            var right = new DockPanel { Margin = new Thickness(5, 0, 0, 0) }; pair.Children.Add(right);
            var aControls = new StackPanel(); DockPanel.SetDock(aControls, Dock.Top); left.Children.Add(aControls);
            var bControls = new StackPanel(); DockPanel.SetDock(bControls, Dock.Top); right.Children.Add(bControls);
            _sourceA = Choice(aControls, "Образец рисунка →", SublimationTemplate.Ids.Select(SublimationTemplate.PartName).ToArray());
            _targetB = Choice(bControls, "Подгоняемая деталь", SublimationTemplate.Ids.Select(SublimationTemplate.PartName).ToArray()); _targetB.SelectedIndex = 1;
            _a = new SublimationPatternView { Template = _template, CanPick = true, PartId = "front" };
            _b = new SublimationPatternView { Template = _template, CanPick = true, PartId = "back" };
            aControls.Children.Add(Button("Другой путь между точками", (_, __) => { _a.ReverseArc(); Lengths(); }));
            bControls.Children.Add(Button("Другой путь между точками", (_, __) => { _b.ReverseArc(); Lengths(); }));
            left.Children.Add(_a); right.Children.Add(_b);
            _a.Picked += Lengths; _b.Picked += Lengths;
            _sourceA.SelectionChanged += (_, __) => { _a.SetPart(SublimationTemplate.Ids[_sourceA.SelectedIndex]); Lengths(); };
            _targetB.SelectionChanged += (_, __) => { _b.SetPart(SublimationTemplate.Ids[_targetB.SelectedIndex]); Lengths(); };
            tabs.Items.Add(new TabItem { Header = "2. Парные швы", Content = seams });
            _piece.SelectionChanged += (_, __) => LoadPiece();
            _contour.SelectionChanged += (_, __) => _allowance.IsEnabled = _contour.SelectedIndex != 2;
            LoadPiece(); RefreshSeams(); Lengths();
        }

        private void LoadPiece()
        {
            string id = SublimationTemplate.Ids[_piece.SelectedIndex];
            var piece = _template.Pieces.FirstOrDefault(p => p.Id == id);
            _allowance.Text = piece == null ? "7" : SublimationTemplate.N(piece.Allowance);
            _contour.SelectedIndex = piece != null && piece.SourceStitch.Count > 0 ? 2 : piece != null && piece.SourceIsStitch ? 1 : 0;
            _allowance.IsEnabled = _contour.SelectedIndex != 2;
            _rotation.SelectedIndex = piece == null ? 0 : piece.QuarterTurns; _mirror.IsChecked = piece != null && piece.Mirror;
            _pieceView.SetPart(id);
        }

        private void Apply(bool capture)
        {
            string id = SublimationTemplate.Ids[_piece.SelectedIndex];
            var current = _template.Pieces.FirstOrDefault(p => p.Id == id);
            if (!capture && current == null) throw new InvalidOperationException("Сначала назначьте выделенный контур.");
            SublimationCapturedPattern captured = capture ? SublimationPatternCapture.CaptureDetailed(_contour.SelectedIndex == 2) : null;
            if (captured != null && captured.Stitch.Count > 0) _contour.SelectedIndex = 2;
            if (_contour.SelectedIndex == 2 && (captured == null ? current.SourceStitch.Count : captured.Stitch.Count) < 3)
                throw new InvalidOperationException("Назначьте группу с двумя контурами: внешний рез и внутренняя линия стачивания.");
            var rawMarks = captured == null ? current.SourceNotches : captured.Notches;
            var piece = new SublimationPatternPiece { Id = id, Source = captured == null ? current.Source : captured.Cut,
                SourceStitch = _contour.SelectedIndex == 2 ? (captured == null ? current.SourceStitch : captured.Stitch) : new System.Collections.Generic.List<SublimationPoint>(),
                Allowance = Number(_allowance), SourceIsStitch = _contour.SelectedIndex == 1,
                QuarterTurns = _rotation.SelectedIndex, Mirror = _mirror.IsChecked == true };
            piece.SourceNotches = rawMarks.Where(n => _contour.SelectedIndex == 2 || n.Boundary ==
                (captured != null ? "cut" : piece.SourceIsStitch ? "stitch" : "cut"))
                .Select(n => new SublimationNotchMark { Label = n.Label, Boundary = piece.SourceIsStitch ? "stitch" : n.Boundary,
                    Base = n.Base, Tip = n.Tip, Points = n.Points, Sources = n.Sources }).ToList();
            piece.Rebuild();
            _template.Pieces.RemoveAll(p => p.Id == id); _template.Pieces.Add(piece);
            int removed = _template.Seams.RemoveAll(s => s.A.Part == id || s.B.Part == id);
            _pieceView.InvalidateVisual(); _a.ClearPick(); _b.ClearPick(); RefreshSeams(); Lengths();
            _info.Text = SublimationTemplate.PartName(id) + " назначен. Контур " + SublimationTemplate.N(piece.Width - 60) + " × " +
                SublimationTemplate.N(piece.Height - 60) + " мм; припуск " + SublimationTemplate.N(piece.Allowance) + " мм." +
                " Назначено лекал: " + _template.Pieces.Count + "/4." +
                " Надсечек: " + piece.Notches.Count + (piece.SourceStitch.Count > 0 ? ". Линия стачивания взята из группы." : ".") +
                (removed > 0 ? " Удалено связанных швов: " + removed + "." : "");
        }

        private void AddSeam()
        {
            if (!_a.Complete || !_b.Complete) throw new InvalidOperationException("Отметьте двумя щелчками начало и конец шва на обоих лекалах.");
            var seam = new SublimationSeam { Name = _seamName.Text.Trim(), A = _a.Side(), B = _b.Side() };
            _template.Seams.Add(seam);
            try { _template.Validate(false); } catch { _template.Seams.Remove(seam); throw; }
            _seamName.Text = "Шов " + (_template.Seams.Count + 1); _a.ClearPick(); _b.ClearPick(); RefreshSeams(); Lengths();
        }

        private void Lengths()
        {
            _lengths.Text = "Щёлкните начало 1 и конец 2 шва. Рядом с фиолетовой надсечкой точка привязывается к ней.";
            if (_a.Complete && _b.Complete)
                _lengths.Text = "Длина пары: " + SublimationTemplate.N(SublimationSeamPath.Length(_template.Piece(_a.PartId).Stitch, _a.Side())) + " / " +
                    SublimationTemplate.N(SublimationSeamPath.Length(_template.Piece(_b.PartId).Stitch, _b.Side())) + " мм. " +
                    "Метки: " + (_a.Side().StartNotch ?? "1") + " → " + (_a.Side().EndNotch ?? "2") + " / " +
                    (_b.Side().StartNotch ?? "1") + " → " + (_b.Side().EndNotch ?? "2") + ".";
        }

        private void RefreshSeams()
        {
            _seams.Items.Clear();
            foreach (var seam in _template.Seams) _seams.Items.Add(seam.Name + ": " + SublimationTemplate.PartName(seam.A.Part) + " → " + SublimationTemplate.PartName(seam.B.Part));
            _pieceView.InvalidateVisual(); _a.InvalidateVisual(); _b.InvalidateVisual();
        }

        private void Save()
        {
            _template.Name = _name.Text.Trim(); _template.MatchBand = Number(_band); _template.PrintBleed = Number(_bleed);
            SublimationTemplateStore.Save(_template); _saved(_template); Close();
        }
        private void Safe(Action action) { try { action(); } catch (Exception ex) { _info.Text = ex.GetBaseException().Message; } }
        private static double Number(TextBox field)
        {
            if (!Double.TryParse(field.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double result) || !SublimationPatternPiece.Finite(result))
                throw new InvalidOperationException("Введите число в миллиметрах.");
            return result;
        }
        private static TextBlock Note(string text) { return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 5, 0, 5) }; }
        private static TextBox Field(string text) { return new TextBox { Text = text, FontSize = 12, Padding = new Thickness(4), Margin = new Thickness(0, 0, 0, 5) }; }
        private static Button Button(string text, RoutedEventHandler click) { var result = new Button { Content = text, Padding = new Thickness(7, 5, 7, 5), Margin = new Thickness(0, 2, 0, 4) }; result.Click += click; return result; }
        private static ComboBox Choice(Panel panel, string title, params string[] choices)
        {
            panel.Children.Add(Note(title)); var result = new ComboBox { ItemsSource = choices, SelectedIndex = 0, Margin = new Thickness(0, 0, 0, 5) };
            panel.Children.Add(result); return result;
        }
    }

    internal sealed class SublimationPatternView : FrameworkElement
    {
        public SublimationTemplate Template;
        public string PartId = "front";
        public bool CanPick;
        public event Action Picked;
        public bool Complete { get { return _clicks == 2; } }
        private int _clicks;
        private double _start, _end;
        private bool _forward = true;
        private string _startNotch, _endNotch;
        private double _scale, _x, _y;
        private double _zoom = 1;
        private Vector _pan;
        private Point _drag;
        private bool _dragging;

        public SublimationPatternView()
        {
            MinHeight = 220; MouseLeftButtonDown += Click;
            MouseWheel += (_, e) => { _zoom = Math.Max(0.5, Math.Min(12, _zoom * (e.Delta > 0 ? 1.2 : 1 / 1.2))); InvalidateVisual(); e.Handled = true; };
            MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { _drag = e.GetPosition(this); _dragging = true; CaptureMouse(); e.Handled = true; } };
            MouseMove += (_, e) => { if (_dragging) { Point p = e.GetPosition(this); _pan += p - _drag; _drag = p; InvalidateVisual(); } };
            MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { _dragging = false; ReleaseMouseCapture(); e.Handled = true; } };
            LostMouseCapture += (_, __) => _dragging = false;
        }
        public void SetPart(string id) { PartId = id; _zoom = 1; _pan = new Vector(); ClearPick(); }
        public void ClearPick() { _clicks = 0; _startNotch = _endNotch = null; InvalidateVisual(); }
        public void ReverseArc() { _forward = !_forward; InvalidateVisual(); }
        public SublimationSeamSide Side() { return new SublimationSeamSide { Part = PartId, Start = _start, End = _end, Forward = _forward, StartNotch = _startNotch, EndNotch = _endNotch }; }
        private void Click(object sender, MouseButtonEventArgs e)
        {
            if (!CanPick || _scale <= 0) return;
            var piece = Template.Pieces.FirstOrDefault(p => p.Id == PartId); if (piece == null) return;
            Point click = e.GetPosition(this), local = new Point((click.X - _x) / _scale, (click.Y - _y) / _scale);
            double fraction = SublimationSeamPath.Nearest(piece.Stitch, local);
            var notch = piece.NotchNear(local, 14 / _scale);
            if (notch != null) fraction = notch.StitchFraction;
            if ((SublimationSeamPath.At(piece.Stitch, fraction).Position - local).Length * _scale > 22) return;
            if (_clicks != 1) { _start = fraction; _startNotch = notch?.Label; _endNotch = null; _clicks = 1; }
            else { _end = fraction; _endNotch = notch?.Label; _clicks = 2; _forward = SublimationSeamPath.Wrap(_end - _start) <= 0.5; }
            InvalidateVisual(); Picked?.Invoke(); e.Handled = true;
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc); dc.DrawRectangle(Brushes.White, new Pen(Brushes.LightGray, 1), new Rect(RenderSize));
            var piece = Template?.Pieces.FirstOrDefault(p => p.Id == PartId);
            Text(dc, SublimationTemplate.PartName(PartId) + " · ВЕРХ ↑", new Point(10, 8), Brushes.DimGray);
            if (piece == null) { Text(dc, "Контур ещё не назначен", new Point(12, 50), Brushes.DimGray); return; }
            Rect bounds = SublimationPatternPiece.GeometryFor(piece.Cut).Bounds; bounds.Inflate(5, 5);
            _scale = Math.Min((ActualWidth - 24) / bounds.Width, (ActualHeight - 55) / bounds.Height) * _zoom;
            if (_scale <= 0) return;
            _x = (ActualWidth - bounds.Width * _scale) / 2 - bounds.X * _scale + _pan.X;
            _y = 34 + (ActualHeight - 40 - bounds.Height * _scale) / 2 - bounds.Y * _scale + _pan.Y;
            dc.PushClip(new RectangleGeometry(new Rect(0, 30, ActualWidth, Math.Max(0, ActualHeight - 30))));
            dc.PushTransform(new MatrixTransform(_scale, 0, 0, _scale, _x, _y));
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(238, 242, 245)), new Pen(Brushes.SlateGray, 1 / _scale), SublimationPatternPiece.GeometryFor(piece.Cut));
            dc.DrawGeometry(null, new Pen(Brushes.SteelBlue, 1.4 / _scale) { DashStyle = DashStyles.Dash }, SublimationPatternPiece.GeometryFor(piece.Stitch));
            foreach (var mark in piece.NotchMarks)
            {
                var line = new StreamGeometry(); using (var context = line.Open())
                {
                    var points = mark.DrawingPoints(); context.BeginFigure(points[0].Point(), false, false);
                    foreach (var point in points.Skip(1)) context.LineTo(point.Point(), true, false);
                }
                dc.DrawGeometry(null, new Pen(Brushes.DarkMagenta, 2 / _scale), line);
            }
            foreach (var seam in Template.Seams)
                foreach (var side in new[] { seam.A, seam.B }.Where(s => s.Part == PartId)) DrawArc(dc, piece, side, Brushes.DarkSeaGreen);
            if (Complete) DrawArc(dc, piece, Side(), Brushes.OrangeRed);
            dc.Pop();
            foreach (var notch in piece.Notches)
            {
                Point p = new Point(_x + notch.StitchBase.X * _scale, _y + notch.StitchBase.Y * _scale);
                dc.DrawEllipse(Brushes.DarkMagenta, new Pen(Brushes.White, 1), p, 3.5, 3.5);
                Text(dc, notch.Label, p + new Vector(5, -14), Brushes.DarkMagenta);
            }
            if (_clicks > 0) Marker(dc, piece, _start, "1"); if (Complete) Marker(dc, piece, _end, "2");
            dc.Pop();
        }
        private void DrawArc(DrawingContext dc, SublimationPatternPiece piece, SublimationSeamSide side, Brush color)
        {
            var line = new StreamGeometry(); using (var context = line.Open())
            {
                context.BeginFigure(SublimationSeamPath.At(piece.Stitch, side.Start).Position, false, false);
                for (int i = 1; i <= 160; i++) context.LineTo(SublimationSeamPath.At(piece.Stitch, SublimationSeamPath.Fraction(side, i / 160.0)).Position, true, false);
            }
            dc.DrawGeometry(null, new Pen(color, 3 / _scale), line);
        }
        private void Marker(DrawingContext dc, SublimationPatternPiece piece, double t, string label)
        {
            Point p = SublimationSeamPath.At(piece.Stitch, t).Position; p = new Point(_x + p.X * _scale, _y + p.Y * _scale);
            dc.DrawEllipse(Brushes.OrangeRed, null, p, 5, 5); Text(dc, label, p + new Vector(7, -15), Brushes.DarkRed);
        }
        private static void Text(DrawingContext dc, string text, Point p, Brush brush)
        { dc.DrawText(new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, brush, 1), p); }
    }
}
