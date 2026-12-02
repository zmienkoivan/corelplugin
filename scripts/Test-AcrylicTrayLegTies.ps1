[CmdletBinding()]
param([string]$OutputDirectory=(Join-Path $env:TEMP 'VanyaTrayLegTieChecks'),[Alias('TenonExtension')][double]$StemExtension=8)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase,System.Xml.Linq,System.Web.Extensions
$repo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$assembly=[Reflection.Assembly]::LoadFrom((Join-Path $repo 'native\VanyaTools.Native\bin\x64\Release\net48\VanyaTools.Native.dll'))
$optionsType=$assembly.GetType('VanyaTools.Native.AcrylicTrayOptions',$true)
$patternType=$assembly.GetType('VanyaTools.Native.AcrylicTrayPattern',$true)
$modelType=$assembly.GetType('VanyaTools.Native.AcrylicTrayAssembly3D',$true)
$sceneType=$assembly.GetType('VanyaTools.Native.AcrylicTrayScene',$true)
$tabType=$assembly.GetType('VanyaTools.Native.AcrylicTrayTab',$true)
$outputType=$assembly.GetType('VanyaTools.Native.AcrylicTrayOutput',$true)
$layoutType=$assembly.GetType('VanyaTools.Native.AcrylicTrayCutLayout',$true)
$modeType=$assembly.GetType('VanyaTools.Native.AcrylicTrayFloorMode',$true)
$flags=[Reflection.BindingFlags]'Instance,Public,NonPublic'
$checks=0
function Check($ok,[string]$message){if(-not $ok){throw $message};$script:checks++}
function Near([double]$a,[double]$b,[double]$e=.003){Check ([Math]::Abs($a-$b)-le $e) "Expected $b, got $a"}
function Options{$o=[Activator]::CreateInstance($optionsType,$true);$o.WedgeStemExtension=$StemExtension;$o}
function Build($o){$patternType.GetMethod('Build').Invoke($null,@($o))}
function Contains($g,[double]$x,[double]$y){
    $scaled=[Windows.Media.GeometryGroup]::new();$scaled.Transform=[Windows.Media.ScaleTransform]::new(100,100);$scaled.Children.Add($g)
    $scaled.FillContains([Windows.Point]::new(100*$x,100*$y),.001,[Windows.Media.ToleranceType]::Absolute)
}
function Vertices($key,[double]$t,[Windows.Point[]]$loop){
    $v=[Collections.Generic.List[Windows.Media.Media3D.Point3D]]::new()
    foreach($w in @((-$t/2),($t/2))){foreach($p in $loop){$v.Add($key.Point($p.X,$p.Y,$w))}}
    ,$v.ToArray()
}
# Collision code is shared with the existing geometric fastener checks. It clips
# actual prisms through the full sheet thickness, rather than comparing pictures.
$wedgeTest=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Test-AcrylicTrayWedges.ps1'))
$marker="-TypeDefinition @'";$begin=$wedgeTest.IndexOf($marker)+$marker.Length;$end=$wedgeTest.IndexOf("`n'@",$begin)
if($begin-lt $marker.Length-or $end-lt 0){throw 'Fastener collision helper not found'}
$fitCode=$wedgeTest.Substring($begin,$end-$begin).Replace('TrayWedgeFit','TrayTieFit')
Add-Type -ReferencedAssemblies @([Windows.Media.Geometry].Assembly.Location,[Windows.Point].Assembly.Location) -TypeDefinition $fitCode

function Verify($o){
    $legacy=$o.Copy();$legacy.UseLegTies=$false;$old=Build $legacy
    $p=Build $o;$t=$o.Thickness
    Check ($p.LegTies.Count-ge 1-and $p.LegTies.Count-le 2) 'Missing lower connection'
    Check ($p.Wedges.Count-eq $old.Wedges.Count+2*$p.LegTies.Count) 'A tie has no outside retainer'
    Near $p.InnerWidth $old.InnerWidth;Near $p.Depth $old.Depth;Near $p.CrossSlotWidth $old.CrossSlotWidth
    for($i=0;$i-lt $p.Floors.Count;$i++){
        Near ($p.Floors[$i].FrontZ-$old.Floors[$i].FrontZ) $p.LegSupportLift
        $floor=$p.Parts|Where-Object Id -eq "floor-$($i+1)";$original=$old.Parts|Where-Object Id -eq $floor.Id
        Near $floor.Geometry.GetArea() $original.Geometry.GetArea() .06
    }
    $m=$modelType.GetMethod('Build').Invoke($null,@($p))
    Check ($m.Parts.Count-eq $p.Parts.Count) '3D omitted a cutting part'
    Near $m.Bounds.Z 0;Near $m.Bounds.SizeX $p.OverallWidth;Near $m.Bounds.SizeY $p.OverallDepth
    foreach($part in $p.Parts){Check ([TrayTieFit]::Islands($part.AssemblyGeometry)-eq 1) "Disconnected material: $($part.Id)"}
    $lowerKeys=@($p.Wedges|Where-Object {$_.ParentId.StartsWith('leg-tie-')})
    $upperMin=($m.Parts|Where-Object {$_.Id-ne 'side-left'-and $_.Id-ne 'side-right'-and -not $_.Id.StartsWith('leg-tie-')-and $_.Id-notin @($lowerKeys.Id)}|ForEach-Object {$_.Faces.Bounds.Z}|Measure-Object -Minimum).Minimum
    foreach($tie in $p.LegTies){
        $bar=$p.Parts|Where-Object Id -eq $tie.Id;$mesh=$m.Parts|Where-Object Id -eq $tie.Id
        Near $mesh.Faces.Bounds.Z 0;Near $mesh.Faces.Bounds.SizeZ $tie.Height;Near $mesh.Faces.Bounds.SizeY $t
        Near $mesh.Faces.Bounds.SizeX ($p.InnerWidth+2*$p.SideLugLength)
        Check ($tie.Y-$t/2-ge $p.Floors[0].StartY+$t-.003) 'Tie protrudes past front foot'
        Check ($tie.Y+$t/2-le $p.Floors[$p.Floors.Count-1].EndY-$t+.003) 'Tie protrudes past rear foot'
        $body=@([Windows.Point]::new(0,0),[Windows.Point]::new($p.InnerWidth,0),[Windows.Point]::new($p.InnerWidth,$tie.Height),[Windows.Point]::new(0,$tie.Height))
        $bodyVertices=[Collections.Generic.List[Windows.Media.Media3D.Point3D]]::new()
        foreach($y in @(($tie.Y-$t/2),($tie.Y+$t/2))){foreach($point in $body){$bodyVertices.Add([Windows.Media.Media3D.Point3D]::new($point.X,$y,$point.Y))}}
        foreach($side in @(-1,1)){
            $id=if($side-lt 0){'side-left'}else{'side-right'};$cheek=$p.Parts|Where-Object Id -eq $id
            $center=if($side-lt 0){-$t/2}else{$p.InnerWidth+$t/2}
            Check (-not (Contains $cheek.AssemblyGeometry $tie.Y (-$tie.Height/2))) 'Closed receiving slot is filled'
            Check (Contains $cheek.AssemblyGeometry $tie.Y (-$t/2)) 'Material below slot is missing'
            Check (Contains $bar.AssemblyGeometry .01 (-.2)) 'Missing inner shoulder'
            $atRest=[TrayTieFit]::Collision($bodyVertices.ToArray(),$cheek.AssemblyGeometry,0,$center,$t,0,0,1,0)
            Check ($atRest-lt .005) 'Shoulder overlaps cheek at assembly width'
            $pushed=[TrayTieFit]::Collision($bodyVertices.ToArray(),$cheek.AssemblyGeometry,0,($center-$side*.4),$t,0,0,1,0)
            Check ($pushed-gt .1) 'Cheek can move inward through the shoulder'
            $key=$lowerKeys|Where-Object {$_.ParentId-eq $tie.Id-and ($_.Origin.X-lt 0)-eq ($side-lt 0)}
            Check ($null-ne $key) 'Missing outer key on a foot'
            Near $key.U.X 0;Near $key.U.Y 1;Near $key.U.Z 0
            $maxZ=[double]0;$blocked=[double]0
            foreach($loop in $key.ConvexPieces){
                $v=Vertices $key $t $loop
                foreach($point in $v){Check ($point.Z-ge -.003) 'Key penetrates table';$maxZ=[Math]::Max($maxZ,$point.Z)}
                Check (([TrayTieFit]::Collision($v,$cheek.AssemblyGeometry,0,$center,$t,0,0,1,0))-lt .005) 'Outside key intersects the cheek at rest'
                Check (([TrayTieFit]::Collision($v,$bar.AssemblyGeometry,1,$tie.Y,$t,0,0,1,0))-lt .005) 'Key cannot pass through its ear window'
                $blocked+=[TrayTieFit]::Collision($v,$cheek.AssemblyGeometry,0,($center+$side*($o.RetainerThicknessClearance/2+.4)),$t,0,0,1,0)
                foreach($other in $p.Wedges){if($other.Id-eq $key.Id){continue};foreach($piece in $other.ConvexPieces){Check (-not [TrayTieFit]::WedgesOverlap($v,(Vertices $other $t $piece))) 'Fastener heads overlap'}}
            }
            Check ($blocked-gt .1) 'Foot can splay outward past the key'
            Check ($upperMin-ge [Math]::Max($maxZ,$tie.Height)+.28) "Vertical tie collides with upper assembly: upper=$upperMin, key=$maxZ, height=$($tie.Height), lift=$($p.LegSupportLift), t=$t angle=$($o.AngleDegrees) locks=$($o.UseWedges)"
        }
    }
    $p
}

foreach($t in @(2,3)){
    foreach($locks in @($false,$true)){
        foreach($angle in @(0,20,60)){$o=Options;$o.Thickness=$t;$o.AngleDegrees=$angle;$o.UseWedges=$locks;$o.UseLegTies=$true;$null=Verify $o}
        $o=Options;$o.Thickness=$t;$o.UseWedges=$locks;$o.UseLegTies=$true;$o.FloorMode=[Enum]::Parse($modeType,'Steps');$null=Verify $o
    }
}
$o=Options;$o.UseLegTies=$true;$o.Rows=1;$p=Verify $o
Check ($p.LegTies.Count-eq $(if($StemExtension-ge 8){1}else{2})) 'Shallow tray ties do not fit the actual stem lengths'
$o=Options;$o.UseLegTies=$true;$o.Columns=1;$p=Verify $o
$o=Options;$o.UseLegTies=$true;$o.UseWedges=$true;$p=Verify $o
Check ($p.LegTies.Count-eq 2) 'Normal tray needs front and rear connections'
$layout=$layoutType.GetMethod('Build').Invoke($null,@($p))
Check ($layout.Parts.Count-eq $p.Parts.Count) 'Cut layout omitted a tie or key'
foreach($placed in $layout.Parts){
    Check ($placed.Bounds.Left-ge 2.99-and $placed.Bounds.Top-ge 2.99) 'Cut part outside layout'
    foreach($other in $layout.Parts){
        if($placed.Number-ge $other.Number){continue}
        $grown=$placed.Geometry.GetWidenedPathGeometry([Windows.Media.Pen]::new([Windows.Media.Brushes]::Black,5.98),.001,[Windows.Media.ToleranceType]::Absolute)
        $a=[Windows.Media.Geometry]::Combine($grown,$other.Geometry,[Windows.Media.GeometryCombineMode]::Intersect,$null,.001,[Windows.Media.ToleranceType]::Absolute).GetArea()
        Check ($a-lt .005) 'Cutting clearance is less than 3 mm'
    }
}
New-Item -ItemType Directory -Path $OutputDirectory -Force|Out-Null
$folder=$outputType.GetMethod('Save').Invoke($null,@([string]$OutputDirectory,$p))
$meta=Get-Content -LiteralPath (Join-Path $folder 'parameters.json') -Raw|ConvertFrom-Json
Check ($meta.options.UseLegTies-and $meta.legTies.Count-eq 2) 'Saved kit forgot the lower connections'
Check (@($meta.wedges|Where-Object {$_.parent.StartsWith('leg-tie-')-and $null-eq $_.floor}).Count-eq 4) 'Tie keys incorrectly refer to a floor'
[xml]$cut=Get-Content -LiteralPath (Join-Path $folder '01-cut.svg') -Raw
Check ((Select-Xml -Xml $cut -XPath '//s:path' -Namespace @{s='http://www.w3.org/2000/svg'}).Count-eq $p.Parts.Count) 'SVG omitted the lower hardware'
$scene=[Activator]::CreateInstance($sceneType,$true);$scene.ShowSamples=$false;$scene.Set($p);$scene.Measure([Windows.Size]::new(1000,620));$scene.Arrange([Windows.Rect]::new(0,0,1000,620))
function Render([string]$name){
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($scene.RenderPng(1200)))
    $stream=[IO.File]::Create((Join-Path $OutputDirectory $name));try{$encoder.Save($stream)}finally{$stream.Dispose()}
}
$sceneType.GetField('_pitch',$flags).SetValue($scene,[double]15);$scene.Fit();Render 'tray-leg-ties-3d.png'
$scene.View(1);Render 'tray-leg-ties-front.png'
$tab=[Activator]::CreateInstance($tabType,[object[]]@([Action[string,bool]]{param($m,$e)}))
function Field([string]$name){$tabType.GetField($name,$flags).GetValue($tab)}
function Pump{
    $frame=[Windows.Threading.DispatcherFrame]::new();$timer=[Windows.Threading.DispatcherTimer]::new();$timer.Interval=[TimeSpan]::FromMilliseconds(650);$timer.Tag=$frame
    $timer.Add_Tick({param($sender,$eventArgs)$sender.Stop();$sender.Tag.Continue=$false});$timer.Start();[Windows.Threading.Dispatcher]::PushFrame($frame)
}
Check ((Field '_legTies').IsChecked) 'New trays start without anti-splay hardware'
Check ((Field '_pattern').LegTies.Count-eq 2) 'Default 3D contains no lower ties'
(Field '_legTies').IsChecked=$false;Check (-not (Field '_create').IsEnabled) 'Pending change exports old cuts';Pump
Check ((Field '_pattern').LegTies.Count-eq 0) 'Disabling ties leaves stale sockets'
(Field '_legTies').IsChecked=$true;Pump
Check ((Field '_scene').Assembly.Parts.Count-eq (Field '_pattern').Parts.Count) 'Re-enabling lost 3D hardware'
(Field '_timer').Stop()
Write-Output "Passed $checks lower-leg tie checks. Artifacts: $OutputDirectory"
