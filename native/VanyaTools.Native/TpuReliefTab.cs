using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VanyaTools.Native
{
    // The local patch editor does not require an AI job, token or generated sheet.
    internal sealed class TpuReliefTab : UserControl
    {
        private readonly Image _preview = new Image { Stretch = Stretch.Uniform, Cursor = Cursors.Cross };
        private readonly TextBox _width = new TextBox { Text = "50", MaxLength = 8, MinWidth = 60 };
        private readonly TextBlock _info = Label("Выберите нашивку из CorelDRAW или откройте файл с прозрачным фоном.");
        private readonly TextBlock _field = Label("Цвет поля определяется автоматически.");
        private readonly Button _open;
        private readonly Action<string, bool> _status;
        private BitmapSource _image;
        private Color? _sample;

        internal TpuReliefTab(Func<string> capture, Action<string, bool> status)
        {
            _status = status;
            var panel = new StackPanel { Margin = new Thickness(9) };
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            panel.Children.Add(new TextBlock { Text = "Нашивки и мини-шевроны", TextWrapping = TextWrapping.Wrap, FontSize = 15, FontWeight = FontWeights.SemiBold });
            panel.Children.Add(Label("WHITE  →  цвет  →  CLEAR     /     Без зеркала"));
            panel.Children.Add(ActionButton("Из выделения CorelDRAW", () => LoadArtwork(EmbroideryImages.Load(capture()))));
            panel.Children.Add(ActionButton("Открыть рисунок…", () =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Рисунок|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff" };
                if (dialog.ShowDialog() == true) LoadArtwork(EmbroideryImages.Load(dialog.FileName));
            }));
            panel.Children.Add(ActionButton("Пробный шеврон «Урал»", () => { _width.Text = "50"; LoadArtwork(TpuReliefSample.Create()); }));
            panel.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(54,61,72)),
                Height = 190, Padding = new Thickness(8), Margin = new Thickness(0,7,0,4), Child = _preview });
            panel.Children.Add(Label("Ширина нашивки, мм"));
            panel.Children.Add(_width);
            panel.Children.Add(_info);
            panel.Children.Add(_field);
            panel.Children.Add(Label("Щёлкните по фоновому цвету внутри шеврона. Кант и рисунок другого цвета будут выше поля."));
            panel.Children.Add(ActionButton("Автовыбор поля", () => { _sample = null; Refresh(); }));
            _open = DockerTheme.Primary(ActionButton("Настроить рельеф и PDF…", () =>
            {
                var source = TpuReliefArtwork.Prepare(_image, WidthMm(), 5000);
                if (_sample.HasValue) source.FieldColor = _sample.Value;
                var window = new TpuReliefWindow(source);
                var owner = Window.GetWindow(this);
                if (owner != null) window.Owner = owner;
                window.Show();
            }));
            panel.Children.Add(_open);
            _open.IsEnabled = false;
            _width.TextChanged += (_, __) => Refresh();
            _preview.MouseLeftButtonDown += (_, e) =>
            {
                if (_image == null || _preview.ActualWidth <= 0 || _preview.ActualHeight <= 0) return;
                Point at = e.GetPosition(_preview);
                int x = (int)(at.X / _preview.ActualWidth * _image.PixelWidth);
                int y = (int)(at.Y / _preview.ActualHeight * _image.PixelHeight);
                if (x < 0 || y < 0 || x >= _image.PixelWidth || y >= _image.PixelHeight) return;
                byte[] bgra = new byte[4];
                _image.CopyPixels(new Int32Rect(x,y,1,1),bgra,4,0);
                if (bgra[3] < 128) { _status?.Invoke("Выберите цвет внутри нашивки.",true); return; }
                _sample = Color.FromRgb(bgra[2],bgra[1],bgra[0]);
                Refresh();
            };
        }

        private static TextBlock Label(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(1,5,1,4) };

        private Button ActionButton(string title, Action run)
        {
            var button = new Button { Content = title, MinHeight = 29, Margin = new Thickness(0,3,0,3) };
            button.Click += (_, __) =>
            {
                try { run(); }
                catch (Exception error) { _status?.Invoke(error.GetBaseException().Message, true); }
            };
            return button;
        }

        private double WidthMm()
        {
            if (!Double.TryParse(_width.Text.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double width)
                || !(width >= 1 && width <= 5000) || _image.PixelHeight * width / _image.PixelWidth > 5000)
                throw new ArgumentException("Введите ширину от 1 мм. Обе стороны должны быть не более 5000 мм.");
            return width;
        }

        internal void LoadArtwork(BitmapSource image)
        {
            // Size is always the outside of the patch, excluding empty margins.
            if (image.Format != PixelFormats.Bgra32) image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            int w = image.PixelWidth, h = image.PixelHeight, left = w, top = h, right = -1, bottom = -1;
            var row = new byte[w * 4];
            for (int y = 0; y < h; y++)
            {
                image.CopyPixels(new Int32Rect(0,y,w,1),row,w*4,0);
                for (int x = 0; x < w; x++)
                {
                    if (row[x*4+3] == 0) continue;
                    left = Math.Min(x,left); right = Math.Max(x,right); top = Math.Min(y,top); bottom = y;
                }
            }
            if (right <= left || bottom <= top) throw new InvalidDataException("Проверьте размер и прозрачность нашивки.");
            if ((long)(right-left+1)*(bottom-top+1) > 16000000) throw new InvalidDataException("Используйте рисунок до 16 Мп.");
            _image = new CroppedBitmap(image,new Int32Rect(left,top,right-left+1,bottom-top+1));
            _image.Freeze();
            _preview.Source = _image;
            _sample = null;
            Refresh();
        }

        private void Refresh()
        {
            if (_image == null) return;
            _field.Text = _sample.HasValue ? $"Цвет поля   #{_sample.Value.R:X2}{_sample.Value.G:X2}{_sample.Value.B:X2}" : "Цвет поля определяется автоматически.";
            try
            {
                double width = WidthMm();
                _info.Text = $"{width:0.##} × {width * _image.PixelHeight / _image.PixelWidth:0.##} мм   ·   {_image.PixelWidth * 25.4 / width:0} ppi";
                _open.IsEnabled = true;
            }
            catch (ArgumentException error) { _info.Text = error.Message; _open.IsEnabled = false; }
        }
    }
}
