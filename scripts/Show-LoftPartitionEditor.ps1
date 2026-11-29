[CmdletBinding()]
param([string]$AssemblyPath='', [switch]$Mini, [string]$ModelFile='', [string]$PreviewPath='')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase,System.Web.Extensions
$repo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if(-not $AssemblyPath){$AssemblyPath=Join-Path $repo 'addon\VanyaToolsNative\VanyaTools.Native.dll'}
$a=[Reflection.Assembly]::LoadFrom($AssemblyPath);$flags=[Reflection.BindingFlags]'Instance,Public,NonPublic'
$type=$a.GetType('VanyaTools.Native.LoftPartitionTab');$wt=$a.GetType('VanyaTools.Native.LoftPartitionEditorWindow')
$script:loftEditorWindow=$null
$editor=[Activator]::CreateInstance($type,$flags,$null,@([Action[string,bool]]{
 param($message,$isError)
 if($script:loftEditorWindow){$null=$wt.GetMethod('SetStatus',$flags).Invoke($script:loftEditorWindow,@($message,$isError))}
}),$null)
if($ModelFile){$o=$a.GetType('VanyaTools.Native.LoftPartitionOutput').GetMethod('Load').Invoke($null,@((Resolve-Path -LiteralPath $ModelFile).Path))}
elseif($Mini){$o=$a.GetType('VanyaTools.Native.LoftPartitionPresets').GetMethod('CardboardSample').Invoke($null,@())}
if($o){$null=$type.GetMethod('ApplyOptions',$flags).Invoke($editor,@($o))}
$script:loftEditorWindow=[Activator]::CreateInstance($wt,$flags,$null,@($editor),$null)
if($Mini){$script:loftEditorWindow.Title='Мини-макет 500 x 500 · картон 1,5 мм'}
if($PreviewPath){
 $root=$script:loftEditorWindow.Content
 $root.Measure([Windows.Size]::new(1440,900));$root.Arrange([Windows.Rect]::new(0,0,1440,900));$root.UpdateLayout()
 $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new(1440,900,96,96,[Windows.Media.PixelFormats]::Pbgra32);$bitmap.Render($root)
 $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
 $stream=[IO.File]::Create([IO.Path]::GetFullPath($PreviewPath));try{$encoder.Save($stream)}finally{$stream.Dispose()}
 $script:loftEditorWindow.Close();Write-Output $PreviewPath
}else{$null=$script:loftEditorWindow.ShowDialog()}
