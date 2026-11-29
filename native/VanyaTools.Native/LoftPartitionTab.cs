using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace VanyaTools.Native
{
    internal sealed class LoftPartitionTab : UserControl
    {
        private readonly Action<string, bool> _status;
        private readonly Dictionary<string, TextBox> _fields = new Dictionary<string, TextBox>();
        private readonly Dictionary<string, TextBlock> _labels = new Dictionary<string, TextBlock>();
        private readonly CheckBox _door, _alignTop, _perimeterWall, _leftWall, _autoTopColumns, _fitDoor;
        private readonly Image _preview;
        private readonly TextBlock _summary;
        private readonly ScrollViewer _settingsScroll;
        private readonly Expander _sheetSettings;
        private readonly Button _draw, _save, _openFolder, _frameCut, _beadCut, _section, _nest, _threeD;
        private LoftPartition3DWindow _threeDWindow;
        private readonly StackPanel _doorFields, _rightFields, _topFields;
        private readonly DispatcherTimer _timer;
        private LoftPartitionModel _model;
        private bool _ready, _busy, _previewDocked = true;
        private int _revision;
        private string _folder;

        public LoftPartitionTab(Action<string, bool> status)
        {
            _status = status;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _timer.Tick += (_, __) => { _timer.Stop(); Update(); };
            Unloaded += (_, __) => _timer.Stop();
            Loaded += (_, __) => { if (_ready) Update(); };
            var root = new Grid { Margin = new Thickness(6) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Content = root;
            var fixedPanel = new StackPanel(); root.Children.Add(fixedPanel);
            var footer = new StackPanel(); Grid.SetRow(footer, 2); root.Children.Add(footer);
            var dimensions = PairColumns(fixedPanel);
            Field(dimensions[0], "Width", "Ширина, мм", compact: true);
            Field(dimensions[1], "Height", "Высота, мм", compact: true);
            _preview = new Image { Height = 220, Stretch = Stretch.Uniform, Margin = new Thickness(0, 3, 0, 6) };
            fixedPanel.Children.Add(_preview);
            // Only the detailed settings scroll; the drawing and grid counters stay in place.
            Action resizePreview = () =>
            {
                if (!_previewDocked || root.ActualHeight <= 0) return;
                double controlsHeight = fixedPanel.ActualHeight - _preview.ActualHeight;
                _preview.Height = Math.Max(90, Math.Min(360, root.ActualHeight - footer.ActualHeight - controlsHeight - 70));
            };
            root.SizeChanged += (_, __) => resizePreview();
            footer.SizeChanged += (_, __) => resizePreview();
            fixedPanel.SizeChanged += (_, __) => resizePreview();
            var counts = PairColumns(fixedPanel);
            Field(counts[0], "TotalColumns", "Столбцы", compact: true);
            Field(counts[1], "Rows", "Ряды", compact: true);
            _alignTop = new CheckBox { Content = "Верхний ряд — как над дверью", FontSize = 11,
                Margin = new Thickness(0, 2, 0, 5), IsChecked = false,
                ToolTip = "Выравнивает высоту верхних боковых ячеек по ячейкам над дверью." };
            fixedPanel.Children.Add(_alignTop);
            _alignTop.Checked += (_, __) => Changed(); _alignTop.Unchecked += (_, __) => Changed();
            _summary = Note(""); fixedPanel.Children.Add(_summary);

            var panel = new StackPanel { Margin = new Thickness(0, 0, 5, 0) };
            _settingsScroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly };
            Grid.SetRow(_settingsScroll, 1); root.Children.Add(_settingsScroll);

            var nesting = Section(footer, "Лист и раскладка", false);
            _sheetSettings = (Expander)nesting.Parent;
            var sheetSize = PairColumns(nesting);
            Field(sheetSize[0], "NestSheetWidth", "Ширина", compact: true);
            Field(sheetSize[1], "NestSheetHeight", "Длина", compact: true);
            _nest = DockerTheme.Primary(Button("Разложить все детали", async (_, __) => await OpenFlats(null)));
            nesting.Children.Add(_nest);
            var spacing = Section(nesting, "Зазоры раскладки, мм", false);
            Field(spacing, "NestGap", "Между деталями"); Field(spacing, "NestMargin", "От края листа");

            var details = Section(panel, "Параметры конструкции", false);
            var doorPanel = Section(details, "Дверь", false);
            _door = new CheckBox { Content = "Проём без порога", IsChecked = true, FontSize = 11,
                Margin = new Thickness(0, 2, 0, 6) };
            doorPanel.Children.Add(_door);
            _door.Checked += (_, __) => Changed(); _door.Unchecked += (_, __) => Changed();
            _doorFields = new StackPanel(); doorPanel.Children.Add(_doorFields);
            Field(_doorFields, "DoorWidth", "Проём: ширина, мм");
            Field(_doorFields, "RequestedDoorWidth", "Желаемая ширина, мм");
            Field(_doorFields, "DoorHeight", "Высота от пола, мм");
            Field(_doorFields, "DoorX", "От левой стены, мм");
            var placement = new WrapPanel(); _doorFields.Children.Add(placement);
            foreach (string title in new[] { "Слева", "По центру", "Справа" })
            {
                string position = title;
                placement.Children.Add(Button(title, (_, __) => Safe(() => PositionDoor(position))));
            }
            _fields["RequestedDoorWidth"].ToolTip = "Сетка подбирается под эту ширину. Полученный размер показан в поле «Проём: ширина».";

            var grid = Section(details, "Настройка сетки", false);
            _autoTopColumns = new CheckBox { Content = "Общая сетка столбцов", IsChecked = true, Margin = new Thickness(0, 3, 0, 6),
                ToolTip = "Счётчик под чертежом задаёт все столбцы, включая ячейки над дверью. Отключите для раздельной настройки зон." };
            _autoTopColumns.Checked += (_, __) => Changed(); _autoTopColumns.Unchecked += (_, __) => Changed(); grid.Children.Add(_autoTopColumns);
            Field(grid, "RowHeights", "Высоты ячеек, мм", true);
            Field(grid, "LeftColumns", "Столбцы слева");
            Field(grid, "LeftWidths", "Ширины слева, мм", true);
            _rightFields = new StackPanel(); grid.Children.Add(_rightFields);
            Field(_rightFields, "RightColumns", "Столбцы справа");
            Field(_rightFields, "RightWidths", "Ширины справа, мм", true);
            _topFields = new StackPanel(); grid.Children.Add(_topFields);
            _fitDoor = new CheckBox { Content = "Ширина двери по сетке", IsChecked = true, Margin = new Thickness(0, 0, 0, 6),
                ToolTip = "Подгоняет проём под целое число столбцов; примыкание к стене сохраняется." };
            _fitDoor.Checked += (_, __) => Changed();
            _fitDoor.Unchecked += (_, __) => { if (_ready && _autoTopColumns.IsChecked == true) Safe(RestoreRequestedDoorWidth); Changed(); }; _topFields.Children.Add(_fitDoor);
            Field(_topFields, "TopColumns", "Столбцы над дверью");
            Field(_topFields, "TopWidths", "Ширины над дверью, мм", true);
            Field(_topFields, "TopRows", "Ряды над дверью");
            Field(_topFields, "TopHeights", "Высоты над дверью, мм", true);

            var profiles = Section(details, "Профили и стекло · мм", false);
            _perimeterWall = new CheckBox { Content = "Периметр открыт к стенам, полу и потолку", IsChecked = true, Margin = new Thickness(0, 2, 0, 7) };
            _perimeterWall.Checked += (_, __) => Changed(); _perimeterWall.Unchecked += (_, __) => Changed(); profiles.Children.Add(_perimeterWall);
            _leftWall = new CheckBox { Content = "Левая стойка крепится к стене", IsChecked = true, Margin = new Thickness(0, 0, 0, 7) };
            _leftWall.Checked += (_, __) => Changed(); _leftWall.Unchecked += (_, __) => Changed(); profiles.Children.Add(_leftWall);
            Field(profiles, "SheetThickness", "Толщина листа");
            Field(profiles, "VerticalFace", "Вертикаль: лицевая ширина");
            Field(profiles, "VerticalDepth", "Вертикаль: наружная глубина");
            Field(profiles, "HorizontalFace", "Горизонталь: лицевая ширина");
            Field(profiles, "HorizontalDepth", "Горизонталь: наружная глубина");
            Field(profiles, "GlassThickness", "Стекло: толщина (3–4 мм)");
            Field(profiles, "HorizontalOffset", "Утопление горизонтали от лица");
            var glazing = Section(details, "Штапики и мини-упоры · мм", false);
            Field(glazing, "BeadWidth", "Лицевой штапик: ширина");
            Field(glazing, "RearBeadWidth", "Задний мини-упор: ширина");
            Field(glazing, "GlassEdgeGap", "Зазор стекла по каждому краю");
            Field(glazing, "GasketThickness", "Прокладка с каждой стороны");
            Field(glazing, "BeadCornerGap", "Зазор стыка полос в углах");
            Field(glazing, "BeadTabWidth", "Ширина крайнего шипа");
            Field(glazing, "BeadEarWidth", "Ширина отгибаемого ушка");
            Field(glazing, "BeadProjection", "Выступ крайних шипов");
            Field(glazing, "BeadLocatorWidth", "Ширина центровочного шипа");
            Field(glazing, "BeadLocatorProjection", "Выступ центровочного шипа");
            Field(glazing, "BeadEndInset", "Отступ фиксаторов от торцов");
            glazing.ToolTip = "Центральный шип — центровочный; крайние ушки отгибаются после вставки.";
            var joints = Section(details, "Шипы рамы и гибка", false);
            Field(joints, "JointTabWidth", "Ширина шипа рамы, мм");
            Field(joints, "JointPinWidth", "Ширина ответного язычка, мм");
            Field(joints, "JointProjection", "Выступ шипа рамы, мм");
            Field(joints, "JointTravel", "Сдвиг вниз для зацепления, мм");
            Field(joints, "SlotClearance", "Полный зазор пазов, мм");
            Field(joints, "BendRadius", "Внутренний радиус гиба, мм");
            Field(joints, "KFactor", "K-фактор гибки");
            joints.ToolTip = "Радиус и K-фактор уточняются по пробной гибке.";
            var mounts = Section(details, "Крепление к стенам", false);
            Field(mounts, "MountHoleDiameter", "Диаметр отверстия, мм");
            Field(mounts, "MountHolePitch", "Максимальный шаг, мм");
            Field(mounts, "MountHoleEndInset", "Отступ от торца, мм");

            var output = Section(details, "Развёртки и проект", false);
            var marking = Section(details, "Маркировка", false);
            Field(marking, "MarkHeight", "Высота кода, мм");
            Field(marking, "MarkPostHeight", "Код стойки, мм");
            Field(marking, "MarkEdgeInset", "Отступ от кромки, мм");
            marking.ToolTip = "Стойки — в зоне, закрытой горизонталью. Остальные коды — на язычках. Высота подгоняется по свободному металлу.";
            _frameCut = Button("Только рама", async (_, __) => await OpenFlats(false)); output.Children.Add(_frameCut);
            _beadCut = Button("Только штапики и упоры", async (_, __) => await OpenFlats(true)); output.Children.Add(_beadCut);
            _section = Button("Разрез стекла", (_, __) => Safe(OpenSection)); output.Children.Add(_section);
            output.Children.Add(Button("Загрузить проект…", (_, __) => Safe(Load)));
            _openFolder = Button("Открыть папку проекта", (_, __) => Safe(() =>
                Process.Start(new ProcessStartInfo(_folder) { UseShellExecute = true })));
            _openFolder.IsEnabled = false; output.Children.Add(_openFolder);

            var actions = new UniformGrid { Columns = 3, Margin = new Thickness(0, 4, 0, 0) };
            footer.Children.Add(actions);
            _threeD = Button("3D", (_, __) => Safe(Open3D)); actions.Children.Add(_threeD);
            _draw = Button("Чертёж", async (_, __) => await OpenDrawing()); actions.Children.Add(_draw);
            _draw.ToolTip = "Сборочный чертёж в CorelDRAW, масштаб 1:1.";
            _save = DockerTheme.Primary(Button("Сохранить…", async (_, __) => await Save())); actions.Children.Add(_save);
            _save.ToolTip = "Проект, развёртки, раскладка по листам и маркировка для сборки.";
            _ready = true; Update();
        }

        internal Image DetachPreview()
        {
            if (_previewDocked)
            {
                _previewDocked = false;
                ((Panel)_preview.Parent).Children.Remove(_preview);
                _preview.Height = Double.NaN;
                _preview.Margin = new Thickness(12);
            }
            return _preview;
        }
        private LoftPartitionOptions Options()
        {
            var o = new LoftPartitionOptions { DoorEnabled = _door.IsChecked == true,
                AlignTopRowWithDoor = _alignTop.IsChecked == true, PerimeterWallFacing = _perimeterWall.IsChecked == true,
                LeftWallFacing = _leftWall.IsChecked == true,
                AutoTopColumns = _autoTopColumns.IsChecked == true, FitDoorToColumns = _fitDoor.IsChecked == true };
            foreach (var entry in _fields)
            {
                if (!o.AutoTopColumns && entry.Key == "TotalColumns") continue;
                if (entry.Key == "RequestedDoorWidth" && (!o.DoorEnabled || !o.AutoTopColumns || !o.FitDoorToColumns)) continue;
                if (o.AutoTopColumns && (entry.Key == "TopColumns" || entry.Key == "TopWidths")) continue;
                if (o.AutoTopColumns && (entry.Key == "LeftColumns" || entry.Key == "RightColumns")) continue;
                if (o.AutoTopColumns && o.FitDoorToColumns && (entry.Key == "LeftWidths" || entry.Key == "RightWidths")) continue;
                if (!o.DoorEnabled && (entry.Key.StartsWith("Door", StringComparison.Ordinal) ||
                    entry.Key.StartsWith("Right", StringComparison.Ordinal) || entry.Key.StartsWith("Top", StringComparison.Ordinal))) continue;
                var prop = typeof(LoftPartitionOptions).GetProperty(entry.Key);
                if (prop.PropertyType == typeof(string)) { prop.SetValue(o, entry.Value.Text); continue; }
                double n = Read(entry.Value, entry.Key);
                if (prop.PropertyType == typeof(int))
                {
                    if (n != Math.Truncate(n) || n < 1 || n > 20) throw new InvalidOperationException("Количество ячеек: целое число от 1 до 20.");
                    prop.SetValue(o, (int)n);
                }
                else prop.SetValue(o, n);
            }
            return o;
        }
        private void PositionDoor(string position)
        {
            double w = Read(_fields["Width"], "Ширина"),
                d = Read(_fields["DoorWidth"], "Проём");
            _fields["DoorX"].Text = LoftPartitionModel.F(position == "Слева" ? 0 : position == "Справа" ? w - d : (w - d) / 2);
        }
        private void RestoreRequestedDoorWidth()
        {
            double width = Read(_fields["Width"], "Ширина"), oldWidth = Read(_fields["DoorWidth"], "Проём"),
                requested = Read(_fields["RequestedDoorWidth"], "Желаемая ширина"), x = Read(_fields["DoorX"], "Положение");
            double nextX = Math.Abs(x) < .001 ? 0 : Math.Abs(x + oldWidth - width) < .001 ? width - requested : x + (oldWidth - requested) / 2;
            _ready = false;
            try
            {
                _fields["DoorWidth"].Text = requested.ToString("0.######", CultureInfo.InvariantCulture);
                _fields["DoorX"].Text = Math.Max(0, Math.Min(Math.Max(0, width - requested), nextX)).ToString("0.######", CultureInfo.InvariantCulture);
            }
            finally { _ready = true; }
        }
        private void Changed()
        {
            if (!_ready) return;
            _revision++;
            _model = null; Actions(false);
            _timer.Stop(); _timer.Start();
        }
        private void Update()
        {
            if (!_ready) return;
            _timer.Stop();
            _doorFields.IsEnabled = _rightFields.IsEnabled = _topFields.IsEnabled = _door.IsChecked == true;
            _alignTop.IsEnabled = _door.IsChecked == true;
            bool autoTop = _autoTopColumns.IsChecked == true;
            _fitDoor.IsEnabled = autoTop;
            ((FrameworkElement)_fields["TopColumns"].Parent).IsEnabled = !autoTop;
            ((FrameworkElement)_fields["TopWidths"].Parent).IsEnabled = !autoTop;
            ((FrameworkElement)_fields["TotalColumns"].Parent).IsEnabled = autoTop;
            ((FrameworkElement)_fields["LeftColumns"].Parent).IsEnabled = !autoTop;
            ((FrameworkElement)_fields["RightColumns"].Parent).IsEnabled = !autoTop;
            bool fitting = autoTop && _fitDoor.IsChecked == true;
            _fields["DoorWidth"].IsReadOnly = fitting;
            ((FrameworkElement)_fields["RequestedDoorWidth"].Parent).IsEnabled = fitting;
            ((FrameworkElement)_fields["LeftWidths"].Parent).IsEnabled = !fitting;
            ((FrameworkElement)_fields["RightWidths"].Parent).IsEnabled = !fitting;
            bool aligned = _door.IsChecked == true && _alignTop.IsChecked == true;
            _labels["RowHeights"].Text = aligned ? "Высоты остальных рядов, мм" : "Высоты ячеек, мм";
            try
            {
                _model = LoftPartitionModel.Build(Options());
                _ready = false;
                try
                {
                    if (autoTop && _model.Options.DoorEnabled)
                    {
                        _fields["TopColumns"].Text = _model.Options.TopColumns.ToString(CultureInfo.InvariantCulture);
                        _fields["LeftColumns"].Text = _model.Options.LeftColumns.ToString(CultureInfo.InvariantCulture);
                        _fields["RightColumns"].Text = _model.Options.RightColumns.ToString(CultureInfo.InvariantCulture);
                        if (_model.Options.FitDoorToColumns)
                        {
                            _fields["DoorWidth"].Text = _model.Options.DoorWidth.ToString("0.######", CultureInfo.InvariantCulture);
                            _fields["DoorX"].Text = _model.Options.DoorX.ToString("0.######", CultureInfo.InvariantCulture);
                        }
                    }
                }
                finally { _ready = true; }
                _preview.Source = Preview(_model);
                var sizes = _model.Cells.GroupBy(c => LoftPartitionModel.F(c.Width) + " × " + LoftPartitionModel.F(c.Height))
                    .Select(g => g.Count() + " шт. " + g.Key).ToArray();
                var o = _model.Options;
                _summary.Text = _model.Cells.Count + " ячеек" + (o.DoorEnabled ? " · проём " +
                    o.DoorWidth.ToString("0.#", CultureInfo.GetCultureInfo("ru-RU")) + " × " + LoftPartitionModel.F(o.DoorHeight) + " мм" : "");
                _summary.ToolTip = _model.Members.Count + " профилей · " + _model.Beads.Count + " полос штапиков/упоров\n" +
                    "Лист " + LoftPartitionModel.F(o.SheetThickness) + " · вертикали " + LoftPartitionModel.F(o.VerticalFace) + " × " + LoftPartitionModel.F(o.VerticalDepth) +
                    " · горизонтали " + LoftPartitionModel.F(o.HorizontalFace) + " × " + LoftPartitionModel.F(o.HorizontalDepth) + " мм\nЧистые проёмы: " +
                    String.Join("; ", sizes.Take(6)) + (sizes.Length > 6 ? "; …" : "") + " мм.\n" +
                    "Стекло " + LoftPartitionModel.F(o.GlassThickness) + " мм · штапик " + LoftPartitionModel.F(o.BeadWidth) + " мм · задний упор " + LoftPartitionModel.F(o.RearBeadWidth) + " мм";
                TextColor(_summary, false);
                Actions(true);
            }
            catch (Exception e)
            {
                _model = null; _preview.Source = null;
                _summary.Text = e.GetBaseException().Message; _summary.ToolTip = null; TextColor(_summary, true);
                Actions(false);
            }
        }
        private void Actions(bool valid)
        { _draw.IsEnabled = _save.IsEnabled = _frameCut.IsEnabled = _beadCut.IsEnabled = _section.IsEnabled = _nest.IsEnabled = _threeD.IsEnabled = valid && !_busy; }
        private void Open3D()
        {
            if (_threeDWindow != null && _threeDWindow.IsVisible) { _threeDWindow.Activate(); return; }
            _threeDWindow = new LoftPartition3DWindow(Options(), Options);
            var owner = Window.GetWindow(this); if (owner != null) _threeDWindow.Owner = owner;
            _threeDWindow.Show();
        }
        private async Task OpenDrawing()
        {
            try
            {
                var p = LoftPartitionModel.Build(Options()); int revision = _revision; _busy = true; Actions(false);
                string path = await Task.Run(() =>
                {
                    var f = LoftPartitionFabrication.Build(p);
                    string file = Path.Combine(Path.GetTempPath(), "Vanya-Loft-" + Guid.NewGuid().ToString("N") + ".svg");
                    LoftPartitionOutput.Assembly(p, f).Save(file); return file;
                });
                if (revision != _revision) return;
                LoftPartitionOutput.OpenInCorel(path); _status("Открыта сборочная схема с общими кодами одинаковых деталей.", false);
            }
            catch (Exception e) { _status("Чертёж: " + e.GetBaseException().Message, true); }
            finally { _busy = false; Actions(_model != null); }
        }
        private async Task Save()
        {
            try
            {
                var p = LoftPartitionModel.Build(Options());
                using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "Куда сохранить развёртки и проект перегородки?" })
                {
                    if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                    string parent = dialog.SelectedPath; _busy = true; Actions(false);
                    _status("Строю развёртки рамы, штапиков и ответные пазы…", false);
                    _folder = await Task.Run(() => LoftPartitionOutput.Save(parent, p));
                    _openFolder.IsEnabled = true; _status("Развёртки и маркировка сохранены: " + _folder, false);
                }
            }
            catch (Exception e) { _status("Развёртки: " + e.GetBaseException().Message, true); }
            finally { _busy = false; Actions(_model != null); }
        }
        private async Task OpenFlats(bool? beads)
        {
            try
            {
                var p = LoftPartitionModel.Build(Options()); int revision = _revision; _busy = true; Actions(false);
                _status("Строю параметрические развёртки…", false);
                string path = await Task.Run(() =>
                {
                    var f = LoftPartitionFabrication.Build(p);
                    string file = Path.Combine(Path.GetTempPath(), "Vanya-Loft-Flats-" + Guid.NewGuid().ToString("N") + ".svg");
                    (beads.HasValue ? LoftPartitionFlatOutput.Layout(f, beads.Value, true) : LoftPartitionFlatOutput.NestOverview(LoftNestLayout.Build(f, f.Parts), true)).Save(file); return file;
                });
                if (revision != _revision) { _status("Параметры изменились во время построения. Откройте развёртки ещё раз.", false); return; }
                LoftPartitionOutput.OpenInCorel(path);
                _status("Открыта карта развёрток: рез, гибы и маркировка в отдельных группах.", false);
            }
            catch (Exception e) { _status("Развёртки: " + e.GetBaseException().Message, true); }
            finally { _busy = false; Actions(_model != null); }
        }
        private void OpenSection()
        {
            var p = LoftPartitionModel.Build(Options());
            string path = Path.Combine(Path.GetTempPath(), "Vanya-Loft-Glass-" + Guid.NewGuid().ToString("N") + ".svg");
            LoftPartitionFlatOutput.GlazingSection(p).Save(path); LoftPartitionOutput.OpenInCorel(path);
        }
        private void Load()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Параметры перегородки", Filter = "Проект перегородки|model.json|JSON|*.json" };
            if (dialog.ShowDialog() != true) return;
            var o = LoftPartitionOutput.Load(dialog.FileName);
            ApplyOptions(o);
            _status("Параметры перегородки загружены.", false);
        }
        internal void ApplyOptions(LoftPartitionOptions o)
        {
            _ready = false;
            try
            {
                foreach (var entry in _fields)
                {
                    object value = typeof(LoftPartitionOptions).GetProperty(entry.Key).GetValue(o);
                    entry.Value.Text = value is double ? LoftPartitionModel.F((double)value) : Convert.ToString(value, CultureInfo.InvariantCulture);
                }
                _door.IsChecked = o.DoorEnabled;
                _alignTop.IsChecked = o.AlignTopRowWithDoor;
                _perimeterWall.IsChecked = o.PerimeterWallFacing;
                _leftWall.IsChecked = o.LeftWallFacing;
                _autoTopColumns.IsChecked = o.AutoTopColumns;
                _fitDoor.IsChecked = o.FitDoorToColumns;
            }
            finally { _ready = true; Update(); }
        }
        private void Safe(Action action)
        {
            try { action(); }
            catch (Exception e) { _status("Перегородка: " + e.GetBaseException().Message, true); }
        }
        private static double Read(TextBox field, string name)
        {
            double n;
            if (!Double.TryParse(field.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out n)
                || Double.IsNaN(n) || Double.IsInfinity(n)) throw new InvalidOperationException((field.Tag ?? name) + ": введите число.");
            return n;
        }
        private static StackPanel[] PairColumns(Panel parent)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var left = new StackPanel(); var right = new StackPanel();
            row.Children.Add(left); Grid.SetColumn(right, 2); row.Children.Add(right); parent.Children.Add(row);
            return new[] { left, right };
        }
        private void Field(Panel panel, string property, string label, bool list = false, bool compact = false)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            bool counter = typeof(LoftPartitionOptions).GetProperty(property).PropertyType == typeof(int);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (compact)
            {
                row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            else row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(list || counter ? 112 : 78) });
            var text = Note(label); text.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(text);
            _labels[property] = text;
            object value = typeof(LoftPartitionOptions).GetProperty(property).GetValue(new LoftPartitionOptions());
            var field = new TextBox { Text = Convert.ToString(value, CultureInfo.InvariantCulture), Tag = label,
                FontSize = 11, Padding = new Thickness(3), MinWidth = 0 };
            field.TextChanged += (_, __) => Changed(); _fields.Add(property, field);
            if (counter)
            {
                var buttons = new Grid();
                buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                var minus = CounterButton("−", label, field, -1);
                var plus = CounterButton("+", label, field, 1);
                buttons.Children.Add(minus); Grid.SetColumn(field, 1); buttons.Children.Add(field);
                Grid.SetColumn(plus, 2); buttons.Children.Add(plus);
                if (compact) Grid.SetRow(buttons, 1); else Grid.SetColumn(buttons, 1);
                row.Children.Add(buttons);
                field.TextAlignment = TextAlignment.Center;
                field.PreviewKeyDown += (_, e) =>
                {
                    if (e.Key != Key.Up && e.Key != Key.Down) return;
                    Step(field, e.Key == Key.Up ? 1 : -1); e.Handled = true;
                };
            }
            else { if (compact) Grid.SetRow(field, 1); else Grid.SetColumn(field, 1); row.Children.Add(field); }
            if (list) field.ToolTip = "Пусто — поровну. Например: 500 * (остаток). Разделитель — пробел или ;. Размеры между гранями профилей.";
            panel.Children.Add(row);
        }
        private static RepeatButton CounterButton(string title, string label, TextBox field, int step)
        {
            var button = new RepeatButton { Content = title, Padding = new Thickness(0), MinWidth = 24,
                MinHeight = 25, Delay = 400, Interval = 100 };
            System.Windows.Automation.AutomationProperties.SetName(button, label + (step > 0 ? ": увеличить" : ": уменьшить"));
            button.Click += (_, __) => Step(field, step); return button;
        }
        private static void Step(TextBox field, int step)
        {
            int n;
            if (!Int32.TryParse(field.Text.Trim(), out n)) n = 1;
            field.Text = Math.Max(1, Math.Min(20, n + step)).ToString(CultureInfo.InvariantCulture);
        }
        private static StackPanel Section(Panel parent, string title, bool expanded)
        {
            var panel = new StackPanel { Margin = new Thickness(2, 5, 2, 3) };
            parent.Children.Add(new Expander { Header = title, IsExpanded = expanded, Content = panel,
                Margin = new Thickness(0, 2, 0, 3), FontSize = 11 });
            return panel;
        }
        private static TextBlock Note(string text)
        {
            var note = new TextBlock { Text = text, FontSize = 11,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 4, 5) };
            TextColor(note, false); return note;
        }
        private static void TextColor(TextBlock text, bool error)
        {
            // Support both the original docker and its newer switchable theme.
            if (typeof(DockerTheme).GetField("MutedTextBrush", System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public) != null)
                text.SetResourceReference(TextBlock.ForegroundProperty,
                    error ? "VanyaTools.Theme.ErrorTextBrush" : "VanyaTools.Theme.MutedTextBrush");
            else text.Foreground = error ? Brushes.Firebrick : Brushes.DarkSlateGray;
        }
        private static Button Button(string title, RoutedEventHandler click)
        {
            var button = new Button { Content = title, FontSize = 11, Margin = new Thickness(0, 2, 4, 5), Padding = new Thickness(5) };
            button.Click += click; return button;
        }
        internal static DrawingImage Preview(LoftPartitionModel p)
        {
            var o = p.Options;
            double labelScale = Math.Min(1, Math.Min(o.Width, o.Height) / 2500);
            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, o.Width + 200 * labelScale, o.Height + 240 * labelScale));
                double ox = 120 * labelScale, oy = 140 * labelScale;
                foreach (var c in p.Cells)
                    dc.DrawRectangle(Brushes.LightBlue, null, new Rect(ox + c.X, oy + o.Height - c.Y - c.Height, c.Width, c.Height));
                foreach (var m in p.Members)
                    dc.DrawRectangle(Brushes.DarkSlateGray, null, new Rect(ox + m.X, oy + o.Height - m.Y - m.Height, m.Width, m.Height));
                foreach (var b in p.Beads.Where(b => !b.Rear))
                {
                    var r = b.Bounds;
                    dc.DrawRectangle(Brushes.BurlyWood, null, new Rect(ox + r.X, oy + o.Height - r.Y - r.Height, r.Width, r.Height));
                }
                foreach (var c in p.Cells.Where(c => c.Width >= 160 && c.Height >= 140))
                    Label(dc, c.Zone + c.Column + "/" + c.Row, ox + c.X + c.Width / 2,
                        oy + o.Height - c.Y - c.Height / 2, Math.Min(90 * labelScale, c.Width / 4));
                Label(dc, LoftPartitionModel.F(o.Width) + " мм", ox + o.Width / 2, 65 * labelScale, 90 * labelScale);
                dc.PushTransform(new RotateTransform(-90, 50 * labelScale, oy + o.Height / 2));
                Label(dc, LoftPartitionModel.F(o.Height) + " мм", 50 * labelScale, oy + o.Height / 2, 90 * labelScale); dc.Pop();
                if (o.DoorEnabled && o.DoorWidth >= 250)
                {
                    Label(dc, "Проём", ox + o.DoorX + o.DoorWidth / 2, oy + o.Height - o.DoorHeight / 2 - 80 * labelScale, 85 * labelScale);
                    Label(dc, LoftPartitionModel.F(o.DoorWidth) + " × " + LoftPartitionModel.F(o.DoorHeight),
                        ox + o.DoorX + o.DoorWidth / 2, oy + o.Height - o.DoorHeight / 2 + 55 * labelScale, 75 * labelScale);
                }
            }
            group.Freeze(); return new DrawingImage(group);
        }
        private static void Label(DrawingContext dc, string text, double x, double y, double size)
        {
            var ft = new FormattedText(text, CultureInfo.GetCultureInfo("ru-RU"), FlowDirection.LeftToRight,
                new Typeface("Arial"), size, Brushes.DarkSlateGray, 1.0);
            dc.DrawText(ft, new Point(x - ft.Width / 2, y - ft.Height / 2));
        }
    }
}
