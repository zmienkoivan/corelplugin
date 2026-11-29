[CmdletBinding()]
param([string]$AssemblyPath = '', [string]$OutputDirectory = '')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase,System.Xml.Linq
$repo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if(-not $AssemblyPath){$AssemblyPath=Join-Path $repo 'native\VanyaTools.Native\bin\x64\Release\net48\VanyaTools.Native.dll'}
if(-not $OutputDirectory){$OutputDirectory=Join-Path $repo 'release\loft-nesting-qa'}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$a=[Reflection.Assembly]::LoadFrom($AssemblyPath)
$ot=$a.GetType('VanyaTools.Native.LoftPartitionOptions');$mt=$a.GetType('VanyaTools.Native.LoftPartitionModel')
$ft=$a.GetType('VanyaTools.Native.LoftPartitionFabrication');$nt=$a.GetType('VanyaTools.Native.LoftNestLayout')
$pt=$a.GetType('VanyaTools.Native.LoftFlatPart');$out=$a.GetType('VanyaTools.Native.LoftPartitionFlatOutput')
$checks=0
function Check($v,[string]$message){if(-not $v){throw $message};$script:checks++}
function Pack($f){$nt.GetMethod('Build').Invoke($null,@($f,$f.Parts))}
function Options {[Activator]::CreateInstance($ot,$true)}
function Fabrication($o){$ft.GetMethod('Build').Invoke($null,@($mt.GetMethod('Build').Invoke($null,@($o))))}
function Verify($n,$f){
 $o=$f.Model.Options
 $ids=@($n.Sheets | ForEach-Object {$_.Placements} | ForEach-Object {$_.Part.Id})
 Check ($ids.Count -eq $f.Parts.Count -and @($ids | Select-Object -Unique).Count -eq $ids.Count) 'Lost or duplicated nesting parts'
 foreach($sheet in $n.Sheets){
  $shapes=@();$expanded=@()
  foreach($p in $sheet.Placements){
   $b=$p.Bounds
   Check ($b.Left -ge $o.NestMargin-.001 -and $b.Right -le $sheet.Width-$o.NestMargin+.001 -and $b.Top -ge $o.NestMargin-.001 -and $b.Bottom -le $sheet.Height-$o.NestMargin+.001) "Outside sheet margin: $($p.Part.Id)"
   $g=$p.Part.Geometry.Clone();$g.Transform=[Windows.Media.MatrixTransform]::new($p.Transform)
   $g=$g.GetFlattenedPathGeometry(.001,[Windows.Media.ToleranceType]::Absolute)
   $band=$g.GetWidenedPathGeometry([Windows.Media.Pen]::new([Windows.Media.Brushes]::Black,2*($o.NestGap-.02)),.01,[Windows.Media.ToleranceType]::Absolute)
   $expanded+=,[Windows.Media.Geometry]::Combine($g,$band,[Windows.Media.GeometryCombineMode]::Union,$null);$shapes+=,$g
  }
  for($i=0;$i -lt $shapes.Count;$i++){for($j=$i+1;$j -lt $shapes.Count;$j++){
   if(-not $expanded[$i].Bounds.IntersectsWith($shapes[$j].Bounds)){continue}
   $overlap=[Windows.Media.Geometry]::Combine($expanded[$i],$shapes[$j],[Windows.Media.GeometryCombineMode]::Intersect,$null)
   Check ($overlap.GetArea() -lt .003) "Clearance violation: $($sheet.Placements[$i].Part.Id) / $($sheet.Placements[$j].Part.Id)"
  }}
 }
 # No later-sheet blank can still fit a free rectangular cavity of an earlier sheet.
 $freeField=$n.Sheets[0].GetType().GetField('Free',[Reflection.BindingFlags]'Instance,NonPublic')
 for($i=0;$i -lt $n.Sheets.Count-1;$i++){
  foreach($free in $freeField.GetValue($n.Sheets[$i])){
   foreach($later in $n.Sheets | Select-Object -Skip ($i+1)) {foreach($p in $later.Placements){
    $b=$p.Part.Bounds;$w=$free.Width+.00001;$h=$free.Height+.00001;$gap=$o.NestGap
    Check (-not (($b.Width+$gap -le $w -and $b.Height+$gap -le $h) -or ($b.Height+$gap -le $w -and $b.Width+$gap -le $h))) "Unfilled cavity can accept $($p.Part.Id) from a later sheet"
   }}
  }
 }
}
# Real multi-sheet layouts: singles must fill cavities left by paired strips.
foreach($case in @(@(8,4,1500,28),@(10,6,1500,192),@(10,6,1000,117))){
 $o=Options;$o.TotalColumns=$case[0];$o.Rows=$case[1];$o.NestSheetWidth=$case[2]
 $f=Fabrication $o;$n=Pack $f;Verify $n $f
 Check ($n.Sheets[-1].Placements.Count -le $case[3]) 'Nesting backfill regressed'
 $id="$($case[0])cols-$($case[1])rows-$($case[2])mm"
 $map=$out.GetMethod('NestOverview').Invoke($null,@($n,$true));$map.Save((Join-Path $OutputDirectory "$id-map.svg"))
 $cut=$out.GetMethod('NestOverview').Invoke($null,@($n,$false))
 $ns=[Xml.Linq.XNamespace]'http://www.w3.org/2000/svg'
 $sheetLayer=@($map.Root.Elements($ns+'g') | Where-Object {$_.Attribute('id').Value -eq 'SHEET-NOT-CUT'})
 Check ($sheetLayer.Count -eq 1 -and @($sheetLayer[0].Elements($ns+'rect')).Count -eq $n.Sheets.Count) 'Sheet boundaries missing'
 Check ($sheetLayer[0].Value.Contains("$($o.NestSheetWidth) × $($o.NestSheetHeight)")) 'Sheet dimensions missing'
 Check (-not @($cut.Root.Elements($ns+'g') | Where-Object {$_.Attribute('id').Value -eq 'SHEET-NOT-CUT'}).Count) 'Sheet outline leaked into laser cuts'
 Write-Output "$id : $($f.Parts.Count) parts, $($n.Sheets.Count) sheets, $($n.Sheets[-1].Placements.Count) on last sheet"
}
# A blank may use the entire inner sheet area; a trailing gap is not an extra margin.
$o=Options;$o.NestSheetWidth=100;$o.NestSheetHeight=100;$o.NestMargin=10;$o.NestGap=2
$f=[Activator]::CreateInstance($ft,$true);$f.Model=$mt.GetMethod('Build').Invoke($null,@($o))
function RectanglePart([string]$id,[double]$w,[double]$h){
 $p=[Activator]::CreateInstance($pt,$true);$p.Id=$id;$p.MarkCode=$id
 $p.Geometry=[Windows.Media.RectangleGeometry]::new([Windows.Rect]::new(-3,-4,$w,$h));$p.Bounds=$p.Geometry.Bounds;$p
}
$f.Parts.Add((RectanglePart 'EXACT' 80 80));$n=Pack $f;Verify $n $f
Check ($n.Sheets.Count -eq 1) 'Exact-margin blank rejected'
$f.Parts.Clear();$f.Parts.Add((RectanglePart 'A' 80 38));$f.Parts.Add((RectanglePart 'B' 38 40));$f.Parts.Add((RectanglePart 'C' 40 38))
$n=Pack $f;Verify $n $f;Check ($n.Sheets.Count -eq 1) 'Rotated cavity fill failed'
Write-Output "Passed $checks nesting checks."
