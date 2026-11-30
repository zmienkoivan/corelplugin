using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace VanyaTools.Native
{
    // Corel owns the native message loop. Route this window's keyboard messages
    // through WPF before Corel can treat them as document/tool accelerators.
    // The hook belongs only to the current UI thread and this exact window.
    internal sealed class LoftEditorKeyboard : IDisposable
    {
        private readonly Window _window;
        private readonly HookProc _callback;
        private IntPtr _handle, _hook;
        public LoftEditorKeyboard(Window window)
        {
            _window = window; _callback = OnMessage;
            window.SourceInitialized += SourceInitialized;
            window.Closed += Closed;
        }
        private void SourceInitialized(object sender, EventArgs e)
        {
            if (_hook != IntPtr.Zero) return;
            _handle = new WindowInteropHelper(_window).Handle;
            _hook = SetWindowsHookEx(3 /* WH_GETMESSAGE */, _callback, IntPtr.Zero, GetCurrentThreadId());
            if (_hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось включить ввод в редакторе перегородки.");
        }
        private IntPtr OnMessage(int code, IntPtr remove, IntPtr pointer)
        {
            if (code >= 0 && remove == new IntPtr(1) && pointer != IntPtr.Zero && _handle != IntPtr.Zero)
            {
                var message = (MSG)Marshal.PtrToStructure(pointer, typeof(MSG));
                if (message.message >= 0x100 && message.message <= 0x109 &&
                    (message.hwnd == _handle || IsChild(_handle, message.hwnd)))
                {
                    // Replace only the native message number; keep Win32's MSG
                    // private fields untouched. The host must not process it twice.
                    Marshal.WriteInt32(pointer, IntPtr.Size, 0 /* WM_NULL */);
                    try
                    {
                        if (!ComponentDispatcher.RaiseThreadMessage(ref message))
                        { TranslateMessage(ref message); DispatchMessage(ref message); }
                    }
                    catch (Exception error) { Log.Error("Loft editor keyboard routing failed.", error); }
                }
            }
            return CallNextHookEx(_hook, code, remove, pointer);
        }
        private void Closed(object sender, EventArgs e) { Dispose(); }
        public void Dispose()
        {
            _window.SourceInitialized -= SourceInitialized; _window.Closed -= Closed;
            var hook = _hook; _hook = _handle = IntPtr.Zero;
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        }
        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int kind, HookProc callback, IntPtr module, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG message);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DispatchMessage(ref MSG message);
    }
}
