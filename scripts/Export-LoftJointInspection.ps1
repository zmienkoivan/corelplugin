[CmdletBinding()]
param([string]$ModelFile = '', [string]$AssemblyPath = '', [string]$OutputDirectory = '')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase,System.Web.Extensions
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $AssemblyPath) { $AssemblyPath = Join-Path $repo 'addon\VanyaToolsNative\VanyaTools.Native.dll' }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo 'release\loft-joint-inspection' }
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$assembly = [Reflection.Assembly]::LoadFrom($AssemblyPath)
$outputType = $assembly.GetType('VanyaTools.Native.LoftPartitionOutput',$true)
$modelType = $assembly.GetType('VanyaTools.Native.LoftPartitionModel',$true)
$factory = $assembly.GetType('VanyaTools.Native.LoftPartitionFabrication',$true)
$geometryType = $assembly.GetType('VanyaTools.Native.LoftFlatGeometry',$true)
$options = if ($ModelFile) { $outputType.GetMethod('Load').Invoke($null,@([string]$ModelFile)) } else { [Activator]::CreateInstance($assembly.GetType('VanyaTools.Native.LoftPartitionOptions'),$true) }
$model = $modelType.GetMethod('Build').Invoke($null,@($options))
$fabrication = $factory.GetMethod('Build').Invoke($null,@($model))
$byId = @{}; foreach ($p in $fabrication.Parts) { $byId[$p.Id]=$p }
function Bounds($r) { @{x=$r.X;y=$r.Y;width=$r.Width;height=$r.Height} }
function Shape($g) {
    @{path=$geometryType.GetMethod('Path').Invoke($null,@($g)); bounds=(Bounds $g.Bounds)}
}
function Intersect($a,$b) { $geometryType.GetMethod('Combine').Invoke($null,@($a,$b,[Windows.Media.GeometryCombineMode]::Intersect)) }
function Exclude($a,$b) { $geometryType.GetMethod('Combine').Invoke($null,@($a,$b,[Windows.Media.GeometryCombineMode]::Exclude)) }
function Crop($p,[double]$u1,[double]$u2,[double]$v1,[double]$v2) {
    Shape (Intersect $p.Geometry ([Windows.Media.RectangleGeometry]::new([Windows.Rect]::new($u1,$v1,$u2-$u1,$v2-$v1))))
}
function Section($s) { @{width=$s.Width;bend1=$s.Bend1;bend2=$s.Bend2;face=$s.Face;depth=$s.Depth;flange=$s.Flange;web=$s.Web;allowance=$s.Allowance} }
$zone=if($model.Members | Where-Object Id -eq 'L-H02-01'){'L'}else{'R'}
$rail = $model.Members | Where-Object Id -eq ($zone+'-H02-01')
if (-not $rail) { throw 'Inspection example requires a side zone with two columns and at least two rows.' }
$post = $model.Members | Where-Object Id -eq $rail.StartSupport
$rp=$byId[$rail.Id]; $pp=$byId[$post.Id]
$origin = $rail.Y-$post.Y
$joints=@()
foreach ($j in @($fabrication.Connections | Where-Object { $_.Source -eq $rail.Id -and $_.Target -eq $post.Id -and -not $_.AtEnd })) {
    $tab = $rp.Tabs | Where-Object Id -eq $j.TabId
    $slot = $pp.Cuts | Where-Object Id -eq $j.SlotId
    $letter = if ($j.Kind -eq 'frame-web') {'B'} elseif ($j.TabLevel -gt 0) {'C'} else {'A'}
    $windowId = $j.Id + $(if ($letter -eq 'B') {'-notch'} else {'-window'})
    $window = $rp.Cuts | Where-Object Id -eq $windowId
    $pin = Exclude ([Windows.Media.RectangleGeometry]::new($slot.Shape.Bounds)) $slot.Shape
    $joints += @{letter=$letter;kind=$j.Kind;id=$j.Id;tab=(Shape $tab.Shape);slot=(Shape $slot.Shape);window=(Shape $window.Shape);
        detail=(Crop $rp (-$options.JointProjection) 4 ($tab.Shape.Bounds.Top-3) ($tab.Shape.Bounds.Bottom+3));
        pinBounds= $(if ($pin.IsEmpty() -or $pin.GetArea() -lt .001) {$null} else {Bounds $pin.Bounds});
        lowY=$slot.Shape.Bounds.Left-$origin;highY=$slot.Shape.Bounds.Right-$origin;depth=$j.Depth}
}
$bead = $model.Beads | Where-Object Id -eq ('BF-'+$zone+'-02-02-B')
if (-not $bead -or $bead.HostId -ne $rail.Id) { throw 'Expected bead is not attached to selected rail.' }
$bp=$byId[$bead.Id]
$bj=@($fabrication.Connections | Where-Object Source -eq $bead.Id | Sort-Object Position)
$axes=@(); foreach ($j in $bj) {
    $tab = $bp.Tabs | Where-Object Id -eq $j.TabId; $slot=$rp.Cuts | Where-Object Id -eq $j.SlotId
    $axes += @{kind=$j.Kind;source=$tab.Shape.Bounds.X+$tab.Shape.Bounds.Width/2;receiver=$j.Position;tab=(Shape $tab.Shape);slot=(Shape $slot.Shape)}
}
$shift=$axes[0].receiver-$axes[0].source
$slotV=$axes[1].slot.bounds.y+$axes[1].slot.bounds.height/2
$segments=@(); foreach ($range in @(@(0,44),@(($bead.Length/2-14),($bead.Length/2+14)),@(($bead.Length-44),$bead.Length))) {
    $segments += @{start=$range[0];finish=$range[1];bead=(Crop $bp $range[0] $range[1] (-$options.BeadProjection) $bead.Width);
        receiver=(Crop $rp ($range[0]+$shift) ($range[1]+$shift) ($slotV-5) ($slotV+5))}
}
$data=@{version=$assembly.GetName().Version.ToString();options=$options;frame=@{railId=$rail.Id;postId=$post.Id;origin=$origin;
    railSection=(Section $rp.Section);postSection=(Section $pp.Section);joints=$joints;
    post=(Crop $pp ($origin-18) ($origin+$rail.Height+$options.JointTravel+18) 0 $pp.Section.Width);
    postLow=$origin-18;postHigh=$origin+$rail.Height+$options.JointTravel+18;
    rail=(Crop $rp (-$options.JointProjection) 34 0 $rp.Section.Width)};
    bead=@{id=$bead.Id;hostId=$bead.HostId;length=$bead.Length;width=$bead.Width;depth=$bead.DepthCenter;shift=$shift;slotV=$slotV;axes=$axes;segments=$segments;
        bends=@($bp.Bends | ForEach-Object { @{x1=$_.A.X;y1=$_.A.Y;x2=$_.B.X;y2=$_.B.Y} });
        fixer=(Crop $bp ($options.BeadEndInset-10) ($options.BeadEndInset+10) (-$options.BeadProjection) 8);
        locator=(Crop $bp ($bead.Length/2-7) ($bead.Length/2+7) (-$options.BeadLocatorProjection) 7)}}
$json = ConvertTo-Json -InputObject $data -Depth 15
[IO.File]::WriteAllText((Join-Path $OutputDirectory 'geometry.json'),$json,[Text.UTF8Encoding]::new($false))
Write-Output "Exact geometry exported: $OutputDirectory"
