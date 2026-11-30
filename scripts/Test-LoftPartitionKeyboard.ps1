[CmdletBinding()]
param([string]$AssemblyPath='')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase,System.Xaml
$repo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if(-not $AssemblyPath){$AssemblyPath=Join-Path $repo 'native\VanyaTools.Native\bin\x64\Release\net48\VanyaTools.Native.dll'}
$assembly=[Reflection.Assembly]::LoadFrom($AssemblyPath)
$references=@([Windows.Window].Assembly.Location,[Windows.Media.Brushes].Assembly.Location,[Windows.Point].Assembly.Location,[System.Xaml.XamlReader].Assembly.Location,[System.Linq.Enumerable].Assembly.Location)
Add-Type -ReferencedAssemblies $references -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
public static class LoftNativeKeyboardChecks {
 static int checks, swallowed;
 static readonly BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
 static void Check(bool value,string message) { if(!value)throw new Exception(message); checks++; }
 static void Pump(int milliseconds) {
  var timer=Stopwatch.StartNew(); MSG message;
  do {
   while(PeekMessage(out message,IntPtr.Zero,0,0,1)) {
    // Reproduce a native host accelerator loop: it consumes every keyboard
    // message except the letter f before WPF's window procedure receives it.
    if(message.message>=0x100 && message.message<=0x109 && !(message.message==0x102 && message.wParam.ToInt32()=='f')) { swallowed++;continue; }
    TranslateMessage(ref message);DispatchMessage(ref message);
   }
   Thread.Sleep(1);
  }while(timer.ElapsedMilliseconds<milliseconds);
 }
 static IntPtr Show(Window window,TextBox field) {
  window.WindowState=WindowState.Normal;window.WindowStartupLocation=WindowStartupLocation.Manual;
  window.Left=-20000;window.Top=-20000;window.ShowInTaskbar=false;
  window.Show();IntPtr handle=new WindowInteropHelper(window).Handle;Pump(80);
  window.Activate();SetForegroundWindow(handle);SetFocus(handle);field.Focus();Keyboard.Focus(field);Pump(80);
  Check(ReferenceEquals(Keyboard.FocusedElement,field),"Native test field did not receive focus: loaded="+field.IsLoaded+", visible="+field.IsVisible+", focus="+Keyboard.FocusedElement);return handle;
 }
 static void Chars(IntPtr handle,string text) { foreach(char c in text)PostMessage(handle,0x102,new IntPtr(c),new IntPtr(1));Pump(60); }
 static void Key(IntPtr handle,int key) {
  int scan=(int)MapVirtualKey((uint)key,0);
  PostMessage(handle,0x100,new IntPtr(key),new IntPtr(1|(scan<<16)));
  PostMessage(handle,0x101,new IntPtr(key),new IntPtr(unchecked((int)0xc0000001)|(scan<<16)));Pump(50);
 }
 static void Control(bool down) { var keys=new byte[256];keys[0x11]=down?(byte)0x80:(byte)0;keys[0xa2]=keys[0x11];keys[0x90]=1;SetKeyboardState(keys); }
 public static int Run(Assembly assembly) {
  IntPtr foreground=GetForegroundWindow();var original=new byte[256];GetKeyboardState(original);
  Window plain=null,editorWindow=null;
  try {
   Control(false);var field=new TextBox();plain=new Window{Content=field,Width=200,Height=100};
   IntPtr handle=Show(plain,field);field.Clear();Key(handle,0x31);Key(handle,0x32);Key(handle,0x33);Chars(handle,"f");
   Check(field.Text=="f","Negative control did not reproduce the native-loop failure");plain.Close();plain=null;
   var type=assembly.GetType("VanyaTools.Native.LoftPartitionTab",true);
   var editor=Activator.CreateInstance(type,Flags,null,new object[]{new Action<string,bool>((m,e)=>{})},null);
   var fields=(Dictionary<string,TextBox>)type.GetField("_fields",Flags).GetValue(editor);
   editorWindow=(Window)Activator.CreateInstance(assembly.GetType("VanyaTools.Native.LoftPartitionEditorWindow",true),Flags,null,new object[]{editor},null);
   field=fields["Width"];handle=Show(editorWindow,field);swallowed=0;
   field.Clear();Chars(handle,"0123456789");Check(field.Text=="0123456789","Digits lost in host loop");
   field.Clear();for(int key=0x30;key<=0x39;key++)Key(handle,key);Check(field.Text=="0123456789","Number-row key translation lost");
   field.Clear();Chars(handle,"42,5");Check(field.Text=="42,5","Decimal comma lost");
   field.Clear();Chars(handle,"42.5");Check(field.Text=="42.5","Decimal point lost");
   field.Text="12345";field.CaretIndex=5;Key(handle,8);Check(field.Text=="1234","Backspace lost");
   Key(handle,0x25);Key(handle,0x2e);Check(field.Text=="123","Arrow/Delete lost");
   Control(true);Key(handle,0x41);Check(field.SelectionLength==field.Text.Length,"Ctrl+A lost");Control(false);
   bool pasted=false;
   // Exercise the real Paste command binding without changing the user's clipboard.
   CommandManager.AddPreviewCanExecuteHandler(field,(_,e)=>{if(e.Command==ApplicationCommands.Paste){e.CanExecute=true;e.Handled=true;}});
   CommandManager.AddPreviewExecutedHandler(field,(_,e)=>{if(e.Command==ApplicationCommands.Paste){field.SelectedText="500";pasted=true;e.Handled=true;}});
   Control(true);Key(handle,0x56);Control(false);Check(pasted && field.Text=="500","Ctrl+V lost");
   field.Clear();Key(handle,0x61);Key(handle,0x62);Check(field.Text=="12","Numeric keypad lost");
   field.Text="3000";field.CaretIndex=4;Key(handle,9);Check(ReferenceEquals(Keyboard.FocusedElement,fields["Height"]),"Tab navigation lost");
   Check(swallowed==0,"Editor leaked key messages into the host accelerator loop");
   field.Focus();Keyboard.Focus(field);field.Clear();
   var frame=new DispatcherFrame();var timer=new DispatcherTimer();timer.Interval=TimeSpan.FromMilliseconds(100);int phase=0;string normalLoopText=null;
   timer.Tick+=(_,e)=>{if(phase++==0){foreach(char c in "123,5")PostMessage(handle,0x102,new IntPtr(c),new IntPtr(1));}else{normalLoopText=field.Text;timer.Stop();frame.Continue=false;}};
   timer.Start();Dispatcher.PushFrame(frame);Check(normalLoopText=="123,5","Normal WPF loop duplicated or dropped input");
   var outside=new TextBox();plain=new Window{Content=outside,Width=200,Height=100};IntPtr other=Show(plain,outside);
   swallowed=0;Chars(other,"789f");Check(outside.Text=="f" && swallowed>0,"Editor hook intercepted a different window");
   plain.Close();plain=null;var bridge=editorWindow.GetType().GetField("_keyboard",Flags).GetValue(editorWindow);editorWindow.Close();editorWindow=null;
   Check((IntPtr)bridge.GetType().GetField("_hook",Flags).GetValue(bridge)==IntPtr.Zero,"Closing the editor leaked its keyboard hook");
   return checks;
  } finally { if(plain!=null)plain.Close();if(editorWindow!=null)editorWindow.Close();SetKeyboardState(original);if(foreground!=IntPtr.Zero)SetForegroundWindow(foreground); }
 }
 [DllImport("user32.dll")]static extern bool PeekMessage(out MSG m,IntPtr w,uint min,uint max,uint remove);
 [DllImport("user32.dll")]static extern bool TranslateMessage(ref MSG m);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern IntPtr DispatchMessage(ref MSG m);
 [DllImport("user32.dll")]static extern bool PostMessage(IntPtr w,int m,IntPtr p,IntPtr l);
 [DllImport("user32.dll")]static extern IntPtr SetFocus(IntPtr w);
 [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")]static extern bool SetForegroundWindow(IntPtr w);
 [DllImport("user32.dll")]static extern uint MapVirtualKey(uint key,uint mode);
 [DllImport("user32.dll")]static extern bool GetKeyboardState(byte[] keys);
 [DllImport("user32.dll")]static extern bool SetKeyboardState(byte[] keys);
}
'@
$checks=[LoftNativeKeyboardChecks]::Run($assembly)
Write-Output "Passed $checks native-host keyboard checks."
