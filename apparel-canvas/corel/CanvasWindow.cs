using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace Vanya.Apparel
{
    internal static class CanvasWindow
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                var html = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "index.html");
                if (!File.Exists(html)) throw new FileNotFoundException("Не найден файл редактора", html);
                var app = new Application();
                var web = new WebView2();
                var paste = new Button { Content = "Вставить изображение из буфера", IsEnabled = false,
                    Margin = new Thickness(5, 3, 5, 3), Padding = new Thickness(8, 3, 8, 3),
                    HorizontalAlignment = HorizontalAlignment.Left };
                var panel = new DockPanel();
                DockPanel.SetDock(paste, Dock.Top);
                panel.Children.Add(paste);
                panel.Children.Add(web);
                var window = new Window {
                    Title = "Холст лекал", Content = panel, Width = 1240, Height = 820,
                    MinWidth = 680, MinHeight = 440, WindowStartupLocation = WindowStartupLocation.CenterScreen
                };
                long owner;
                if (args.Length >= 1 && long.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out owner) && owner != 0)
                {
                    new WindowInteropHelper(window).Owner = new IntPtr(owner);
                    window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                }
                bool closed = false;
                window.Closed += delegate { closed = true; web.Dispose(); };
                window.Loaded += async delegate {
                    try
                    {
                        var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VanyaTools", "ApparelCanvas", "WebView2");
                        var environment = await CoreWebView2Environment.CreateAsync(null, profile);
                        if (closed) return;
                        await web.EnsureCoreWebView2Async(environment);
                        if (closed) return;
                        var page = new Uri(html);
                        await web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
                            "window.chrome.webview.addEventListener('message',async e=>{try{" +
                            "if(typeof window.SeamCanvasImport!=='function')throw Error('Сначала загрузите шаблон лекал, затем снова передайте выделение из CorelDRAW.');" +
                            "const picked=e.data.startsWith('selection:'), split=picked?e.data.indexOf(':',10):-1;" +
                            "const mm=picked?Number(e.data.slice(10,split)):0;" +
                            "await window.SeamCanvasImport(picked?e.data.slice(split+1):e.data,picked?'Выделение CorelDRAW':'Из буфера CorelDRAW',undefined,mm>0?mm:undefined);" +
                            "}catch(err){alert(err.message)}});");
                        if (closed) return;
                        bool listening = false;
                        web.CoreWebView2.NavigationCompleted += delegate(object sender, CoreWebView2NavigationCompletedEventArgs e) {
                            paste.IsEnabled = e.IsSuccess;
                            if (e.IsSuccess && !listening && args.Length == 2 && args[1] == "--selection-stdin")
                            {
                                listening = true;
                                ReceiveSelections(window, web);
                            }
                        };
                        paste.Click += delegate {
                            try
                            {
                                var image = Clipboard.GetImage();
                                if (image == null)
                                {
                                    MessageBox.Show(window, "Скопируйте растр в CorelDRAW или загрузите PNG через кнопку редактора.", window.Title);
                                    return;
                                }
                                var encoder = new PngBitmapEncoder();
                                encoder.Frames.Add(BitmapFrame.Create(image));
                                using (var buffer = new MemoryStream())
                                {
                                    encoder.Save(buffer);
                                    web.CoreWebView2.PostWebMessageAsString("data:image/png;base64," + Convert.ToBase64String(buffer.ToArray()));
                                }
                            }
                            catch (Exception ex) { MessageBox.Show(window, ex.Message, window.Title); }
                        };
                        web.CoreWebView2.NavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs e) {
                            Uri request;
                            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out request)) { e.Cancel = true; return; }
                            // Blob URLs are used for locally generated file downloads.
                            if (request.Scheme != "blob" && !request.Equals(page)) e.Cancel = true;
                        };
                        web.CoreWebView2.NewWindowRequested += delegate(object sender, CoreWebView2NewWindowRequestedEventArgs e) { e.Handled = true; };
                        web.CoreWebView2.DownloadStarting += delegate(object sender, CoreWebView2DownloadStartingEventArgs e) {
                            e.Handled = true;
                            var pending = e.GetDeferral();
                            window.Dispatcher.BeginInvoke(new Action(delegate {
                                try
                                {
                                    var save = new SaveFileDialog { FileName = Path.GetFileName(e.ResultFilePath), AddExtension = false, OverwritePrompt = true };
                                    if (!closed && save.ShowDialog(window) == true) e.ResultFilePath = save.FileName;
                                    else e.Cancel = true;
                                }
                                catch { e.Cancel = true; }
                                finally { pending.Complete(); }
                            }));
                        };
                        web.Source = page;
                    }
                    catch (Exception ex)
                    {
                        if (closed) return;
                        MessageBox.Show(window, "Не удалось открыть холст в Microsoft Edge WebView2.\n" + ex.Message, window.Title);
                        window.Close();
                    }
                };
                return app.Run(window);
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Холст лекал"); return 1; }
        }

        private static async void ReceiveSelections(Window window, WebView2 web)
        {
            try
            {
                using (var reader = new BinaryReader(Console.OpenStandardInput()))
                {
                    while (true)
                    {
                        // Redirected anonymous pipes can block on synchronous reads.
                        // Keep the entire length-prefixed read off the UI dispatcher.
                        var data = await Task.Run(delegate {
                            var header = reader.ReadBytes(4);
                            if (header.Length == 0) return null;
                            if (header.Length != 4) throw new EndOfStreamException();
                            int length = BitConverter.ToInt32(header, 0);
                            if (length <= 0 || length > 32*1024*1024) throw new InvalidDataException("Недопустимый размер растра из CorelDRAW.");
                            double widthMm = reader.ReadDouble();
                            var png = reader.ReadBytes(length);
                            if (png.Length != length) throw new EndOfStreamException();
                            return "selection:" + widthMm.ToString("R", CultureInfo.InvariantCulture) + ":data:image/png;base64," + Convert.ToBase64String(png);
                        });
                        if (data == null || !window.IsLoaded) return;
                        web.CoreWebView2.PostWebMessageAsString(data);
                    }
                }
            }
            catch (Exception ex)
            {
                if (window.IsLoaded) MessageBox.Show(window, "Передача из CorelDRAW прервана. Сохраните проект и откройте холст заново.\n" + ex.Message, window.Title);
            }
        }
    }
}
