[CmdletBinding()]
param([string]$AssemblyPath='', [string]$OutputDirectory='')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase,System.Xml.Linq
$repo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if(-not $AssemblyPath){$AssemblyPath=Join-Path $repo 'native\VanyaTools.Native\bin\x64\Release\net48\VanyaTools.Native.dll'}
if(-not $OutputDirectory){$OutputDirectory=Join-Path $repo 'release\loft-marking-qa'}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$a=[Reflection.Assembly]::LoadFrom($AssemblyPath)
$ot=$a.GetType('VanyaTools.Native.LoftPartitionOptions');$mt=$a.GetType('VanyaTools.Native.LoftPartitionModel');$ft=$a.GetType('VanyaTools.Native.LoftPartitionFabrication')
$out=$a.GetType('VanyaTools.Native.LoftPartitionFlatOutput');$gt=$a.GetType('VanyaTools.Native.LoftFlatGeometry')
$checks=0
function Check($v,[string]$message){if(-not $v){throw $message};$script:checks++}
function Combine($x,$y,$mode){$gt.GetMethod('Combine').Invoke($null,@($x,$y,$mode))}
function Build($o){$ft.GetMethod('Build').Invoke($null,@($mt.GetMethod('Build').Invoke($null,@($o))))}
function Options{[Activator]::CreateInstance($ot,$true)}
$ns=[Xml.Linq.XNamespace]'http://www.w3.org/2000/svg'
function Verify($f){
 foreach($p in $f.Parts){
  Check ($p.MarkGeometry -and $p.MarkGeometry.IsFrozen -and $p.MarkTextHeight -ge .8) "Missing readable mark: $($p.Id)"
  $pen=[Windows.Media.Pen]::new([Windows.Media.Brushes]::Black,2*($f.Model.Options.MarkEdgeInset-.005))
  $pen.LineJoin='Round';$pen.StartLineCap='Round';$pen.EndLineCap='Round'
  $band=$p.MarkGeometry.GetWidenedPathGeometry($pen,.001,[Windows.Media.ToleranceType]::Absolute)
  Check ((Combine $band $p.Geometry ([Windows.Media.GeometryCombineMode]::Exclude)).GetArea() -lt .0001) "Mark approaches an edge or hole: $($p.Id)"
  if($p.MarkKind -ne 'hidden-flat'){
   $zone=$p.MarkZones | Where-Object Feature -eq $p.MarkFeature | Select-Object -First 1
   Check ($zone -and (Combine $band $zone.Shape ([Windows.Media.GeometryCombineMode]::Exclude)).GetArea() -lt .0001) "Mark leaves its tongue: $($p.Id)"
  }
  if($p.CellId){Check ($p.MarkKind -eq 'bead-locator' -and $p.MarkGeometry.Bounds.Bottom -lt 0) 'Bead code is on the visible strip'}
  if($p.MarkKind -eq 'covered-by-rail' -and $p.Kind -eq 'vertical'){
   $member=$f.Model.Members | Where-Object Id -eq $p.Id
   $beam=$f.Model.Members | Where-Object Id -eq $p.MarkCoveringPart
   Check ([bool]$beam) 'Covering rail is missing'
   $depth=if($beam.Orientation -eq 'rear'){$f.Model.Options.HorizontalDepth}else{$f.Model.Options.HorizontalFace}
   $box=$p.MarkGeometry.Bounds
   foreach($u in @($box.Left,$box.Right)){foreach($v in @($box.Top,$box.Bottom)){
    $point=$a.GetType('VanyaTools.Native.LoftPartitionScene').GetMethod('FramePoint').Invoke($null,@($member.PSObject.BaseObject,$p.Section,$f.Model.Options,[double]$u,[double]$v,[double]0))
    Check ($point.Y -ge $beam.Y-.001 -and $point.Y -le $beam.Y+$beam.Height+.001 -and $point.Z -ge $f.Model.Options.HorizontalOffset-.001 -and $point.Z -le $f.Model.Options.HorizontalOffset+$depth+.001) 'Code is visible outside the assembled rail envelope'
   }}
  }
  $map=$out.GetMethod('Part').Invoke($null,@($p.PSObject.BaseObject,$true));$cut=$out.GetMethod('Part').Invoke($null,@($p.PSObject.BaseObject,$false))
  $marks=@($map.Root.Descendants($ns+'g') | Where-Object {$_.Attribute('id').Value -eq ('mark-'+$p.Id)})
  Check ($marks.Count -eq 1 -and @($marks[0].Descendants($ns+'path')).Count -eq 1 -and @($marks[0].Descendants($ns+'text')).Count -eq 0) 'Mark requires a system font or has no vector path'
  Check ($marks[0].Element($ns+'path').Attribute('fill').Value -eq 'none') 'Filled glyph instead of a single stroke'
  $parsed=[Windows.Media.Geometry]::Parse($marks[0].Element($ns+'path').Attribute('d').Value)
  foreach($key in @('X','Y','Width','Height')){Check ([Math]::Abs($parsed.Bounds.$key-$p.MarkGeometry.Bounds.$key) -lt .001) 'SVG marking coordinates differ from the fitted path'}
  Check (@($cut.Root.Descendants($ns+'path')).Count -eq 1) 'Marking leaked into cut-only output'
  $markOnly=$out.GetMethod('PartMark').Invoke($null,@($p.PSObject.BaseObject))
  Check ($markOnly.Root.Attribute('viewBox').Value -eq $cut.Root.Attribute('viewBox').Value) 'Mark/cut part pages do not align'
  Check (@($markOnly.Root.Elements($ns+'g')).Count -eq 1 -and $markOnly.Root.Element($ns+'g').Attribute('id').Value -eq 'MARK-NOT-CUT') 'Mark-only file contains another process'
 }
}
$o=Options;$f=Build $o;Verify $f
$n=$a.GetType('VanyaTools.Native.LoftNestLayout').GetMethod('Build').Invoke($null,@($f,$f.Parts))
foreach($sheet in $n.Sheets){
 $markOnly=$out.GetMethod('NestMark').Invoke($null,@($sheet));$cut=$out.GetMethod('NestSheet').Invoke($null,@($sheet,$false))
 Check ($markOnly.Root.Attribute('viewBox').Value -eq $cut.Root.Attribute('viewBox').Value) 'Mark/cut sheet pages do not align'
 $codes=@($markOnly.Root.Descendants($ns+'path'));Check ($codes.Count -eq $sheet.Placements.Count) 'Sheet lost markings'
 for($i=0;$i -lt $sheet.Placements.Count;$i++){
  $p=$sheet.Placements[$i];$g=[Windows.Media.Geometry]::Parse($codes[$i].Attribute('d').Value)
  $g=$g.Clone();$g.Transform=[Windows.Media.MatrixTransform]::new($p.Transform)
  Check ($g.Bounds.Left -ge $o.NestMargin-.001 -and $g.Bounds.Right -le $sheet.Width-$o.NestMargin+.001 -and $g.Bounds.Top -ge $o.NestMargin-.001 -and $g.Bounds.Bottom -le $sheet.Height-$o.NestMargin+.001) 'Mark-only SVG leaves the sheet'
 }
}
Check (($f.Parts | Where-Object MarkKind -eq 'hidden-flat').Count -eq 0) 'Default frame unexpectedly lost tongue marking'
$summary=@($f.Parts | Select-Object Id,MarkCode,MarkFeature,MarkKind,MarkTextHeight,MarkAngle)
$summary | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'marking.json') -Encoding UTF8
$bead=$f.Parts | Where-Object CellId | Select-Object -First 1
$post=$f.Parts | Where-Object MarkKind -eq 'covered-by-rail' | Select-Object -First 1
Check ($post.MarkTextHeight -ge 5.9) 'Post code is still constrained to a tiny tongue'
foreach($p in @($bead,$post)){$out.GetMethod('Part').Invoke($null,@($p.PSObject.BaseObject,$true)).Save((Join-Path $OutputDirectory ($p.Id+'-map.svg')))}
$coupon=$out.GetMethod('Coupons').Invoke($null,@($f));Verify $coupon
$out.GetMethod('MarkingTest').Invoke($null,@()).Save((Join-Path $OutputDirectory '18-marking-test.svg'))
# More grid columns, alternative sheet/clearance and a wall-supported rail without tenons.
$o=Options;$o.TotalColumns=10;Verify (Build $o)
$o=Options;$o.SheetThickness=1.5;$o.SlotClearance=.15;Verify (Build $o)
$o=Options;$o.HorizontalDepth=32;Verify (Build $o)
$o=Options;$o.AutoTopColumns=$false;$o.FitDoorToColumns=$false;$o.DoorWidth=$o.Width;Verify (Build $o)
Write-Output "Passed $checks marking checks. Examples: $OutputDirectory"
