$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$assembly=[Reflection.Assembly]::LoadFrom((Join-Path $root 'addon/VanyaToolsNative/VanyaTools.Native.dll'))
$flags=[Reflection.BindingFlags]'Static,NonPublic,Public'
$export=$assembly.GetType('VanyaTools.Native.SportPrintExporter').GetMethod('Export',$flags)
$app=New-Object -ComObject CorelDRAW.Application.27
$assembly.GetType('VanyaTools.Native.CorelApp').GetMethod('SetHostApplication',$flags).Invoke($null,@($app))
$original=$app.ActiveDocument;$originalPage=$null;if($original){$originalPage=$original.ActivePage}
$preExisting=@();foreach($existing in $app.Documents){$preExisting+=$existing}
$owned=$null;$palettes=New-Object 'Collections.Generic.List[object]'
$out=Join-Path $root 'release/qa/native-uv';New-Item -ItemType Directory -Path $out -Force|Out-Null
function Palette($id,$file){
 foreach($p in $app.Palettes){if([string]$p.Identifier -eq $id){return [string]$p.Identifier}}
 $p=$app.Palettes.Open((Join-Path $root ('addon/VanyaToolsNative/'+$file)))
 $palettes.Add($p);return [string]$p.Identifier
}
function Box($value){
 [double]$x=0;[double]$y=0;[double]$w=0;[double]$h=0
 $value.GetBoundingBox([ref]$x,[ref]$y,[ref]$w,[ref]$h,$true);return @($x,$y,$w,$h)
}
try{
 $cutId=Palette '7c44705b-6fe8-4dd5-9d10-8bc3ae58219f' 'VanyaTools.CutPalette.xml'
 $printId=Palette '50af2116-63b7-4f63-8baa-b6bdd41010eb' 'VanyaTools.PrintPalette.xml'
 $doc=$app.CreateDocument();foreach($d in $preExisting){if([object]::Equals($doc,$d)){throw 'Invalid QA document ownership'}}
 $owned=$doc;$doc.Unit=3;$doc.ActivePage.SetSize(150,90);$layer=$doc.ActiveLayer
 $roots=$app.CreateShapeRange()
 for($row=0;$row -lt 2;$row++){for($col=0;$col -lt 3;$col++){
  [double]$x=5+$col*46;[double]$y=8+$row*37;$pack=$app.CreateShapeRange()
  $white=$layer.CreateRectangle2($x,$y,38,25,3,3,3,3)
  $white.Fill.ApplyUniformFill($app.CreateSpotColorByName($printId,'WHITE',80));$white.Outline.SetNoOutline();$white.OverprintFill=$true;$pack.Add($white)
  $frame=$layer.CreateRectangle2($x,$y,38,25,3,3,3,3);$frame.Fill.ApplyUniformFill($app.CreateRGBColor(240,60,30));$frame.Outline.SetNoOutline()
  $art=$layer.CreateEllipse2($x+19,$y+12.5,15,8,0,360,$false);$art.Fill.ApplyUniformFill($app.CreateRGBColor(20,80,230));$art.Outline.SetNoOutline();$art.AddToPowerClip($frame,0);$pack.Add($frame)
  $clear=$layer.CreateEllipse2($x+19,$y+12.5,13,6,0,360,$false)
  $clear.Fill.ApplyUniformFill($app.CreateSpotColorByName($printId,'CLEAR',60));$clear.Outline.SetNoOutline();$clear.OverprintFill=$true;$pack.Add($clear)
  $cut=$layer.CreateRectangle2($x-.3,$y-.3,38.6,25.6,3,3,3,3);$cut.Fill.ApplyNoFill();$cut.Outline.Width=.1
  $cut.Outline.Color=$app.CreateSpotColorByName($cutId,'CUT',100);$cut.OverprintOutline=$true;$pack.Add($cut)
  $group=$pack.Group();$group.Name='QA sticker '+$row+':'+$col;$roots.Add($group)
 }}
 $all=$roots.Group();$all.Name='QA nested UV selection';$range=$app.CreateShapeRange();$range.Add($all)
 $before=Box $range;$sourceId=[int]$all.StaticID;$records=@()
 foreach($yellow in @($false,$true)){
  $doc.Activate();$range.CreateSelection()
  $label=if($yellow){'yellow-cut'}else{'green'}
  Write-Output ('Starting patched UV '+$label)
  $result=$export.Invoke($null,@([string]$out,[int]300,$true,$true,$false,[string]'UV',$null,[double]2,[bool]$yellow))
  $t=$result.GetType();$after=Box $range
  for($i=0;$i -lt 4;$i++){if([Math]::Abs($before[$i]-$after[$i]) -gt .001){throw 'Source geometry changed'}}
  if([int]$all.StaticID -ne $sourceId -or [int]$all.Shapes.Count -ne 6){throw 'Source groups changed'}
  if(-not [object]::Equals($app.ActiveDocument,$doc) -or [int]$app.ActiveSelectionRange.Count -ne 1){throw 'Source selection not restored'}
  $records+=@{Mode=$label;Pdf=$t.GetField('Path').GetValue($result);Width=$t.GetField('WidthMm').GetValue($result);Height=$t.GetField('HeightMm').GetValue($result);Cuts=$t.GetField('SortedCutContours').GetValue($result)}
 }
 $records|ConvertTo-Json -Depth 4|Set-Content -LiteralPath (Join-Path $out 'uv-results.json') -Encoding UTF8
 'Patched UV green/yellow: native PDF export passed; source geometry, groups and selection preserved.'
}finally{
 if($owned){$owned.Dirty=$false;$owned.Close()}
 foreach($p in $palettes){try{$p.Close()}catch{}}
 if($original){$original.Activate();if($originalPage){$originalPage.Activate()}}
}
