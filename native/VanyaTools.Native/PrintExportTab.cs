using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using VanyaTools.Printing;

namespace VanyaTools.Native
{
    internal sealed class PrintExportTab : UserControl
    {
        private readonly PrintExportSettings _settings;
        private readonly Action<string, bool> _status;
        private readonly StackPanel _panel;
        private readonly StackPanel _quickPanel;
        private readonly List<KeyValuePair<int, Button>> _jobs = new List<KeyValuePair<int, Button>>();
        private readonly Button _saveAs;
        private readonly CheckBox _selectionMargin, _quickSelectionMargin;
        private string _lastSaveDirectory;
        private readonly ComboBox[] _icc = new ComboBox[5];
        private readonly CheckBox[] _quickIcc = new CheckBox[5];
        private static readonly string[] QueueNames = {
            "PDF / SUB", "DTF · красная", "DTF · синяя", "UV · зелёная", "UV · жёлтая" };
        private readonly TextBlock _result;
        private readonly ComboBox _quality;
        private readonly SubRasterControls _raster = new SubRasterControls();
        private readonly Expander _advanced;
        private readonly List<StackPanel> _pendingPanels = new List<StackPanel>();
        private readonly List<Button> _retryButtons = new List<Button>();
        private string _pendingManifest, _pendingState;
        private bool _pendingInitialized;
        private sealed class SubRasterControls
        {
            internal CheckBox Enabled, Uv;
            internal ComboBox Model, Dpi;
        }
        private readonly DispatcherTimer _selectionWatch = new DispatcherTimer(DispatcherPriority.Background) {
            Interval = TimeSpan.FromMilliseconds(500) };
        private bool _busy, _refreshing, _tabLoaded, _quickLoaded;
        internal FrameworkElement QuickButtons => _quickPanel;
        internal event Action<object, int> QuickSelectionRead;

        internal PrintExportTab(PrintExportSettings settings, Action<string, bool> status)
        {
            _settings = settings; _status = status;
            _panel = new StackPanel { Margin = new Thickness(6) };
            Content = new ScrollViewer { Content = _panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            _panel.Children.Add(Title("Печать PDF · выделение или страница"));
            _quality = new ComboBox { ItemsSource = new[] { "300 DPI · детально", "150 DPI · компактно" },
                SelectedIndex = settings.PrintDpi == 150 ? 1 : 0, MinHeight = 27 };
            _quality.SelectionChanged += (_, __) => {
                if (!_refreshing) Safe(() => _settings.SetQuality(_quality.SelectedIndex == 1 ? 150 : 300));
            };
            _panel.Children.Add(_quality);
            _selectionMargin = CreateSelectionMarginToggle();
            _panel.Children.Add(_selectionMargin);
            _panel.Children.Add(CreateIccControls());
            _advanced = new Expander { Content = CreateSubRasterControls(), Margin = new Thickness(0, 3, 0, 4) };
            _panel.Children.Add(_advanced);
            _panel.Children.Add(CreatePendingControls());
            _saveAs = new Button { Content = "Сохранить PDF как…", MinHeight = 34, IsEnabled = false,
                Margin = new Thickness(0, 5, 0, 5),
                ToolTip = "Выберите папку и имя PDF для печати. Папки очередей SUB, DTF и UV останутся прежними." };
            DockerTheme.Primary(_saveAs);
            _saveAs.Click += (_, __) => Export(0, saveAs: true);
            _panel.Children.Add(_saveAs);
            DockerHelp.Add(_panel, "Выберите имя и место сохранения PDF. Папки быстрых кнопок настраиваются отдельно в разделе «Настройки → Печать PDF, DTF и UV». " +
                "Если есть выделение, размер PDF учитывает обводки и выбранное прозрачное поле. " +
                "Если выделения нет, перед экспортом активной страницы целиком появится подтверждение «Да / Нет». Масштаб 1:1. " +
                "Текст выводится кривыми. Тени и PowerClip подготавливаются автоматически. " +
                "Сведение объединяет рисунок и тени в один растр. Отдельные WHITE, CLEAR и CUT остаются векторными. " + PrintIccOptions.Help);
            _quickPanel = DockerLayout.ToolGroup("Очередь печати",
                "DTF и UV печатают выделение. SUB также позволяет отправить активный лист. " +
                "Галочка ICC под кнопкой сохраняет профили Corel. Звёздочка означает вручную выбранный профиль. " +
                "Снимите галочку для отправки без профилей. Сведение в растр находится в «Печать → Дополнительные настройки».");
            var quick = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 5 };
            quick.Children.Add(CreateQuickJob(1, Color.FromRgb(183, 48, 56)));
            quick.Children.Add(CreateQuickJob(2, Color.FromRgb(35, 100, 190)));
            quick.Children.Add(CreateQuickJob(3, Color.FromRgb(34, 126, 72)));
            quick.Children.Add(CreateQuickJob(4, Color.FromRgb(242, 201, 76)));
            quick.Children.Add(CreateQuickJob(0, Color.FromRgb(88, 101, 116)));
            _quickPanel.Children.Add(quick);
            _quickSelectionMargin = CreateSelectionMarginToggle();
            _quickPanel.Children.Add(_quickSelectionMargin);
            _quickPanel.Children.Add(CreatePendingControls());
            _result = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            _panel.Children.Add(_result);
            _settings.Changed += Refresh; Refresh();
            _selectionWatch.Tick += (_, __) => UpdateAvailability();
            Loaded += (_, __) => { _tabLoaded = true; UpdateSelectionWatch(); };
            Unloaded += (_, __) => { _tabLoaded = false; UpdateSelectionWatch(); };
            IsVisibleChanged += (_, __) => UpdateSelectionWatch();
            _quickPanel.Loaded += (_, __) => { _quickLoaded = true; UpdateSelectionWatch(); };
            _quickPanel.Unloaded += (_, __) => { _quickLoaded = false; UpdateSelectionWatch(); };
            _quickPanel.IsVisibleChanged += (_, __) => UpdateSelectionWatch();
            Loaded += (_, __) => InitializePending();
            _quickPanel.Loaded += (_, __) => InitializePending();
        }

        private FrameworkElement CreatePendingControls()
        {
            var panel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 3, 0, 5) };
            var retry = new Button { Content = "Повторить отправку готового PDF", MinHeight = 28,
                ToolTip = "Передаёт сохранённый PDF. Исходный макет повторно не обрабатывается." };
            retry.Click += (_, __) => RetryDelivery();
            var folder = new Button { Content = "Папка сохранённого PDF", MinHeight = 26, Margin = new Thickness(0, 2, 0, 0) };
            folder.Click += (_, __) => Safe(() => {
                if (_pendingManifest != null) Process.Start(new ProcessStartInfo(Path.GetDirectoryName(_pendingManifest)) { UseShellExecute = true });
            });
            panel.Children.Add(retry); panel.Children.Add(folder);
            _pendingPanels.Add(panel); _retryButtons.Add(retry);
            return panel;
        }

        private async void InitializePending()
        {
            if (_pendingInitialized) return;
            _pendingInitialized = true;
            await RefreshPending();
        }

        private async Task RefreshPending()
        {
            try
            {
                string path = await Task.Run(() => PrintDeliveryOutbox.LatestPending(PrintDeliveryOutbox.Root));
                PrintDeliveryJob job = path == null ? null : await Task.Run(() => PrintDeliveryOutbox.Load(path));
                _pendingManifest = path; _pendingState = job?.State;
                foreach (var panel in _pendingPanels) panel.Visibility = path == null ? Visibility.Collapsed : Visibility.Visible;
                foreach (var button in _retryButtons)
                {
                    button.Content = _pendingState == PrintDeliveryOutbox.Publishing ?
                        "Проверить результат отправки PDF" : "Повторить отправку готового PDF";
                    if (job != null) button.ToolTip = job.Name + "\n" + job.Folder + "\n" +
                        (_pendingState == PrintDeliveryOutbox.Publishing ? "Проверяет результат без повторной печати. Если очередь уже забрала PDF, проверьте её вручную." :
                        "Передаёт сохранённый PDF. Исходный макет повторно не обрабатывается.");
                }
            }
            catch (Exception error) { Log.Error("Could not read saved print jobs.", error); }
        }

        private void ReportProgress(string message)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => ReportProgress(message))); return; }
            _result.Text = message; _status(message, false);
        }

        private void ShowResult(SportPrintExporter.Result result, bool saved = false)
        {
            string text = "PDF 1:1 · " + result.WidthMm.ToString("0.##") + "×" + result.HeightMm.ToString("0.##") +
                " мм · " + (result.Bytes / 1048576.0).ToString("0.##") + " МБ\n" + result.Path;
            if (result.SortedCutContours > 0) text += "\nCUT: " + result.SortedCutContours + " контуров · сверху вниз змейкой.";
            if (!String.IsNullOrEmpty(result.Warning)) text += "\n" + result.Warning;
            _result.Text = text;
            string action = saved ? "PDF сохранён" : "PDF отправлен";
            _status(String.IsNullOrWhiteSpace(result.Warning) ? action + " · " + result.Path :
                action + ". " + result.Warning, !String.IsNullOrWhiteSpace(result.Warning));
        }

        private async void RetryDelivery()
        {
            if (_busy || _pendingManifest == null) return;
            _busy = true; _panel.IsEnabled = false; _quickPanel.IsEnabled = false;
            string manifest = _pendingManifest;
            try { ShowResult(await PrintJobExporter.DeliverPrepared(manifest, ReportProgress)); }
            catch (Exception error) { Log.Error("Saved print PDF delivery failed.", error); _result.Text = error.Message; _status(error.Message, true); }
            finally
            {
                await RefreshPending(); _panel.IsEnabled = true; _quickPanel.IsEnabled = true;
                _busy = false; UpdateAvailability();
            }
        }

        private static TextBlock Title(string text) => new TextBlock { Text = text, FontSize = 14,
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 5) };

        private CheckBox CreateSelectionMarginToggle()
        {
            var toggle = new CheckBox {
                Content = $"Прозрачная рамка · {PrintExportBounds.QueueSafetyMarginMm} мм", FontSize = 11,
                VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 4, 0, 3),
                ToolTip = new TextBlock { MaxWidth = 330, TextWrapping = TextWrapping.Wrap, Text =
                    $"Добавляет по {PrintExportBounds.QueueSafetyMarginMm} мм пустого поля со всех сторон выделения без печатной линии. " +
                    "Снимите галочку для PDF точно по габаритам выделения с обводками. " +
                    "Общая настройка для сохранения PDF, SUB, DTF и UV. Размер целого листа сохраняется." }
            };
            toggle.Click += (_, __) =>
            {
                try { _settings.SetSelectionMargin(toggle.IsChecked == true); }
                catch (Exception error) { Refresh(); _status(error.Message, true); }
            };
            return toggle;
        }

        private FrameworkElement CreateQuickJob(int index, Color color)
        {
            var column = new StackPanel();
            column.Children.Add(CreateJobButton(index, QueueNames[index], color));
            var toggle = _quickIcc[index] = new CheckBox {
                FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 0, 2),
                Padding = new Thickness(2, 0, 0, 0), MinHeight = 19
            };
            AutomationProperties.SetName(toggle, "С профилем ICC · " + QueueNames[index]);
            toggle.Click += (_, __) => SelectIcc(index, toggle.IsChecked == true
                ? _settings.IccFor(index).EnabledMode : PrintIccMode.Remove);
            column.Children.Add(toggle);
            return column;
        }

        private void SelectIcc(int index, PrintIccMode mode)
        {
            if (_refreshing) return;
            try { _settings.SetIccMode(index, mode); }
            catch (Exception error) { Refresh(); _status(error.Message, true); }
        }

        private FrameworkElement CreateIccControls()
        {
            var panel = new StackPanel();
            var queues = new StackPanel();
            for (int i = 0; i < QueueNames.Length; i++)
            {
                int index = i;
                var mode = _icc[i] = new ComboBox { FontSize = 11, MinHeight = 27,
                    ToolTip = new TextBlock { Text = PrintIccOptions.Help, MaxWidth = 350, TextWrapping = TextWrapping.Wrap } };
                AutomationProperties.SetName(mode, "Профили ICC · " + QueueNames[i]);
                mode.SelectionChanged += (_, __) =>
                {
                    if (mode.SelectedIndex >= 0) SelectIcc(index, (PrintIccMode)mode.SelectedIndex);
                };
                (i == 0 ? panel : queues).Children.Add(DockerLayout.FieldRow(i == 0 ? "ICC · PDF / SUB" : QueueNames[i], mode, 0));
            }
            panel.Children.Add(new Expander { Header = "Профили ICC · DTF и UV", Content = queues });
            return panel;
        }

        private FrameworkElement CreateSubRasterControls()
        {
            var controls = _raster;
            controls.Enabled = new CheckBox { Content = "SUB · Преобразовать в растр", FontSize = 11,
                Margin = new Thickness(1, 5, 0, 3) };
            controls.Uv = new CheckBox { Content = "UV · Свести цвет с WHITE/CLEAR", FontSize = 11,
                Margin = new Thickness(1, 0, 0, 3) };
            controls.Model = new ComboBox { ItemsSource = new[] { "RGB", "CMYK" }, MinHeight = 27,
                FontSize = 11, Margin = new Thickness(0, 0, 3, 0) };
            controls.Dpi = new ComboBox { ItemsSource = new[] { "150 DPI", "300 DPI", "600 DPI" },
                MinHeight = 27, FontSize = 11 };
            var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 5),
                ToolTip = new TextBlock { MaxWidth = 360, TextWrapping = TextWrapping.Wrap, Text =
                    "Сведение объединяет цвет и тени в один RGB- или CMYK-растр. Для смешанных профилей оставьте сведение выключенным. " +
                    "Выделите WHITE, CLEAR и CUT отдельными объектами вместе с рисунком. Они останутся векторными. " +
                    "С плашками у чётких краёв фон отсекается по порогу 50%. Участки плавной прозрачности сохраняются. Без плашек SUB даёт белый фон. Для UV нужна хотя бы одна плашка." } };
            panel.Children.Add(controls.Enabled);
            panel.Children.Add(controls.Uv);
            var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 2 };
            row.Children.Add(controls.Model); row.Children.Add(controls.Dpi); panel.Children.Add(row);
            void Save()
            {
                bool enabled = controls.Enabled.IsChecked == true;
                bool uv = controls.Uv.IsChecked == true;
                controls.Model.IsEnabled = controls.Dpi.IsEnabled = enabled || uv;
                if (_refreshing) return;
                Safe(() => _settings.SetSubRaster(new SubPrintRasterOptions {
                    Enabled = enabled, UvEnabled = uv, Cmyk = controls.Model.SelectedIndex == 1,
                    Dpi = controls.Dpi.SelectedIndex == 0 ? 150 : controls.Dpi.SelectedIndex == 2 ? 600 : 300
                }));
            }
            controls.Enabled.Checked += (_, __) => Save(); controls.Enabled.Unchecked += (_, __) => Save();
            controls.Uv.Checked += (_, __) => Save(); controls.Uv.Unchecked += (_, __) => Save();
            controls.Model.SelectionChanged += (_, __) => Save(); controls.Dpi.SelectionChanged += (_, __) => Save();
            return panel;
        }

        private PrintPdfDestination ChooseFile()
        {
            dynamic document = CorelApp.Get().ActiveDocument;
            if (document == null) throw new InvalidOperationException("Откройте документ CorelDRAW для печати.");
            string name = Convert.ToString(document.FileName);
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Сохранить PDF для печати", Filter = "PDF (*.pdf)|*.pdf",
                FileName = SportPrintExporter.SafeName(Path.GetFileNameWithoutExtension(name)) + " - печать.pdf",
                InitialDirectory = _lastSaveDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                DefaultExt = ".pdf", AddExtension = true, CheckPathExists = true,
                OverwritePrompt = true, RestoreDirectory = true
            };
            return dialog.ShowDialog() == true ? PrintPdfDestination.SaveAs(dialog.FileName) : null;
        }

        private Button CreateJobButton(int index, string text, Color color)
        {
            var button = new Button { MinHeight = 30, IsEnabled = false, Margin = new Thickness(1),
                Padding = new Thickness(3, 2, 3, 2),
                Content = new TextBlock { Text = index == 0 ? "SUB" : index >= 3 ? "UV" : "DTF",
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.NoWrap } };
            ToolTipService.SetShowOnDisabled(button, true);
            DockerTheme.Accent(button, color, index == 4, true);
            AutomationProperties.SetName(button, index == 0 ? text : text + " · экспорт выделения в папку");
            button.ToolTip = index == 0 ? "PDF 1:1: выделение, а без него — активная страница" : "Отправить выделение в PDF 1:1 в папку этой кнопки";
            if (index == 4)
            {
                var badge = new Grid { Width = 30, Height = 21, HorizontalAlignment = HorizontalAlignment.Center };
                var frame = new System.Windows.Shapes.Rectangle { StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 2, 2 }, RadiusX = 2, RadiusY = 2 };
                frame.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new Binding("Foreground") { Source = button });
                badge.Children.Add(frame);
                var label = new TextBlock { Text = "UV", FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                label.SetBinding(TextBlock.ForegroundProperty, new Binding("Foreground") { Source = button });
                badge.Children.Add(label);
                button.Content = badge;
            }
            button.Click += (_, __) => Export(index);
            _jobs.Add(new KeyValuePair<int, Button>(index, button));
            return button;
        }

        private void Refresh()
        {
            _refreshing = true;
            try
            {
                for (int i = 0; i < QueueNames.Length; i++)
                {
                    var icc = _settings.IccFor(i);
                    var items = new List<string> { PrintIccOptions.PreserveTitle, PrintIccOptions.RemoveTitle };
                    if (icc.Mode == PrintIccMode.Assign || !String.IsNullOrWhiteSpace(icc.ProfilePath))
                        items.Add(new PrintIccOptions { Mode = PrintIccMode.Assign, ProfilePath = icc.ProfilePath }.Description);
                    _icc[i].ItemsSource = items;
                    _icc[i].SelectedIndex = (int)icc.Mode;
                    var toggle = _quickIcc[i];
                    toggle.IsChecked = icc.Mode != PrintIccMode.Remove;
                    toggle.Content = icc.EnabledMode == PrintIccMode.Assign ? "ICC*" : "ICC";
                    toggle.ToolTip = new TextBlock { MaxWidth = 315, TextWrapping = TextWrapping.Wrap,
                        Text = QueueNames[i] + "\n" + icc.Description + "\n" +
                            (toggle.IsChecked == true ? "Снимите галочку для отправки без профилей." :
                            icc.EnabledMode == PrintIccMode.Assign ? "Включить выбранный профиль. " + items[2] :
                            "Включите, чтобы сохранить профили из CorelDRAW.") };
                }
                _quality.SelectedIndex = _settings.PrintDpi == 150 ? 1 : 0;
                _selectionMargin.IsChecked = _quickSelectionMargin.IsChecked = _settings.AddSelectionMargin;
                var raster = _settings.SubRasterFor();
                _raster.Enabled.IsChecked = raster.Enabled;
                _raster.Uv.IsChecked = raster.UvEnabled;
                _raster.Model.SelectedIndex = raster.Cmyk ? 1 : 0;
                _raster.Dpi.SelectedIndex = raster.Dpi == 150 ? 0 : raster.Dpi == 600 ? 2 : 1;
                _raster.Model.IsEnabled = _raster.Dpi.IsEnabled = raster.Enabled || raster.UvEnabled;
                string active = raster.Enabled ? (raster.UvEnabled ? "SUB, UV" : "SUB") : raster.UvEnabled ? "UV" : "";
                _advanced.Header = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Дополнительные настройки" +
                    (active.Length == 0 ? "" : "\nРастр включён · " + active) };
                foreach (var job in _jobs)
                {
                    string path = _settings.Folder(job.Key);
                    job.Value.ToolTip = new TextBlock { Text = QueueNames[job.Key] + "\n" +
                        (job.Key == 0 ? "PDF 1:1: выделение или активная страница после подтверждения" :
                            "PDF 1:1: только выделение. Выделите объекты в Corel, чтобы включить кнопку.") + "\n" +
                        (String.IsNullOrWhiteSpace(path) ? "Папка не выбрана. Откройте настройки печати." : path) + "\n" +
                        _settings.IccFor(job.Key).Description + ((job.Key == 0 && raster.Enabled) || (job.Key >= 3 && raster.UvEnabled) ?
                            "\nОбщий растр " + (raster.Cmyk ? "CMYK" : "RGB") + " · " + raster.Dpi + " DPI. Все цвета рисунка переводятся в одну модель." :
                            "\nТени и PowerClip подготавливаются автоматически.") +
                        (job.Key == 4 ? "\nКонтуры CUT: ряды сверху вниз, направление чередуется." : ""),
                        MaxWidth = 380, TextWrapping = TextWrapping.Wrap };
                }
            }
            finally { _refreshing = false; }
        }

        private void UpdateSelectionWatch()
        {
            if ((_tabLoaded && IsVisible) || (_quickLoaded && _quickPanel.IsVisible))
            {
                UpdateAvailability(); _selectionWatch.Start();
            }
            else _selectionWatch.Stop();
        }

        private void UpdateAvailability()
        {
            if (_busy) return;
            bool documentOpen = false;
            object selection = null;
            int selectionCount = 0;
            try
            {
                using (DockerUiWatchdog.Trace(Dispatcher, "PrintExportTab.UpdateAvailability"))
                {
                    dynamic app = CorelApp.Get();
                    if (app.ActiveDocument != null)
                    {
                        documentOpen = true;
                        dynamic range = app.ActiveSelectionRange;
                        selection = range;
                        selectionCount = range == null ? 0 : Convert.ToInt32(range.Count);
                    }
                }
            }
            catch
            {
                // Corel can reject calls while a native dialog is open.
                documentOpen = false;
                selection = null;
                selectionCount = 0;
            }
            if (_quickLoaded && _quickPanel.IsVisible)
                QuickSelectionRead?.Invoke(selection, selectionCount);
            if (_saveAs.IsEnabled != documentOpen) _saveAs.IsEnabled = documentOpen;
            foreach (var job in _jobs)
            {
                bool enabled = documentOpen && (job.Key == 0 || selectionCount > 0);
                if (job.Value.IsEnabled != enabled) job.Value.IsEnabled = enabled;
            }
        }

        private async void Export(int index, bool saveAs = false)
        {
            if (_busy) return;
            _busy = true; _panel.IsEnabled = false; _quickPanel.IsEnabled = false;
            try
            {
                var destination = saveAs ? ChooseFile() :
                    PrintPdfDestination.Queue(PrintExportSettings.NormalizeFolder(_settings.Folder(index)));
                if (destination == null) { ReportProgress("Сохранение PDF отменено."); return; }
                ReportProgress("Подготавливаю рисунок и PDF в Corel…");
                // Paint the phase before the synchronous native PDF publisher.
                // Corel COM remains on its original dispatcher thread.
                await Dispatcher.Yield(DispatcherPriority.Background);
                var result = await PrintJobExporter.Export(destination, _settings.PrintDpi == 150 ? 150 : 300, index,
                    _settings.IccFor(index), question => MessageBox.Show(question,
                        saveAs ? "Сохранение активного листа в PDF" : "Сублимация · печать активного листа", MessageBoxButton.YesNo, MessageBoxImage.Question,
                        MessageBoxResult.No) == MessageBoxResult.Yes,
                    addSelectionMargin: _settings.AddSelectionMargin, subRaster: _settings.SubRasterFor(), progress: ReportProgress);
                if (saveAs) _lastSaveDirectory = Path.GetDirectoryName(result.Path);
                ShowResult(result, saveAs);
            }
            catch (OperationCanceledException) { ReportProgress(saveAs ? "Сохранение PDF отменено." : "Печать активного листа отменена."); }
            catch (Exception error) { Log.Error("Print PDF export failed.", error); _result.Text = error.Message; _status(error.Message, true); }
            finally { if (!saveAs) await RefreshPending(); _panel.IsEnabled = true; _quickPanel.IsEnabled = true; _busy = false; UpdateAvailability(); }
        }

        private void Safe(Action action)
        {
            try { action(); }
            catch (Exception error) { Log.Error("Print PDF UI failed.", error); _status(error.Message, true); }
        }
    }
}
