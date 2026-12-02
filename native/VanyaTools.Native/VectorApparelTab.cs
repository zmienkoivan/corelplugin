using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace VanyaTools.Native
{
    internal sealed class VectorApparelTab : UserControl
    {
        private readonly Action<string, bool> _status;
        private readonly TextBlock _message;

        internal VectorApparelTab(Action<string, bool> status)
        {
            _status = status;
            var panel = new StackPanel { Margin = new Thickness(8) };
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            panel.Children.Add(new TextBlock { Text = "Векторный принт по лекалам", FontSize = 14,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
            panel.Children.Add(Note("Загрузите DSN с сохранёнными контурами размеров, выберите рисунок и создайте комплект SVG. Программа работает локально; отдельный Python устанавливать не нужно."));
            panel.Children.Add(Note("Создаётся только фон: цветовые поля и линии. Надписи, номера, флаги и логотипы добавляйте в CorelDRAW после подготовки комплекта."));
            panel.Children.Add(Note("Для размерного ряда используются реальные контуры каждого размера. Поддерживаемая модель определяется по структуре лекал; незнакомая конструкция требует профиля соответствий."));
            var launch = DockerTheme.Primary(new Button { Content = "Открыть векторный инструмент", Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 10, 0, 6) });
            launch.Click += (_, __) => Launch(); panel.Children.Add(launch);
            panel.Children.Add(Note("1. Выберите DSN и папку результата.\n2. Проверьте модель, размеры и способ построения.\n3. Создайте комплект и посмотрите контроль стыков.\n4. Откройте готовый SVG в CorelDRAW и проверьте масштаб 1:1 перед печатью."));
            var open = new Button { Content = "Открыть готовый SVG в CorelDRAW", Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 6, 0, 6) };
            open.Click += (_, __) => OpenSvg(); panel.Children.Add(open);
            _message = Note(""); panel.Children.Add(_message);
        }

        private void Launch()
        {
            try
            {
                var info = VectorApparelLaunch.CreateStartInfo(Path.GetDirectoryName(typeof(VectorApparelTab).Assembly.Location));
                using (Process process = Process.Start(info))
                    if (process == null) throw new InvalidOperationException("Не удалось открыть векторный инструмент.");
                Report("Инструмент открыт. Выберите лекала и папку для нового комплекта.", false);
            }
            catch (Exception error) { Report(error.GetBaseException().Message, true); }
        }

        private void OpenSvg()
        {
            try
            {
                var dialog = new OpenFileDialog { Title = "Открыть готовую векторную развёртку", Filter = "Векторная развёртка SVG|*.svg", CheckFileExists = true };
                if (dialog.ShowDialog() != true) return;
                AcrylicTrayOutput.OpenInCorel(VectorApparelLaunch.SvgPath(dialog.FileName));
                Report("SVG открыт отдельным документом. Проверьте миллиметры, слои и стыки перед печатью.", false);
            }
            catch (Exception error) { Report(error.GetBaseException().Message, true); }
        }

        private void Report(string message, bool error) { _message.Text = message; _status?.Invoke(message, error); }
        private static TextBlock Note(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 3, 0, 6) };
    }
}
