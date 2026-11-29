[CmdletBinding()]
param([string]$OutputDirectory='', [string]$AssemblyPath='', [ValidateRange(1,20)][int]$Columns=6,
    [ValidateSet('left','center','right')][string]$Door='left')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase,System.Web.Extensions
$repo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if(-not $AssemblyPath){$AssemblyPath=Join-Path $repo 'addon\VanyaToolsNative\VanyaTools.Native.dll'}
if(-not $OutputDirectory){$OutputDirectory=Join-Path $repo 'release\loft-example'}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$OutputDirectory=(Resolve-Path -LiteralPath $OutputDirectory).Path
$a=[Reflection.Assembly]::LoadFrom($AssemblyPath)
$o=[Activator]::CreateInstance($a.GetType('VanyaTools.Native.LoftPartitionOptions'),$true)
$o.TotalColumns=$Columns
$o.DoorX=if($Door -eq 'left'){0}elseif($Door -eq 'right'){$o.Width-$o.DoorWidth}else{($o.Width-$o.DoorWidth)/2}
$m=$a.GetType('VanyaTools.Native.LoftPartitionModel').GetMethod('Build').Invoke($null,@($o))
$folder=$a.GetType('VanyaTools.Native.LoftPartitionOutput').GetMethod('Save').Invoke($null,@([string]$OutputDirectory,$m))
[IO.File]::WriteAllText((Join-Path $OutputDirectory 'latest-kit.txt'),[string]$folder)
Write-Output ('Saved: '+$folder)
