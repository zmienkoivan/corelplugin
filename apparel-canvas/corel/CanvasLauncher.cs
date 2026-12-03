using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using VanyaTools.Native;

namespace Vanya.Apparel
{
    public sealed class CanvasLauncher : UserControl
    {
        private static Process editor;
        private static readonly SemaphoreSlim sending = new SemaphoreSlim(1, 1);
        public CanvasLauncher() : this(null) { }
        public CanvasLauncher(object app)
        {
            CorelApp.SetHost(app);
            var launch = new Button { Content = "Открыть холст лекал", Margin = new Thickness(8),
                Padding = new Thickness(10, 6, 10, 6), VerticalAlignment = VerticalAlignment.Top };
            launch.Click += OpenEditor;
            var send = new Button { Content = "Передать выделение на холст", Margin = new Thickness(8, 0, 8, 8),
                Padding = new Thickness(10, 6, 10, 6) };
            send.Click += SendSelection;
            var actions = new StackPanel();
            actions.Children.Add(launch);
            actions.Children.Add(send);
            Content = actions;
        }

        private void OpenEditor(object sender, RoutedEventArgs args)
        {
            try { OpenOrActivate(); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Холст лекал"); }
        }

        private async void SendSelection(object sender, RoutedEventArgs args)
        {
            if (!sending.Wait(0)) return;
            var button = (Button)sender;
            string path = null;
            button.IsEnabled = false;
            try
            {
                // Run Corel COM calls on the owning STA before activating the editor.
                double widthMm;
                path = CanvasSelection.Capture(out widthMm);
                var bytes = File.ReadAllBytes(path);
                if (bytes.Length == 0 || bytes.Length > 32*1024*1024)
                    throw new InvalidOperationException("Выделение слишком велико. Выберите меньший фрагмент.");
                var receiver = OpenOrActivate();
                await Task.Run(delegate {
                    var stream = receiver.StandardInput.BaseStream;
                    var header = BitConverter.GetBytes(bytes.Length);
                    stream.Write(header, 0, header.Length);
                    var width = BitConverter.GetBytes(widthMm);
                    stream.Write(width, 0, width.Length);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush();
                });
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Передача выделения из CorelDRAW"); }
            finally
            {
                if (path != null) try { File.Delete(path); } catch (IOException) { }
                button.IsEnabled = true;
                sending.Release();
            }
        }

        private Process OpenOrActivate()
        {
                if (editor != null && !editor.HasExited)
                {
                    // MainWindowHandle ignores owned windows, so locate the editor by PID.
                    EnumWindows(delegate(IntPtr window, IntPtr unused) {
                        uint pid;
                        GetWindowThreadProcessId(window, out pid);
                        if (pid != editor.Id || !IsWindowVisible(window)) return true;
                        if (IsIconic(window)) ShowWindow(window, 9);
                        SetForegroundWindow(window);
                        return false;
                    }, IntPtr.Zero);
                    return editor;
                }
                if (editor != null) editor.Dispose();
                var location = Path.GetDirectoryName(typeof(CanvasLauncher).Assembly.Location);
                var executable = Path.Combine(location, "window", "ApparelCanvas.exe");
                var source = PresentationSource.FromVisual(this) as HwndSource;
                var owner = source == null ? IntPtr.Zero : GetAncestor(source.Handle, 3);
                if (owner == IntPtr.Zero) owner = Process.GetCurrentProcess().MainWindowHandle;
                if (owner == IntPtr.Zero) throw new InvalidOperationException("Не найдено окно CorelDRAW.");
                editor = Process.Start(new ProcessStartInfo(executable, owner.ToInt64().ToString(CultureInfo.InvariantCulture) + " --selection-stdin") {
                    WorkingDirectory = Path.GetDirectoryName(executable), UseShellExecute = false, RedirectStandardInput = true });
                return editor;
        }
        private delegate bool WindowVisitor(IntPtr hwnd, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumWindows(WindowVisitor visitor, IntPtr data);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flag);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    }
}
