[CmdletBinding()]
param([string]$AssemblyPath='', [string]$OutputDirectory='')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$repo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if(-not $AssemblyPath){$AssemblyPath=Join-Path $repo 'native\VanyaTools.Native\bin\x64\Release\net48\VanyaTools.Native.dll'}
if(-not $OutputDirectory){$OutputDirectory=Join-Path $repo 'release\loft-editor-qa'}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$a=[Reflection.Assembly]::LoadFrom($AssemblyPath);$flags=[Reflection.BindingFlags]'Instance,Public,NonPublic'
$type=$a.GetType('VanyaTools.Native.LoftPartitionTab');$windowType=$a.GetType('VanyaTools.Native.LoftPartitionEditorWindow')
$editor=[Activator]::CreateInstance($type,$flags,$null,@([Action[string,bool]]{param($m,$e)}),$null)
$fields=$type.GetField('_fields',$flags).GetValue($editor);$preview=$type.GetField('_preview',$flags).GetValue($editor)
$checks=0
function Check($v,[string]$message){if(-not $v){throw $message};$script:checks++}
function OpenWindow{[Activator]::CreateInstance($windowType,$flags,$null,@($editor),$null)}
function Render($root,[string]$file){
 $root.Measure([Windows.Size]::new(1440,900));$root.Arrange([Windows.Rect]::new(0,0,1440,900));$root.UpdateLayout()
 $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new(1440,900,96,96,[Windows.Media.PixelFormats]::Pbgra32);$bitmap.Render($root)
 $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
 $stream=[IO.File]::Create($file);try{$encoder.Save($stream)}finally{$stream.Dispose()}
}
$window=OpenWindow
try{
 Check ($window.WindowState -eq 'Maximized' -and $window.MinWidth -ge 1000) 'Editor does not open maximized'
 Render $window.Content (Join-Path $OutputDirectory 'editor.png')
 Check ([double]::IsNaN($preview.Height) -and $preview.ActualWidth -gt 900 -and $preview.ActualHeight -gt 700) 'Preview is still limited by docker dimensions'
 $point=$preview.TranslatePoint([Windows.Point]::new(0,0),$window.Content)
 Check ($point.X -gt 350 -and $editor.ActualWidth -lt 520) 'Settings and preview are not in separate columns'
 $before=$preview.Source;$fields['Width'].Text='3100'
 $null=$type.GetMethod('Update',$flags).Invoke($editor,@())
 Check (-not [object]::ReferenceEquals($before,$preview.Source)) 'Detached preview does not update'
 Check ($type.GetField('_model',$flags).GetValue($editor).Options.Width -eq 3100) 'Editor edits do not reach the model'
}finally{$window.Close()}
Check ($null -eq $editor.Parent -and $null -eq $preview.Parent) 'Closed editor keeps visual ownership'
$window=OpenWindow
try{
 Check ($fields['Width'].Text -eq '3100') 'Closing the editor loses entered parameters'
 Render $window.Content (Join-Path $OutputDirectory 'editor-reopened.png')
 Check ($preview.ActualWidth -gt 900) 'Reopened editor loses its preview'
}finally{$window.Close()}
Write-Output "Passed $checks editor window checks. Preview: $OutputDirectory"
