[CmdletBinding()]
param([string]$OutputDirectory=(Join-Path $env:TEMP 'VanyaTraySideTabChecks'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$repo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$assembly=[Reflection.Assembly]::LoadFrom((Join-Path $repo 'native\VanyaTools.Native\bin\x64\Release\net48\VanyaTools.Native.dll'))
$optionsType=$assembly.GetType('VanyaTools.Native.AcrylicTrayOptions',$true)
$patternType=$assembly.GetType('VanyaTools.Native.AcrylicTrayPattern',$true)
$sceneType=$assembly.GetType('VanyaTools.Native.AcrylicTrayScene',$true)
$modeType=$assembly.GetType('VanyaTools.Native.AcrylicTrayFloorMode',$true)
$flags=[Reflection.BindingFlags]'Instance,Public,NonPublic'
$checks=0
function Check($ok,[string]$message){if(-not $ok){throw $message};$script:checks++}
function Near([double]$a,[double]$b,[double]$e=.003){Check ([Math]::Abs($a-$b)-le $e) "Expected $b, got $a"}
function Options{[Activator]::CreateInstance($optionsType,$true)}
function Build($o){$patternType.GetMethod('Build').Invoke($null,@($o))}
function BottomAt($geometry,[double]$x){
    $flat=$geometry.GetFlattenedPathGeometry(.0001,[Windows.Media.ToleranceType]::Absolute);$best=[double]::NegativeInfinity
    foreach($figure in $flat.Figures){
        $points=@($figure.StartPoint);foreach($segment in $figure.Segments){if($segment-is [Windows.Media.LineSegment]){$points+= $segment.Point}elseif($segment-is [Windows.Media.PolyLineSegment]){$points+=@($segment.Points)}}
        for($k=0;$k-lt $points.Count;$k++){
            $a=$points[$k];$b=$points[($k+1)%$points.Count]
            if($null-ne $flat.Transform){$a=$flat.Transform.Transform($a);$b=$flat.Transform.Transform($b)}
            if($x-lt [Math]::Min($a.X,$b.X)-.00001-or $x-gt [Math]::Max($a.X,$b.X)+.00001){continue}
            if([Math]::Abs($b.X-$a.X)-lt .000001){$best=[Math]::Max($best,[Math]::Max($a.Y,$b.Y))}else{$best=[Math]::Max($best,($a.Y+($b.Y-$a.Y)*($x-$a.X)/($b.X-$a.X)))}
        }
    }
    $best
}
function Contains($g,[double]$x,[double]$y){
    $scaled=[Windows.Media.GeometryGroup]::new();$scaled.Transform=[Windows.Media.ScaleTransform]::new(100,100);$scaled.Children.Add($g)
    $scaled.FillContains([Windows.Point]::new(100*$x,100*$y),.001,[Windows.Media.ToleranceType]::Absolute)
}
function Verify($o){
    $p=Build $o;$side=$p.Parts|Where-Object Id -eq 'side-right';$t=$o.Thickness;$h=$p.SideTabHeight
    Check ($h-gt 0) 'Side tenon has no height'
    Check ($side.AssemblyGeometry.GetFlattenedPathGeometry().Figures.Count-eq 1+$p.Crosses.Count+$o.Rows+$p.LegTies.Count) 'A receiving slot opens through the side edge or merges with another slot'
    for($i=0;$i-lt $p.Crosses.Count;$i++){
        $cross=$p.Crosses[$i];$panel=$p.Parts|Where-Object Id -eq "cross-$($i+1)"
        $bottom=$p.SideTabBottom($cross);$middle=$bottom+$h/2
        Near $middle ($p.Floors[$cross.FloorIndex].Top($cross.Y)+$o.BoardHeight/2)
        foreach($fraction in @(.05,.5,.95)){
            $z=$bottom+$h*$fraction
            foreach($x in @(($t*-.95),($t*-.05),($p.InnerWidth+$t*.05),($p.InnerWidth+$t*.95))){Check (Contains $panel.AssemblyGeometry $x (-$z)) 'The wider side tenon is missing material'}
            foreach($y in @(($cross.Y-$t*.499),$cross.Y,($cross.Y+$t*.499))){Check (-not (Contains $side.AssemblyGeometry $y (-$z))) 'Side tenon intersects its receiving slot'}
        }
        Check (-not (Contains $panel.AssemblyGeometry ($p.InnerWidth+$t/2) (-$bottom+.1))) 'Side tab is not bounded below'
        Check (-not (Contains $panel.AssemblyGeometry ($p.InnerWidth+$t/2) (-$bottom-$h-.1))) 'Side tab is not bounded above'
        Check (Contains $side.AssemblyGeometry $cross.Y (-$bottom+$o.SlotClearance/2+.1)) 'Missing material below side socket'
        Check (Contains $side.AssemblyGeometry $cross.Y (-$bottom-$h-$o.SlotClearance/2-.1)) 'Missing material above side socket'
    }
    $p
}
foreach($t in @(2,3)){
    foreach($angle in @(0,20,60)){
        foreach($locks in @($false,$true)){
            foreach($ties in @($false,$true)){$o=Options;$o.Thickness=$t;$o.AngleDegrees=$angle;$o.UseWedges=$locks;$o.UseLegTies=$ties;$null=Verify $o}
        }
    }
}
$o=Options;$o.UseLegTies=$true;$o.FloorMode=[Enum]::Parse($modeType,'Steps');$null=Verify $o
$o=Options;$o.DecorativeSides=$false;$null=Verify $o
$o=Options;$o.BoardHeight=30;$o.RearWallHeight=30;$p=Verify $o;Near $p.SideTabHeight 10
foreach($angle in @(0,20,60)){foreach($locks in @($false,$true)){
    $o=Options;$o.AngleDegrees=$angle;$o.UseWedges=$locks;$o.UseLegTies=$true;$before=Build $o
    $o.WedgeStemExtension=8;$after=Verify $o
    Near $after.SideTabHeight $before.SideTabHeight
    for($i=0;$i-lt $after.Crosses.Count;$i++){
        $id="cross-$($i+1)";$a=$after.Parts|Where-Object Id -eq $id;$b=$before.Parts|Where-Object Id -eq $id
        Near ($a.AssemblyBounds.Width-$b.AssemblyBounds.Width) 0
        Near (($a.AssemblyBounds.Bottom+$after.Crosses[$i].Bottom)-($b.AssemblyBounds.Bottom+$before.Crosses[$i].Bottom)) 0
        Near $a.AssemblyBounds.Left (-$o.Thickness)
    }
    $a=$after.Parts|Where-Object Kind -eq 'long'|Select-Object -First 1;$b=$before.Parts|Where-Object Kind -eq 'long'|Select-Object -First 1
    $tabY=$after.Floors[0].StartY+$after.Margin+$o.Thickness+$o.CellDepth/2
    Near (((BottomAt $a.AssemblyGeometry $tabY)+$after.Floors[0].FrontZ)-((BottomAt $b.AssemblyGeometry $tabY)+$before.Floors[0].FrontZ)) 0
    for($i=0;$i-lt $after.Floors.Count;$i++){
        $id="floor-$($i+1)";$a=$after.Parts|Where-Object Id -eq $id;$b=$before.Parts|Where-Object Id -eq $id
        Near ($a.AssemblyBounds.Width-$b.AssemblyBounds.Width) 0
        Check ($after.Floors[$i].Slots.Count-eq $before.Floors[$i].Slots.Count) 'Extension changed the receiving slots'
        for($k=0;$k-lt $after.Floors[$i].Slots.Count;$k++){Check ($after.Floors[$i].Slots[$k]-eq $before.Floors[$i].Slots[$k]) 'Stem extension enlarged a floor slot'}
    }
    foreach($tie in $after.LegTies){$a=$after.Parts|Where-Object Id -eq $tie.Id;$b=$before.Parts|Where-Object Id -eq $tie.Id;Near ($a.Width-$b.Width) 0;Near $a.Height $b.Height}
    foreach($key in $after.Wedges){
        $original=$before.Wedges|Where-Object Id -eq $key.Id
        Near ($key.StemLength-$original.StemLength) 8
        Near ($key.Shape.Bounds.Width-$original.Shape.Bounds.Width) 8
        Near $key.HeadWidth $original.HeadWidth;Near $key.HeadLength $original.HeadLength
        Check ($key.GripOpening.Bounds-eq $original.GripOpening.Bounds) 'Stem extension changed the head grip'
        Near $key.Opening.Bounds.Width $original.Opening.Bounds.Width;Near $key.Opening.Bounds.Height $original.Opening.Bounds.Height
    }

}}
$o=Options;$o.UseLegTies=$true;$o.UseWedges=$true;$o.WedgeStemExtension=8;$p=Verify $o
Check ($null-eq $optionsType.GetProperty('ExtraTenonLength')) 'Incorrect structural extension option survived'
Near ($p.Wedges|Where-Object Side|Select-Object -First 1).StemLength 13.4
Check ($p.SideTabHeight-ge 7.5-and $p.SideTabHeight-lt 8) 'Default socket is still the old 3 mm nub'
New-Item -ItemType Directory -Path $OutputDirectory -Force|Out-Null
$exportType=$assembly.GetType('VanyaTools.Native.AcrylicTrayOutput',$true)
$saved=$exportType.GetMethod('Save').Invoke($null,@([string]$OutputDirectory,$p))
$meta=Get-Content -LiteralPath (Join-Path $saved 'parameters.json') -Raw|ConvertFrom-Json
Near $meta.options.WedgeStemExtension 8
Near ($meta.wedges|Where-Object side|Select-Object -First 1).stemLengthMm 13.4
$scene=[Activator]::CreateInstance($sceneType,$true);$scene.ShowSamples=$false;$scene.Set($p);$scene.Measure([Windows.Size]::new(1000,620));$scene.Arrange([Windows.Rect]::new(0,0,1000,620))
function Render([string]$name){
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($scene.RenderPng(1200)))
    $stream=[IO.File]::Create((Join-Path $OutputDirectory $name));try{$encoder.Save($stream)}finally{$stream.Dispose()}
}
$sceneType.GetField('_pitch',$flags).SetValue($scene,[double]15);$scene.Fit();Render 'tray-larger-side-tabs.png'
$joint=$p.Crosses[1]
$sceneType.GetField('_target',$flags).SetValue($scene,[Windows.Media.Media3D.Point3D]::new(($p.InnerWidth+$o.Thickness/2),$joint.Y,($p.SideTabBottom($joint)+$p.SideTabHeight/2)))
$sceneType.GetField('_distance',$flags).SetValue($scene,[double]70)
$sceneType.GetField('_yaw',$flags).SetValue($scene,[double]-25)
$sceneType.GetField('_pitch',$flags).SetValue($scene,[double]15)
$sceneType.GetMethod('Camera',$flags).Invoke($scene,@())|Out-Null
Render 'side-tab-joint-detail.png'
Write-Output "Passed $checks larger side tenon checks. Default height: $($p.SideTabHeight) mm. Artifacts: $OutputDirectory"
