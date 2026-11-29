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
        private readonly CheckBox _door, _alignTop, _perimeterWall, _autoTopColumns, _fitDoor;
        private readonly TextBlock _alignHint;
        private readonly Image _preview;
        private readonly TextBlock _summary;
        private readonly Button _draw, _save, _openFolder, _frameCut, _beadCut, _section, _nest, _threeD;
        private LoftPartition3DWindow _threeDWindow;
        private readonly StackPanel _doorFields, _rightFields, _topFields;
        private readonly DispatcherTimer _timer;
        private LoftPartitionModel _model;
        private bool _ready, _busy;
        private int _revision;
        private string _folder;

        public LoftPartitionTab(Action<string, bool> status)
        {
            _status = status;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _timer.Tick += (_, __) => { _timer.Stop(); Update(); };
            Unloaded += (_, __) => _timer.Stop();
            Loaded += (_, __) => { if (_ready) Update(); };
            var panel = new StackPanel { Margin = new Thickness(6) };
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            panel.Children.Add(new TextBlock { Text = "Лофт-перегородка", FontSize = 14,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
            panel.Children.Add(Note("Рама на зацепах, лицевые штапики и узкие задние упоры. Параметрические развёртки с ответными пазами и маркировкой."));
            Field(panel, "Width", "Наружная ширина, мм");
            Field(panel, "Height", "Наружная высота, мм");
            _preview = new Image { Height = 245, Stretch = Stretch.Uniform, Margin = new Thickness(0, 5, 0, 5) };
            panel.Children.Add(_preview);
            _summary = Note(""); panel.Children.Add(_summary);

            var doorPanel = Section(panel, "Дверной проём", true);
            _door = new CheckBox { Content = "Добавить проём без порога", IsChecked = true, FontSize = 11,
                Margin = new Thickness(0, 2, 0, 6) };
            doorPanel.Children.Add(_door);
            _door.Checked += (_, __) => Changed(); _door.Unchecked += (_, __) => Changed();
            _doorFields = new StackPanel(); doorPanel.Children.Add(_doorFields);
            Field(_doorFields, "DoorWidth", "Чистая ширина, мм");
            Field(_doorFields, "RequestedDoorWidth", "Желаемая ширина под сетку, мм");
            Field(_doorFields, "DoorHeight", "Чистая высота от пола, мм");
            Field(_doorFields, "DoorX", "Слева до края чистого проёма, мм");
            var placement = new WrapPanel(); _doorFields.Children.Add(placement);
            foreach (string title in new[] { "Слева", "По центру", "Справа" })
            {
                string position = title;
                placement.Children.Add(Button(title, (_, __) => Safe(() => PositionDoor(position))));
            }
            _doorFields.Children.Add(Note("Желаемая ширина используется для подбора сетки; фактическая — в поле чистой ширины. Высота — чистый проём, не полотно двери. Дверные стойки входят в наружный габарит."));

            var grid = Section(panel, "Количество и размеры ячеек", true);
            grid.Children.Add(Note("Размеры — между гранями профилей. Пустой список = поровну. Например, 500 * — первая ячейка 500 мм, вторая занимает остаток. Разделитель — пробел или ;"));
            _alignTop = new CheckBox { Content = "Верхний ряд — как над дверью", FontSize = 11,
                Margin = new Thickness(0, 2, 0, 5), IsChecked = false };
            grid.Children.Add(_alignTop);
            _alignTop.Checked += (_, __) => Changed(); _alignTop.Unchecked += (_, __) => Changed();
            _alignHint = Note("Верхние ячейки слева и справа совпадают по высоте с верхними ячейками над дверью. Список высот ниже задаёт только остальные ряды.");
            grid.Children.Add(_alignHint);
            _autoTopColumns = new CheckBox { Content = "Общая сетка столбцов, включая верх над дверью", IsChecked = true, Margin = new Thickness(0, 3, 0, 6) };
            _autoTopColumns.Checked += (_, __) => Changed(); _autoTopColumns.Unchecked += (_, __) => Changed(); grid.Children.Add(_autoTopColumns);
            Field(grid, "TotalColumns", "Всего столбцов по ширине");
            Field(grid, "Rows", "Рядов слева и справа, снизу вверх");
            Field(grid, "RowHeights", "Высоты ячеек, мм", true);
            Field(grid, "LeftColumns", "Столбцов слева / без двери");
            Field(grid, "LeftWidths", "Ширины слева / без двери, мм", true);
            _rightFields = new StackPanel(); grid.Children.Add(_rightFields);
            Field(_rightFields, "RightColumns", "Столбцов справа");
            Field(_rightFields, "RightWidths", "Ширины справа, мм", true);
            _topFields = new StackPanel(); grid.Children.Add(_topFields);
            _fitDoor = new CheckBox { Content = "Выровнять проём по сетке", IsChecked = true, Margin = new Thickness(0, 0, 0, 6) };
            _fitDoor.Checked += (_, __) => Changed();
            _fitDoor.Unchecked += (_, __) => { if (_ready && _autoTopColumns.IsChecked == true) Safe(RestoreRequestedDoorWidth); Changed(); }; _topFields.Children.Add(_fitDoor);
            Field(_topFields, "TopColumns", "Сегментов над проёмом");
            _topFields.Children.Add(Note("Общий счётчик включает столбцы слева, справа и над дверью. Верх проёма занимает ближайшее целое число сегментов. Подгонка меняет ширину и положение двери по сетке; примыкание к стене сохраняется. Желаемая ширина хранится отдельно. Перемычка цельная."));
            Field(_topFields, "TopWidths", "Ширины над дверью, мм", true);
            Field(_topFields, "TopRows", "Рядов над дверью");
            Field(_topFields, "TopHeights", "Высоты над дверью, мм", true);

            var profiles = Section(panel, "Профили и стекло · мм", false);
            _perimeterWall = new CheckBox { Content = "Периметр открыт к стенам, полу и потолку", IsChecked = true, Margin = new Thickness(0, 2, 0, 7) };
            _perimeterWall.Checked += (_, __) => Changed(); _perimeterWall.Unchecked += (_, __) => Changed(); profiles.Children.Add(_perimeterWall);
            Field(profiles, "SheetThickness", "Толщина листа");
            Field(profiles, "VerticalFace", "Вертикаль: лицевая ширина");
            Field(profiles, "VerticalDepth", "Вертикаль: наружная глубина");
            Field(profiles, "HorizontalFace", "Горизонталь: лицевая ширина");
            Field(profiles, "HorizontalDepth", "Горизонталь: наружная глубина");
            Field(profiles, "GlassThickness", "Стекло: толщина (3–4 мм)");
            Field(profiles, "HorizontalOffset", "Утопление горизонтали от лица");
            profiles.Children.Add(Note("Внутренние швеллеры открыты назад, периметр — к основанию. Отступ 5 мм центрирует горизонталь глубиной 30 мм относительно стойки 40 мм."));
            var glazing = Section(panel, "Штапики и мини-упоры · мм", false);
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
            glazing.Children.Add(Note("По четыре полосы с каждой стороны. Горизонтальные полной длины, вертикальные между ними. Центральный шип не гнуть; крайние ушки отгибаются после вставки."));
            var joints = Section(panel, "Шипы рамы и гибка", false);
            Field(joints, "JointTabWidth", "Ширина шипа рамы, мм");
            Field(joints, "JointPinWidth", "Ширина ответного язычка, мм");
            Field(joints, "JointProjection", "Выступ шипа рамы, мм");
            Field(joints, "JointTravel", "Сдвиг вниз для зацепления, мм");
            Field(joints, "SlotClearance", "Полный зазор пазов, мм");
            Field(joints, "BendRadius", "Внутренний радиус гиба, мм");
            Field(joints, "KFactor", "K-фактор гибки");
            joints.Children.Add(Note("Стартовые радиус и K-фактор замените значениями своего производства после пробы. Нижние крайние узлы и короткие стойки имеют отдельные варианты соединений — они описаны в комплекте."));
            var mounts = Section(panel, "Крепление периметра к основанию", false);
            Field(mounts, "MountHoleDiameter", "Диаметр отверстия, мм");
            Field(mounts, "MountHolePitch", "Максимальный шаг, мм");
            Field(mounts, "MountHoleEndInset", "Отступ от торца, мм");
            mounts.Children.Add(Note("Отверстия в закрытой стенке профиля. Модель обходит пазы; головка и длина крепежа выбираются отдельно под основание."));
            var nesting = Section(panel, "Плотный нест по листам", false);
            Field(nesting, "NestSheetWidth", "Ширина листа, мм"); Field(nesting, "NestSheetHeight", "Длина листа, мм");
            Field(nesting, "NestGap", "Расстояние между деталями, мм"); Field(nesting, "NestMargin", "Поле по краю листа, мм");
            nesting.Children.Add(Note("Рамные детали поворачиваются на 90°, одинаковые полосы размещаются навстречу шипами. Одинаковая геометрия и гибы получают один код и количество."));

            _threeD = DockerTheme.Primary(Button("Открыть 3D сборку", (_, __) => Safe(Open3D))); panel.Children.Add(_threeD);
            _draw = Button("Чертёж в CorelDRAW · 1:1", async (_, __) => await OpenDrawing()); panel.Children.Add(_draw);
            _frameCut = Button("Развёртки рамы в CorelDRAW", async (_, __) => await OpenFlats(false)); panel.Children.Add(_frameCut);
            _beadCut = Button("Развёртки штапиков и упоров в CorelDRAW", async (_, __) => await OpenFlats(true)); panel.Children.Add(_beadCut);
            _nest = Button("Плотный нест всех деталей", async (_, __) => await OpenFlats(null)); panel.Children.Add(_nest);
            _section = Button("Разрез посадки стекла", (_, __) => Safe(OpenSection)); panel.Children.Add(_section);
            _save = DockerTheme.Primary(Button("Сохранить развёртки, маркировку и проект", async (_, __) => await Save())); panel.Children.Add(_save);
            panel.Children.Add(Button("Загрузить параметры из model.json", (_, __) => Safe(Load)));
            _openFolder = Button("Открыть папку проекта", (_, __) => Safe(() =>
                Process.Start(new ProcessStartInfo(_folder) { UseShellExecute = true })));
            _openFolder.IsEnabled = false; panel.Children.Add(_openFolder);
            panel.Children.Add(Note("Комплект: чистый рез, карты гибки и маркировки, SVG каждой детали, размеры стекла и пары шип/паз. Задание станку готовьте из групп CUT; подписи и гибы обрабатываются отдельно."));
            _ready = true; Update();
        }

        private LoftPartitionOptions Options()
        {
            var o = new LoftPartitionOptions { DoorEnabled = _door.IsChecked == true,
                AlignTopRowWithDoor = _alignTop.IsChecked == true, PerimeterWallFacing = _perimeterWall.IsChecked == true,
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
            _alignHint.Visibility = aligned ? Visibility.Visible : Visibility.Collapsed;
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
                _summary.Text = _model.Cells.Count + " ячеек · " + _model.Members.Count + " профилей · " + _model.Beads.Count + " полос штапиков/упоров\n" +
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
                _summary.Text = e.GetBaseException().Message; TextColor(_summary, true);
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
                _autoTopColumns.IsChecked = o.AutoTopColumns;
                _fitDoor.IsChecked = o.FitDoorToColumns;
            }
            finally { _ready = true; Update(); }
            _status("Параметры перегородки загружены.", false);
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
        private void Field(Panel panel, string property, string label, bool list = false)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            bool counter = typeof(LoftPartitionOptions).GetProperty(property).PropertyType == typeof(int);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(list || counter ? 112 : 70) });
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
                Grid.SetColumn(plus, 2); buttons.Children.Add(plus); Grid.SetColumn(buttons, 1); row.Children.Add(buttons);
                field.TextAlignment = TextAlignment.Center;
                field.PreviewKeyDown += (_, e) =>
                {
                    if (e.Key != Key.Up && e.Key != Key.Down) return;
                    Step(field, e.Key == Key.Up ? 1 : -1); e.Handled = true;
                };
            }
            else { Grid.SetColumn(field, 1); row.Children.Add(field); }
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
            var panel = new StackPanel { Margin = new Thickness(2, 5, 2, 5) };
            parent.Children.Add(new Expander { Header = title, IsExpanded = expanded, Content = panel,
                Margin = new Thickness(0, 4, 0, 6), FontSize = 11 });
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
            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, o.Width + 200, o.Height + 240));
                double ox = 120, oy = 140;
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
                        oy + o.Height - c.Y - c.Height / 2, Math.Min(90, c.Width / 4));
                Label(dc, LoftPartitionModel.F(o.Width) + " мм", ox + o.Width / 2, 65, 90);
                dc.PushTransform(new RotateTransform(-90, 50, oy + o.Height / 2));
                Label(dc, LoftPartitionModel.F(o.Height) + " мм", 50, oy + o.Height / 2, 90); dc.Pop();
                if (o.DoorEnabled && o.DoorWidth >= 250)
                {
                    Label(dc, "Проём", ox + o.DoorX + o.DoorWidth / 2, oy + o.Height - o.DoorHeight / 2 - 80, 85);
                    Label(dc, LoftPartitionModel.F(o.DoorWidth) + " × " + LoftPartitionModel.F(o.DoorHeight),
                        ox + o.DoorX + o.DoorWidth / 2, oy + o.Height - o.DoorHeight / 2 + 55, 75);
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
