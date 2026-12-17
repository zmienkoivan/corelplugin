using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace VanyaTools.Native
{
    internal static class RestorationPrompts
    {
        internal static readonly string[] Titles = {
            "Точное восстановление", "Фото одежды · один принт", "Надписи и коды",
            "Логотип и эмблема", "Потёртый принт", "DTF · мелкие детали",
            "Сублимация", "Шелкография · плашки", "Вышивка · эскиз", "Моё уточнение"
        };
        private static readonly string[] Texts = {
            "Точно повтори рисунок. Сохрани просветы, толщину штрихов и исходные цвета. Убери артефакты сжатия.",
            "Извлеки только один принт в центре выделенной области одежды. Покажи его ровно спереди. Убери перспективу, складки, освещение, фактуру ткани и швы. Исключи соседние вещи, нашивки и бирки.",
            "Прочитай все строки с фото и воспроизведи начертание каждой буквы как часть рисунка. Сверь результат с фото посимвольно. Сохрани кириллицу, латиницу в кодах, точки, дефисы, тире, регистр, пропорции букв, надписи по дуге, выравнивание столбцов и порядок строк. Не исправляй написание и не заменяй шрифт.",
            "Восстанови только выделенную эмблему. Сохрани форму, симметрию, все перекрытия, зазоры и границы цветов. Не добавляй подписи, обводки или тени.",
            "Сохрани характерные потёртости, вырезы и пробелы в краске. Удали фактуру ткани вне краски. Не добавляй случайных царапин и не закрывай отверстия букв.",
            "Сохрани тонкие штрихи и внутренние отверстия. Исключи цветные ореолы, свечение и тени вокруг контура. Оставь белую краску внутри рисунка.",
            "Сохрани плавные переходы цвета, оттенки и точные пропорции. Не обрезай детали по краям, не добавляй резкость или новую фактуру.",
            "Сохрани видимые плашечные цвета с чёткими границами без бликов ткани, новых оттенков и градиентов. Сохрани исходные просветы.",
            "Подготовь плоский эскиз для оцифровки вышивки. Сохрани контуры, просветы и исходные цвета, не имитируй фактуру нитей, объём или светотень."
        };
        private static string PathName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VanyaTools", "print-restoration-notes.txt");

        // Notes are inserted explicitly. Opening the wizard must never submit a previous customer's text.
        internal static FrameworkElement Picker(TextBox destination)
        {
            var panel = new StackPanel();
            var list = new ComboBox { ItemsSource = Titles, SelectedIndex = 0, MinHeight = 26, FontSize = 11 };
            var actions = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
            var add = new Button { Content = "Добавить", MinHeight = 26, FontSize = 11 };
            var save = new Button { Content = "Запомнить", MinHeight = 26, FontSize = 11,
                ToolTip = "Сохранить содержимое поля на этом ПК как «Моё уточнение»" };
            var status = new TextBlock { FontSize = 10, TextWrapping = TextWrapping.Wrap };
            add.Click += (_, __) => {
                try
                {
                    int i = list.SelectedIndex;
                    if (i < 0) return;
                    string note = i < Texts.Length ? Texts[i] : File.Exists(PathName) ? File.ReadAllText(PathName) : "";
                    if (String.IsNullOrWhiteSpace(note)) { status.Text = "Сначала запомните своё уточнение."; return; }
                    if (destination.Text.Contains(note)) { status.Text = "Уже добавлено."; return; }
                    string next = (destination.Text.TrimEnd() + Environment.NewLine + note).Trim();
                    if (destination.MaxLength > 0 && next.Length > destination.MaxLength)
                    { status.Text = "Сократите текст перед добавлением."; return; }
                    destination.Text = next;
                    destination.CaretIndex = next.Length;
                    destination.ScrollToEnd();
                    status.Text = "";
                }
                catch (Exception ex) { status.Text = ex.Message; }
            };
            save.Click += (_, __) => {
                try
                {
                    if (String.IsNullOrWhiteSpace(destination.Text)) { status.Text = "Пустое поле. Сохранённый текст оставлен."; return; }
                    Directory.CreateDirectory(Path.GetDirectoryName(PathName));
                    File.WriteAllText(PathName, destination.Text.Trim());
                    list.SelectedIndex = Titles.Length - 1;
                    status.Text = "Сохранено на этом ПК.";
                }
                catch (Exception ex) { status.Text = ex.Message; }
            };
            actions.Children.Add(add); actions.Children.Add(save);
            panel.Children.Add(list); panel.Children.Add(actions); panel.Children.Add(status);
            return panel;
        }
    }
}
