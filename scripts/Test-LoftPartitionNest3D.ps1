[CmdletBinding()]
param([string]$AssemblyPath = '', [string]$OutputDirectory = '')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$repo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if(-not $AssemblyPath){$AssemblyPath=Join-Path $repo 'native\VanyaTools.Native\bin\x64\Release\net48\VanyaTools.Native.dll'}
if(-not $OutputDirectory){$OutputDirectory=Join-Path $repo 'release\loft-nest-3d-qa'}
$a=[Reflection.Assembly]::LoadFrom($AssemblyPath)
$o=[Activator]::CreateInstance($a.GetType('VanyaTools.Native.LoftPartitionOptions'),$true)
$m=$a.GetType('VanyaTools.Native.LoftPartitionModel').GetMethod('Build').Invoke($null,@($o))
$f=$a.GetType('VanyaTools.Native.LoftPartitionFabrication').GetMethod('Build').Invoke($null,@($m))
$nest=$a.GetType('VanyaTools.Native.LoftNestLayout').GetMethod('Build').Invoke($null,@($f,$f.Parts))
$checks=0
function Check($v,[string]$message){if(-not $v){throw $message};$script:checks++}
$geometryType=$a.GetType('VanyaTools.Native.LoftFlatGeometry')
function Combine($x,$y,$mode){$geometryType.GetMethod('Combine').Invoke($null,@($x,$y,$mode))}
Check (($nest.Sheets | ForEach-Object {$_.Placements.Count} | Measure-Object -Sum).Sum -eq 174) 'Nesting lost parts'
Check ($nest.PairedStrips -gt 0) 'Opposite strip nesting unused'
foreach($sheet in $nest.Sheets){
    $shapes=@();$expanded=@()
    foreach($p in $sheet.Placements){
        $b=$p.Bounds
        Check ($b.Left -ge $o.NestMargin-.01 -and $b.Right -le $sheet.Width-$o.NestMargin+.01 -and $b.Top -ge $o.NestMargin-.01 -and $b.Bottom -le $sheet.Height-$o.NestMargin+.01) 'Part outside sheet margin'
        $g=$p.Part.Geometry.Clone();$g.Transform=[Windows.Media.MatrixTransform]::new($p.Transform);$g=$g.GetFlattenedPathGeometry(.001,[Windows.Media.ToleranceType]::Absolute)
        $band=$g.GetWidenedPathGeometry([Windows.Media.Pen]::new([Windows.Media.Brushes]::Black,2*($o.NestGap-.02)),.01,[Windows.Media.ToleranceType]::Absolute)
        $expanded+=,(Combine $g $band ([Windows.Media.GeometryCombineMode]::Union));$shapes+=,$g
    }
    for($i=0;$i -lt $shapes.Count;$i++){for($j=$i+1;$j -lt $shapes.Count;$j++){
        if(-not $expanded[$i].Bounds.IntersectsWith($shapes[$j].Bounds)){continue}
        $overlap=Combine $expanded[$i] $shapes[$j] ([Windows.Media.GeometryCombineMode]::Intersect)
        Check ($overlap.GetArea() -lt .003) "Nesting clearance violated: $($sheet.Placements[$i].Part.Id) / $($sheet.Placements[$j].Part.Id)"
    }}
}
$sceneType=$a.GetType('VanyaTools.Native.LoftPartitionScene')
$scene=$sceneType.GetMethod('Build').Invoke($null,@($o,$true))
Check ($scene.Items.Count -eq 192) '3D scene missing parts or glass'
foreach($item in $scene.Items){
    Check ($item.Mesh.IsFrozen -and $item.Mesh.TriangleIndices.Count -gt 0) "Invalid mesh $($item.Id)"
    foreach($p in $item.Mesh.Positions){Check (-not [double]::IsNaN($p.X) -and -not [double]::IsInfinity($p.Y) -and -not [double]::IsNaN($p.Z)) 'Non-finite mesh vertex'}
}
# Surface coordinate checks: outward-opening perimeter webs on inner edges.
$point=$sceneType.GetMethod('FramePoint')
$zone=if($m.Members | Where-Object Id -eq 'L-H01-00'){'L'}else{'R'}
foreach($id in @('V-L','V-R',($zone+'-H01-00'),($zone+'-H01-04'))){
    $member=$m.Members | Where-Object Id -eq $id;$part=$f.Parts | Where-Object Id -eq $id
    $p=$point.Invoke($null,@($member.PSObject.BaseObject,$part.Section.PSObject.BaseObject,$o,[double]100,[double]($part.Section.Width/2),[double]0))
    switch($member.Orientation){
        'wall-left' {Check ([Math]::Abs($p.X-($member.X+$member.Width-$o.SheetThickness/2)) -lt .01) 'Left perimeter not open toward wall'}
        'wall-right' {Check ([Math]::Abs($p.X-($member.X+$o.SheetThickness/2)) -lt .01) 'Right perimeter not open toward wall'}
        'wall-bottom' {Check ([Math]::Abs($p.Y-($member.Y+$member.Height-$o.SheetThickness/2)) -lt .01) 'Bottom perimeter not open toward floor'}
        'wall-top' {Check ([Math]::Abs($p.Y-($member.Y+$o.SheetThickness/2)) -lt .01) 'Top perimeter not open toward ceiling'}
    }
}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$info=@{parts=$f.Parts.Count;types=$f.Groups.Count;sheets=$nest.Sheets.Count;pairedStrips=$nest.PairedStrips;mountHoles=$f.MountHoles.Count;meshes=$scene.Items.Count;triangles=($scene.Items | ForEach-Object {$_.Mesh.TriangleIndices.Count/3} | Measure-Object -Sum).Sum}
[IO.File]::WriteAllText((Join-Path $OutputDirectory 'summary.json'),($info | ConvertTo-Json))
Write-Output "Passed $checks nest/3D checks. $($info | ConvertTo-Json -Compress)"
