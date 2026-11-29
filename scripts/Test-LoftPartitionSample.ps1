[CmdletBinding()]
param([string]$AssemblyPath='', [string]$OutputDirectory='')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase,System.Web.Extensions,System.Xml.Linq
$repo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if(-not $AssemblyPath){$AssemblyPath=Join-Path $repo 'native\VanyaTools.Native\bin\x64\Release\net48\VanyaTools.Native.dll'}
if(-not $OutputDirectory){$OutputDirectory=Join-Path $repo 'release\loft-cardboard-sample'}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$a=[Reflection.Assembly]::LoadFrom($AssemblyPath);$o=$a.GetType('VanyaTools.Native.LoftPartitionPresets').GetMethod('CardboardSample').Invoke($null,@())
$mt=$a.GetType('VanyaTools.Native.LoftPartitionModel');$ft=$a.GetType('VanyaTools.Native.LoftPartitionFabrication');$out=$a.GetType('VanyaTools.Native.LoftPartitionOutput')
$checks=0
function Check($v,[string]$message){if(-not $v){throw $message};$script:checks++}
function Build($options){$mt.GetMethod('Build').Invoke($null,@($options))}
$m=Build $o;$f=$ft.GetMethod('Build').Invoke($null,@($m))
Check ($m.Options.Width -eq 500 -and $m.Options.Height -eq 500 -and $m.Options.SheetThickness -eq 1.5 -and -not $m.Options.DoorEnabled) 'Wrong sample size, sheet or door'
Check ($m.Cells.Count -eq 4 -and $m.Members.Count -eq 9 -and $m.Beads.Count -eq 32) 'Sample is not a complete 2 by 2 grid'
Check (($m.Members | Where-Object Id -eq 'V-L').Orientation -eq 'rear') 'Left free post faces the wall'
Check (($m.Members | Where-Object Id -eq 'V-R').Orientation -eq 'wall-right') 'Right post does not face the wall'
Check (@($m.Members | Where-Object Orientation -eq 'wall-top').Count -eq 2 -and @($m.Members | Where-Object Orientation -eq 'wall-bottom').Count -eq 2) 'Top or bottom wall rails missing'
Check (@($f.MountHoles | Where-Object PartId -eq 'V-L').Count -eq 0 -and $f.MountHoles.Count -gt 0) 'Wrong wall mounting holes'
foreach($cell in $m.Cells){Check ([Math]::Abs($cell.Width-190) -lt .001 -and [Math]::Abs($cell.Height-205) -lt .001) 'Wrong clear sample cell dimensions'}
$folder=$out.GetMethod('Save').Invoke($null,@([string](Resolve-Path $OutputDirectory).Path,$m))
$loaded=$out.GetMethod('Load').Invoke($null,@([string](Join-Path $folder 'model.json')))
Check (-not $loaded.LeftWallFacing -and -not $loaded.DoorEnabled) 'Free edge was not saved'
$process=Import-Csv -LiteralPath (Join-Path $folder '19-process-estimate.csv') -Delimiter ';'
$total=$process[-1];$values=@($total.PSObject.Properties | ForEach-Object {$_.Value});Check ([int]$values[1] -eq 41 -and [int]$values[4] -eq 18 -and [int]$values[5] -eq 128) 'Wrong bend/part process estimate'
$ns=[Xml.Linq.XNamespace]'http://www.w3.org/2000/svg'
foreach($file in Get-ChildItem -LiteralPath (Join-Path $folder 'nest') -Filter '*-bend.svg'){
 $svg=[Xml.Linq.XDocument]::Load($file.FullName)
 Check (@($svg.Root.Elements($ns+'g')).Count -eq 1 -and $svg.Root.Element($ns+'g').Attribute('id').Value -eq 'BEND-NOT-CUT') 'Cardboard score file includes cut geometry'
}
$n=$a.GetType('VanyaTools.Native.LoftNestLayout').GetMethod('Build').Invoke($null,@($f,$f.Parts))
Check (($n.Sheets|ForEach-Object {$_.Placements.Count}|Measure-Object -Sum).Sum -eq 41) 'Sample nesting lost parts'
$scene=$a.GetType('VanyaTools.Native.LoftPartitionScene').GetMethod('Build').Invoke($null,@($o,$true))
Check ($scene.Items.Count -eq 45) 'Sample 3D assembly incomplete'
# A free left profile uses face width, a wall-facing right profile uses depth.
$o.VerticalDepth=45;$changed=Build $o
Check (($changed.Members | Where-Object Id -eq 'V-L').Width -eq 40 -and ($changed.Members | Where-Object Id -eq 'V-R').Width -eq 45) 'Asymmetric boundary widths are incorrect'
[IO.File]::WriteAllText((Join-Path $OutputDirectory 'latest-kit.txt'),[string]$folder)
Write-Output "Passed $checks sample checks. Saved: $folder"
