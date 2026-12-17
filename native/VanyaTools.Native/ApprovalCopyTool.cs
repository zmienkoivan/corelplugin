using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace VanyaTools.Native
{
    internal sealed class ApprovalCopyTool
    {
        private const string DefaultCaption =
            "ПОЖАЛУЙСТА ПРОВЕРЬТЕ ВИЗУАЛИЗАЦИЮ.\n" +
            "ОБРАТИТЕ ВНИМАНИЕ НА РАЗМЕР И ПОЛОЖЕНИЕ ИЗОБРАЖЕНИЯ.\n" +
            "НА ЦВЕТ ИЗДЕЛИЯ, СТОРОНУ ПЕЧАТИ И ЕГО ТИП.\n" +
            "ОТСУТСТВИЕ ПРЕТЕНЗИЙ И КОРРЕКТИРОВОК К ИЗОБРАЖЕНИЮ " +
            "ПОДТВЕРЖДАЕТ СОГЛАСИЕ С МАКЕТОМ И ЗАПУСК В РАБОТУ.";

        private readonly Action<string, bool> _status;
        private readonly TextBox _caption;
        private readonly string _settingsPath;
        private string _savedCaption = DefaultCaption;
        private bool _busy;

        internal FrameworkElement SettingsView { get; }
        internal CheckBox IncludeCaption { get; } = new CheckBox
        {
            Content = "Добавлять подпись согласования", IsChecked = true, FontSize = 11,
            Margin = new Thickness(1, 2, 0, 5),
            ToolTip = "Красный текст под картинкой. Меняется в разделе «Настройки → Подпись согласования». Диагональные полосы «Ель Мерч» остаются всегда."
        };

        private static string SettingsPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VanyaTools", "approval-copy.json");

        internal ApprovalCopyTool(Action<string, bool> status, string settingsPath = null)
        {
            _status = status;
            _settingsPath = settingsPath ?? SettingsPath;
            var panel = new StackPanel { Margin = new Thickness(4, 9, 4, 5) };
            _caption = new TextBox { Text = DefaultCaption, AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap, MinHeight = 120,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Margin = new Thickness(0, 0, 0, 4) };
            panel.Children.Add(_caption);
            var save = new Button { Content = "Сохранить подпись", MinHeight = 29 };
            save.Click += (_, __) =>
            {
                try { SaveSettings(true); }
                catch (Exception error) { _status("Подпись: " + error.Message, true); }
            };
            panel.Children.Add(save);
            SettingsView = DockerSettings.Section("Подпись согласования", panel);
            LoadSettings();
            IncludeCaption.Click += (_, __) =>
            {
                try { WriteSettings(_savedCaption); }
                catch (Exception error) { _status("Не удалось запомнить выбор подписи. " + error.Message, true); }
            };
        }

        internal async void CopySelection()
        {
            if (_busy) return;
            _busy = true;
            _status("Подготовка визуализации для буфера…", false);
            await Dispatcher.Yield(DispatcherPriority.Background);
            string path = null;
            try
            {
                string caption = CaptionForCopy();
                path = AiSelectionCapture.Capture(5000, 16000000, true, false);
                BitmapSource image;
                using (var stream = File.OpenRead(path))
                {
                    var loaded = new BitmapImage();
                    loaded.BeginInit();
                    loaded.CacheOption = BitmapCacheOption.OnLoad;
                    loaded.StreamSource = stream;
                    loaded.EndInit();
                    loaded.Freeze();
                    image = loaded;
                }
                BitmapSource finished = ApprovalImage.Render(image, caption);
                for (int attempt = 0; ; attempt++)
                {
                    try { Clipboard.SetImage(finished); break; }
                    catch (ExternalException) when (attempt < 2) { Thread.Sleep(80); }
                }
                _status("Визуализация " + finished.PixelWidth + " × " + finished.PixelHeight +
                    " px с водяным знаком" + (caption == null ? "" : " и подписью") +
                    " скопирована. Вставьте её через Ctrl+V.", false);
            }
            catch (Exception error)
            {
                Log.Error("Approval image copy failed", error);
                _status("Копирование визуализации: " + error.Message, true);
            }
            finally
            {
                if (path != null) try { File.Delete(path); } catch { }
                _busy = false;
            }
        }

        internal string CaptionForCopy()
        {
            if (IncludeCaption.IsChecked != true) return null;
            SaveSettings(false);
            return _savedCaption;
        }

        private void SaveSettings(bool report)
        {
            string caption = _caption.Text.Trim();
            if (caption.Length == 0)
                throw new InvalidOperationException("Введите подпись в настройках или снимите галочку «Добавлять подпись согласования».");
            if (report || caption != _savedCaption) WriteSettings(caption);
            if (report) _status("Подпись согласования сохранена.", false);
        }

        private void WriteSettings(string caption)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath));
            string json = new JavaScriptSerializer().Serialize(new { caption, includeCaption = IncludeCaption.IsChecked == true });
            File.WriteAllText(_settingsPath, json, Encoding.UTF8);
            _savedCaption = caption;
        }

        private void LoadSettings()
        {
            try
            {
                if (!File.Exists(_settingsPath)) return;
                var settings = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(
                    File.ReadAllText(_settingsPath, Encoding.UTF8));
                if (settings == null) return;
                if (settings.TryGetValue("caption", out var value) && value is string caption &&
                    !String.IsNullOrWhiteSpace(caption)) _caption.Text = _savedCaption = caption;
                if (settings.TryGetValue("includeCaption", out var enabled) && enabled is bool include)
                    IncludeCaption.IsChecked = include;
            }
            catch (Exception error) { Log.Error("Could not load approval caption", error); }
        }
    }
}
