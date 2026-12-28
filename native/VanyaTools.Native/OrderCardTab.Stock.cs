using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;

namespace VanyaTools.Native
{
    internal sealed partial class OrderCardTab
    {
        private readonly TextBlock _stockSummary;

        private void UpdateStockSummary()
        {
            if (_stockSummary == null) return;
            var items = _data.StockItems ?? new List<OrderCardStockItem>();
            _stockSummary.Text = items.Count == 0 ? "Изделия со склада не выбраны." :
                String.Join(" · ", items.Select(item =>
                    (String.IsNullOrEmpty(item.Model) ? "Позиция #" + item.ProductId :
                        item.Model + " / " + item.Color + " / " + item.Size) +
                    " — " + item.Quantity + " шт." + (item.Picked ? " ✓" : "")));
        }

        private static List<OrderCardStockItem> StockItemsFromServer(Dictionary<string, object> result)
        {
            var list = new List<OrderCardStockItem>();
            if (!(OrderValue(result, "stockItems") is IList rows)) return list;
            foreach (object value in rows)
            {
                if (!(value is Dictionary<string, object> row)) continue;
                list.Add(new OrderCardStockItem {
                    ProductId = Convert.ToInt32(row["productId"]), Quantity = Convert.ToInt32(row["quantity"]),
                    Model = Convert.ToString(row["model"]), Color = Convert.ToString(row["color"]),
                    Size = Convert.ToString(row["size"]), Picked = Convert.ToBoolean(row["picked"])
                });
            }
            return list;
        }

        private bool StockMatches(Dictionary<string, object> result)
        {
            var server = StockItemsFromServer(result);
            var local = _data.StockItems ?? new List<OrderCardStockItem>();
            return server.Count == local.Count && local.All(item =>
                server.Any(other => other.ProductId == item.ProductId &&
                    other.Quantity == item.Quantity && other.Picked == item.Picked));
        }

        private async Task EditStock()
        {
            if (_busy) return;
            string server = _server.Text.Trim(), key = _key.Password.Trim();
            if (server.Length == 0 || key.Length == 0)
            { _status("Укажите адрес и ключ сервера во вкладке «Настройки».", true); return; }
            try
            {
                dynamic doc = EnsureDocument(true, true);
                var reply = await OrderServerClient.StockProducts(server, key);
                if (!SameDocument((object)doc, (object)CorelApp.Get().ActiveDocument))
                    throw new InvalidOperationException("Вернитесь в исходный CDR и повторите выбор изделий.");
                var products = (reply["products"] as IList)?.Cast<object>()
                    .OfType<Dictionary<string, object>>().ToList() ?? new List<Dictionary<string, object>>();
                if (products.Count == 0)
                    throw new InvalidOperationException("Склад пуст. Создайте позиции и пополните их в клиентском просмотре.");
                var window = new Window { Title = "Изделия для заказа", Width = 620, Height = 590,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen, ResizeMode = ResizeMode.CanResize };
                var body = new DockPanel { Margin = new Thickness(12) };
                window.Content = body;
                var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                DockPanel.SetDock(bottom, Dock.Bottom); body.Children.Add(bottom);
                var cancel = Button("Отмена", (_, __) => window.DialogResult = false);
                bottom.Children.Add(cancel);
                var save = DockerTheme.Primary(Button("Сохранить состав", (_, __) => window.DialogResult = true));
                bottom.Children.Add(save);
                var top = Note("Модель / цвет / размер · свободный остаток · количество в заказе");
                DockPanel.SetDock(top, Dock.Top); body.Children.Add(top);
                var rows = new StackPanel();
                body.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = rows });
                var inputs = new List<Tuple<Dictionary<string, object>, TextBox>>();
                foreach (var product in products)
                {
                    int id = Convert.ToInt32(product["id"]);
                    var selected = (_data.StockItems ?? new List<OrderCardStockItem>()).FirstOrDefault(item => item.ProductId == id);
                    var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                    var quantity = new TextBox { Width = 64, Text = selected?.Quantity.ToString() ?? "",
                        IsEnabled = selected?.Picked != true, VerticalContentAlignment = VerticalAlignment.Center };
                    DockPanel.SetDock(quantity, Dock.Right); row.Children.Add(quantity);
                    row.Children.Add(Note(Convert.ToString(product["model"]) + " / " +
                        Convert.ToString(product["color"]) + " / " + Convert.ToString(product["size"]) +
                        " · свободно " + Convert.ToString(product["available"]) +
                        (selected?.Picked == true ? " · собрано" : "")));
                    rows.Children.Add(row);
                    inputs.Add(Tuple.Create(product, quantity));
                }
                if (window.ShowDialog() == true)
                {
                    var next = new List<OrderCardStockItem>();
                    bool invalid = false;
                    foreach (var entry in inputs)
                    {
                        string raw = entry.Item2.Text.Trim();
                        if (raw.Length == 0) continue;
                        if (!Int32.TryParse(raw, out int count) || count < 1 || count > 999999)
                        { invalid = true; break; }
                        var product = entry.Item1;
                        int id = Convert.ToInt32(product["id"]);
                        next.Add(new OrderCardStockItem { ProductId = id, Quantity = count,
                            Model = Convert.ToString(product["model"]), Color = Convert.ToString(product["color"]),
                            Size = Convert.ToString(product["size"]),
                            Picked = (_data.StockItems ?? new List<OrderCardStockItem>()).Any(item => item.ProductId == id && item.Picked) });
                    }
                    if (invalid) { MessageBox.Show("Укажите целое количество больше нуля."); return; }
                    string oldAutomatic = _data.AutoStockItemsText ?? "";
                    bool updateDescription = String.IsNullOrWhiteSpace(_items.Text) ||
                        String.Equals(_items.Text.Trim(), oldAutomatic, StringComparison.Ordinal);
                    _data.StockItems = next;
                    _data.StockDirty = true;
                    _data.AutoStockItemsText = String.Join(", ", next.Select(item =>
                        item.Model + " " + item.Color + " " + item.Size + " — " + item.Quantity + " шт."));
                    if (updateDescription) _items.Text = _data.AutoStockItemsText;
                    ReadForm();
                    UpdateStockSummary();
                    SaveData();
                    if (_data.ServerOrderId > 0)
                    {
                        var current = await OrderServerClient.Get(server, key, _data.ServerOrderId);
                        if (Convert.ToInt32(current["stockRevision"]) != _data.ServerStockRevision)
                            throw new InvalidOperationException("Состав заказа изменился на сервере. Загрузите карточку с сервера.");
                        var saved = await OrderServerClient.SaveStock(server, key, _data.ServerOrderId,
                            Convert.ToInt32(current["stockRevision"]), _data.StockItems);
                        _data.StockItems = StockItemsFromServer(saved);
                        _data.ServerStockRevision = Convert.ToInt32(saved["stockRevision"]);
                        _data.StockDirty = false;
                        UpdateStockSummary(); SaveData();
                    }
                    _status("Состав заказа сохранён.", false);
                }
            }
            catch (Exception error) { _status("Изделия со склада: " + error.Message, true); }
        }

    }

    public sealed partial class OrderCardData
    {
        public List<OrderCardStockItem> StockItems { get; set; } = new List<OrderCardStockItem>();
        public bool StockDirty { get; set; }
        public int ServerStockRevision { get; set; }
        public string AutoStockItemsText { get; set; }
    }

    public sealed class OrderCardStockItem
    {
        public int ProductId { get; set; }
        public int Quantity { get; set; }
        public string Model { get; set; }
        public string Color { get; set; }
        public string Size { get; set; }
        public bool Picked { get; set; }
    }
}
