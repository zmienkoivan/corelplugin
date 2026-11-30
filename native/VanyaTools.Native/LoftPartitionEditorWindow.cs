using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace VanyaTools.Native
{
    internal sealed class LoftPartitionLauncher : UserControl
    {
        private readonly Action<string, bool> _status;
        private LoftPartitionTab _editor;
        private LoftPartitionEditorWindow _window;
        private LoftPartitionTab _sampleEditor;
        private LoftPartitionEditorWindow _sampleWindow;
        public LoftPartitionLauncher(Action<string, bool> status)
        {
            _status = status;
            var button = DockerTheme.Primary(new Button { Content = "Открыть редактор перегородки", FontSize = 12,
                Padding = new Thickness(10), Margin = new Thickness(6), VerticalAlignment = VerticalAlignment.Top });
            button.Click += (_, __) => OpenEditor();
            var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Top }; panel.Children.Add(button);
            var sample = new Button { Content = "Мини-макет 500 × 500 · картон 1,5 мм", FontSize = 12, Padding = new Thickness(8), Margin = new Thickness(6) };
            sample.Click += (_, __) => OpenSample();
            panel.Children.Add(sample); Content = panel;
        }
        private void OpenSample()
        {
            try
            {
                if (_sampleWindow != null && _sampleWindow.IsVisible)
                { _sampleWindow.WindowState = WindowState.Maximized; _sampleWindow.Activate(); return; }
                if (_sampleEditor == null)
                {
                    _sampleEditor = new LoftPartitionTab((message, error) =>
                    { _status?.Invoke(message, error); _sampleWindow?.SetStatus(message, error); });
                    _sampleEditor.ApplyOptions(LoftPartitionPresets.CardboardSample());
                }
                var window = new LoftPartitionEditorWindow(_sampleEditor) { Title = "Мини-макет · картон 1,5 мм" }; _sampleWindow = window;
                window.Closed += (_, __) => { if (ReferenceEquals(_sampleWindow, window)) _sampleWindow = null; };
                window.Show(); window.Activate();
            }
            catch (Exception error) { _status?.Invoke("Мини-макет: " + error.GetBaseException().Message, true); }
        }
        private void OpenEditor()
        {
            try
            {
                if (_window != null && _window.IsVisible)
                { _window.WindowState = WindowState.Maximized; _window.Activate(); return; }
                if (_editor == null) _editor = new LoftPartitionTab((message, error) =>
                { _status?.Invoke(message, error); _window?.SetStatus(message, error); });
                var window = new LoftPartitionEditorWindow(_editor); _window = window;
                window.Closed += (_, __) => { if (ReferenceEquals(_window, window)) _window = null; };
                window.Show(); window.Activate();
            }
            catch (Exception error) { _status?.Invoke("Редактор перегородки: " + error.GetBaseException().Message, true); }
        }
    }
    internal static class LoftPartitionPresets
    {
        public static LoftPartitionOptions CardboardSample()
        {
            return new LoftPartitionOptions { Width = 500, Height = 500, SheetThickness = 1.5,
                DoorEnabled = false, TotalColumns = 2, LeftColumns = 2, Rows = 2,
                PerimeterWallFacing = true, LeftWallFacing = false, BendRadius = .1, KFactor = .5,
                NestSheetWidth = 1000, NestSheetHeight = 700 };
        }
    }
    internal sealed class LoftPartitionEditorWindow : Window
    {
        private readonly Border _sidebar, _previewHost;
        private readonly TextBlock _status;
        private readonly LoftEditorKeyboard _keyboard;
        public LoftPartitionEditorWindow(LoftPartitionTab editor)
        {
            Title = "Лофт-перегородка · " + typeof(LoftPartitionEditorWindow).Assembly.GetName().Version.ToString(3);
            Width = 1400; Height = 900; MinWidth = 1000; MinHeight = 650;
            WindowState = WindowState.Maximized; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            _keyboard = new LoftEditorKeyboard(this);
            var root = new Grid { Margin = new Thickness(12) }; Content = root;
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360), MinWidth = 310, MaxWidth = 520 });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _sidebar = new Border { Child = editor, Padding = new Thickness(5), CornerRadius = new CornerRadius(5) };
            DockerTheme.UseTheme(_sidebar, Border.BackgroundProperty, DockerTheme.SurfaceBackground);
            root.Children.Add(_sidebar);
            var splitter = new GridSplitter { Width = 6, HorizontalAlignment = HorizontalAlignment.Center,
                ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
            DockerTheme.UseTheme(splitter, Control.BackgroundProperty, DockerTheme.BorderBrush);
            Grid.SetColumn(splitter, 1); root.Children.Add(splitter);
            _previewHost = new Border { Child = editor.DetachPreview(), Background = Brushes.White,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5) };
            DockerTheme.UseTheme(_previewHost, Border.BorderBrushProperty, DockerTheme.BorderBrush);
            Grid.SetColumn(_previewHost, 2); root.Children.Add(_previewHost);
            _status = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 7, 0, 0) };
            Grid.SetRow(_status, 1); Grid.SetColumnSpan(_status, 3); root.Children.Add(_status);
            DockerTheme.Apply(this);
            // Preserve every entered parameter when the window is closed and reopened.
            Closed += (_, __) => { _sidebar.Child = null; _previewHost.Child = null; };
        }
        internal void SetStatus(string message, bool error)
        {
            _status.Text = message;
            DockerTheme.UseTheme(_status, TextBlock.ForegroundProperty, error ? DockerTheme.ErrorTextBrush : DockerTheme.MutedTextBrush);
        }
    }
}
