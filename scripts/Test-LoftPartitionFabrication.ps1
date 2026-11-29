[CmdletBinding()]
param([string]$AssemblyPath = '', [string]$OutputDirectory = '', [switch]$AutomaticOnly)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Xml.Linq, System.Web.Extensions
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $AssemblyPath) { $AssemblyPath = Join-Path $repo 'native\VanyaTools.Native\bin\x64\Release\net48\VanyaTools.Native.dll' }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo 'release\loft-patterns-qa' }
$a = [Reflection.Assembly]::LoadFrom($AssemblyPath)
$ot = $a.GetType('VanyaTools.Native.LoftPartitionOptions', $true)
$mt = $a.GetType('VanyaTools.Native.LoftPartitionModel', $true)
$ft = $a.GetType('VanyaTools.Native.LoftPartitionFabrication', $true)
$out = $a.GetType('VanyaTools.Native.LoftPartitionOutput', $true)
$flatOut = $a.GetType('VanyaTools.Native.LoftPartitionFlatOutput', $true)
$checks = 0
function Options { $o=[Activator]::CreateInstance($ot,$true);$o.AutoTopColumns=$false;$o.FitDoorToColumns=$false;$o.DoorX=1100;$o }
function Model($o) { $mt.GetMethod('Build').Invoke($null, @($o)) }
function Fabricate($m) { $ft.GetMethod('Build').Invoke($null, @($m)) }
function Check($value, [string]$message) { if (-not $value) { throw $message }; $script:checks++ }
function Near([double]$actual, [double]$expected, [double]$tol = .003) { Check ([Math]::Abs($actual - $expected) -lt $tol) "Expected $expected; got $actual" }
function Contains($g, [double]$x, [double]$y) {
    $magnified = [Windows.Media.GeometryGroup]::new(); $magnified.Transform = [Windows.Media.ScaleTransform]::new(100,100)
    $magnified.Children.Add($g)
    return $magnified.FillContains([Windows.Point]::new($x*100,$y*100), .01, [Windows.Media.ToleranceType]::Absolute)
}
function ReceiverV($member,$part,[double]$depth,[bool]$side,$o) {
    $z=$depth-$(if($member.Vertical){0}else{$o.HorizontalOffset})
    if($member.Orientation -eq 'rear'){ return $part.Section.FlangeAt($z,$side) }
    if($member.Orientation -eq 'wall-right' -or $member.Orientation -eq 'wall-top'){ $z=$part.Section.Face-$z }
    return $part.Section.WebAt($z)
}
function Reject($o) { $failed = $false; try { $null = Fabricate (Model $o) } catch { $failed = $true }; Check $failed ("Invalid fabrication accepted: " + ($o | ConvertTo-Json -Compress)) }
function Verify($f) {
    $m = $f.Model; $o = $m.Options; $parts = @{}; foreach ($p in $f.Parts) { $parts[$p.Id] = $p }
    Check ($f.Parts.Count -eq $m.Members.Count + $m.Cells.Count * 8) 'Part count mismatch'
    Check (@($f.Parts.Id | Select-Object -Unique).Count -eq $f.Parts.Count) 'Duplicate part IDs'
    foreach ($p in $f.Parts) {
        Check ($p.Geometry.GetArea() -gt 0) "Empty part $($p.Id)"
        Check ($p.Path -notmatch '\bNaN\b|Infinity') "Invalid path $($p.Id)"
        $parsed = [Windows.Media.Geometry]::Parse($p.Path)
        # SVG rounds coordinates to 0.0001 mm; on long strips its accumulated
        # area error scales with perimeter while fit tolerances stay unchanged.
        Near $parsed.GetArea() $p.Geometry.GetArea() ([Math]::Max(.05, $p.Geometry.GetArea()*.000002))
        Check (Contains $p.Geometry $p.Mark.X $p.Mark.Y) "Mark is outside material: $($p.Id)"
        foreach ($fig in $parsed.GetFlattenedPathGeometry().Figures) { Check $fig.IsClosed "Open contour: $($p.Id)" }
        foreach ($tab in $p.Tabs) { Check ([bool]($f.Connections | Where-Object TabId -eq $tab.Id)) "Unpaired tenon: $($tab.Id)" }
    }
    foreach ($b in $m.Beads) {
        $p = $parts[$b.Id]
        Check ($p.Tabs.Count -eq 3 -and $p.Bends.Count -eq 4) 'Bead must have a locator, two fixers and four ear hinges'
        Near $p.Bounds.Height ($b.Width + $o.BeadProjection)
        $cell = $m.Cells | Where-Object Id -eq $b.CellId
        if ($b.Vertical) { Near $b.Length ($cell.Height - 2*$b.Width - 2*$o.BeadCornerGap) }
        else { Near $b.Length ($cell.Width - 2*$o.BeadCornerGap) }
    }
    # Independent fit test through the receiving metal thickness during the
    # complete insert-high / slide-down movement. Both source and target are
    # sampled from their FINAL exported 2D geometry, not just the feature list.
    foreach ($j in @($f.Connections | Where-Object Kind -Like 'frame-*')) {
        $source = $parts[$j.Source]; $target = $parts[$j.Target]
        $beam = $m.Members | Where-Object Id -eq $j.Source
        $post = $m.Members | Where-Object Id -eq $j.Target
        foreach ($travel in @(0.0, ($o.JointTravel/2), $o.JointTravel)) {
            foreach ($penetration in @(.3, ($o.SheetThickness/2), ($o.SheetThickness-.3))) {
                $uSource = if ($j.AtEnd) { $source.Length + $penetration } else { -$penetration }
                if ($j.Kind -eq 'frame-web') {
                    foreach ($h in @(($j.TabLevel+.2), ($j.TabLevel+$o.JointTravel+.3), ($j.TabLevel+$j.Span/2), ($j.TabLevel+$j.Span-.2))) {
                        $vSource = $j.SourceOrigin+$j.SourceSlope*$h
                        if (-not (Contains $source.Geometry $uSource $vSource)) { continue }
                        foreach ($zOffset in @(-.7,0,.7)) {
                            $vTarget = ReceiverV $post $target ($j.Depth+$zOffset) $j.TargetRightOrTop $o
                            $uTarget = $beam.Y + $h + $travel - $post.Y
                            Check (-not (Contains $target.Geometry $uTarget $vTarget)) "Web interference: $($j.Id), drop=$travel, h=$h"
                        }
                    }
                } else {
                    foreach ($depthOffset in @((-$j.Span/2+.3), (-$o.JointPinWidth/2-.3), 0, ($o.JointPinWidth/2+.3), ($j.Span/2-.3))) {
                        $z = $j.Depth+$depthOffset
                        $vSource = $j.SourceOrigin+$j.SourceSlope*$z
                        if (-not (Contains $source.Geometry $uSource $vSource)) { continue }
                        $vTarget = ReceiverV $post $target $z $j.TargetRightOrTop $o
                        foreach ($skin in @(.3, ($o.SheetThickness-.3))) {
                            $uTarget = $beam.Y + $j.TabLevel + $skin + $travel - $post.Y
                            Check (-not (Contains $target.Geometry $uTarget $vTarget)) "Flange interference: $($j.Id), drop=$travel, depth=$z"
                        }
                    }
                    # Tongue exists at final level and the protruding tip has
                    # metal behind it: this is an actual hook, not a loose slot.
                    $uTip = if ($j.AtEnd) { $source.Length+$o.JointProjection-.3 } else { -$o.JointProjection+.3 }
                    $vTip = $j.SourceOrigin+$j.SourceSlope*$j.Depth
                    Check (Contains $source.Geometry $uTip $vTip) "Missing hook tip: $($j.Id)"
                    $vPin = ReceiverV $post $target $j.Depth $j.TargetRightOrTop $o
                    Check (Contains $target.Geometry ($beam.Y+$j.TabLevel+$o.SheetThickness/2-$post.Y) $vPin) "Missing capture tongue: $($j.Id)"
                }
            }
        }
    }
    foreach ($j in @($f.Connections | Where-Object Kind -Like 'bead-*')) {
        $target = $parts[$j.Target]; $receiverMember = $m.Members | Where-Object Id -eq $j.Target
        $v = ReceiverV $receiverMember $target $j.Depth $j.TargetRightOrTop $o
        foreach ($u in @(($j.Position-$j.Span/2+.1), $j.Position, ($j.Position+$j.Span/2-.1))) {
            Check (-not (Contains $target.Geometry $u $v)) "Bead slot too narrow: $($j.Id)"
        }
    }
    foreach ($j in @($f.Connections | Where-Object Kind -eq 'post-locator')) {
        $target = $parts[$j.Target]
        foreach ($offset in @((-$j.Span/2+.2),0,($j.Span/2-.2))) {
            $receiverMember=$m.Members | Where-Object Id -eq $j.Target
            $v = ReceiverV $receiverMember $target ($j.Depth+$offset) $true $o
            foreach ($skin in @(-.7,0,.7)) {
                Check (-not (Contains $target.Geometry ($j.Position+$skin) $v)) "Short post locator interference: $($j.Id)"
            }
        }
    }
}
$o = Options; $m = Model $o; $f = Fabricate $m
Check ($m.Beads.Count -eq 144 -and $f.Parts.Count -eq 174) 'Default kit incomplete'
Near ($f.Parts | Where-Object Id -eq 'V-L').Section.Width (120 - 2*(8 - [Math]::PI/2*2.8))
Near ($m.Glass | Select-Object -First 1).Width 486
Near ($m.Glass | Select-Object -First 1).Height 583.5
Near ($m.Beads | Where-Object { -not $_.Rear } | Select-Object -First 1).DepthCenter 16
Near ($m.Beads | Where-Object Rear | Select-Object -First 1).DepthCenter 24
Near $o.BeadWidth 5; Near $o.RearBeadWidth 5
Check (($f.Parts | Where-Object Id -eq 'BF-L-01-01-B').MarkCode -eq ($f.Parts | Where-Object Id -eq 'BR-L-01-01-B').MarkCode) 'Identical front/rear strips have different codes'
Check ($f.Groups.Count -lt $f.Parts.Count) 'No identical parts were grouped'
Check ($f.MountHoles.Count -gt 0) 'Missing perimeter mounting holes'
foreach($hole in $f.MountHoles){
    $member=$m.Members | Where-Object Id -eq $hole.PartId
    Check ($member.Orientation -ne 'rear') 'Mount hole added to internal profile'
    Near $hole.Diameter 8
}
if(-not $AutomaticOnly){Verify $f}
$automatic=[Activator]::CreateInstance($ot,$true);Verify (Fabricate (Model $automatic))
foreach($columns in @(8,10)){$automatic=[Activator]::CreateInstance($ot,$true);$automatic.TotalColumns=$columns;Verify (Fabricate (Model $automatic))}
foreach ($configuration in @('left','right','transom','glass3','no-door') | Where-Object {-not $AutomaticOnly}) {
    $o = Options
    switch ($configuration) {
        left { $o.DoorX=0; $o.AlignTopRowWithDoor=$true }
        right { $o.DoorX=2200 }
        transom { $o.TopColumns=3; $o.TopRows=2 }
        glass3 { $o.GlassThickness=3; $o.KFactor=.35; $o.BendRadius=2.5 }
        no-door { $o.DoorEnabled=$false }
    }
    Verify (Fabricate (Model $o))
}
$o = Options; $o.JointTravel=1; Reject $o
$o = Options; $o.BendRadius=8; Reject $o
$o = Options; $o.GlassThickness=20; Reject $o
$o = Options; $o.BeadEarWidth=.5; Reject $o
$o = Options; $o.HorizontalOffset=0; Reject $o
$o = Options; $o.BeadEndInset=240; Reject $o
$o = Options; $o.BeadWidth=3; $o.RearBeadWidth=3; $o.GlassEdgeGap=.5; $o.JointTravel=10; $o.BeadEndInset=7; Reject $o
$o = Options; $o.GlassEdgeGap=6; Reject $o
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$o=[Activator]::CreateInstance($ot,$true); $m=Model $o; $f=Fabricate $m
$folder = $out.GetMethod('Save').Invoke($null,@([string]$OutputDirectory,$m))
[xml]$cut = [IO.File]::ReadAllText((Join-Path $folder '04-cut-frame.svg'))
$ns=@{s='http://www.w3.org/2000/svg'}
Check ((Select-Xml -Xml $cut -XPath '//s:text' -Namespace $ns).Count -eq 0) 'Cut file contains text'
Check ((Select-Xml -Xml $cut -XPath '//s:path' -Namespace $ns).Count -eq 30) 'Frame cut map incomplete'
[xml]$beads = [IO.File]::ReadAllText((Join-Path $folder '05-cut-beads.svg'))
Check ((Select-Xml -Xml $beads -XPath '//s:path' -Namespace $ns).Count -eq 144) 'Bead cut map incomplete'
Check ((Get-ChildItem -LiteralPath (Join-Path $folder 'parts-cut') -Filter '*.svg').Count -eq $f.Groups.Count) 'Unique cut-file count mismatch'
Check ((Get-ChildItem -LiteralPath (Join-Path $folder 'parts-tech') -Filter '*.svg').Count -eq $f.Groups.Count) 'Unique technical-file count mismatch'
Check (Test-Path -LiteralPath (Join-Path $folder '12-test-cut.svg')) 'Missing test coupons'
$json = [IO.File]::ReadAllText((Join-Path $folder 'model.json')) | ConvertFrom-Json
Check ($json.schema -eq 4 -and $json.flatParts.Count -eq 174 -and $json.beads.Count -eq 144) 'Manifest is incomplete'
Check ($json.partTypes.Count -eq $f.Groups.Count) 'Missing grouped parts'
Check ((Test-Path -LiteralPath (Join-Path $folder 'nest\sheet-01-cut.svg'))) 'Missing dense sheet layout'
Check ($json.connections.Count -eq $f.Connections.Count) 'Missing mating information'
$loaded = $out.GetMethod('Load').Invoke($null,@([string](Join-Path $folder 'model.json')))
Near $loaded.RearBeadWidth 5; Near $loaded.JointTravel 3.5; Near $loaded.GlassThickness 4
Check $loaded.PerimeterWallFacing 'Perimeter orientation lost on load'
Check ($loaded.AutoTopColumns -and $loaded.FitDoorToColumns) 'Automatic transom fitting lost on load'
[IO.File]::WriteAllText((Join-Path $OutputDirectory 'latest-kit.txt'),[string]$folder)
Write-Output "Passed $checks fabrication checks. Kit: $folder"
