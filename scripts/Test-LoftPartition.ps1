[CmdletBinding()]
param([string]$OutputDirectory = '', [string]$AssemblyPath = '')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Xml.Linq, System.Web.Extensions
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo 'release\loft-partition-demo' }
if (-not $AssemblyPath) { $AssemblyPath = Join-Path $repo 'native\VanyaTools.Native\bin\x64\Release\net48\VanyaTools.Native.dll' }
$assembly = [Reflection.Assembly]::LoadFrom($AssemblyPath)
$optionsType = $assembly.GetType('VanyaTools.Native.LoftPartitionOptions', $true)
$modelType = $assembly.GetType('VanyaTools.Native.LoftPartitionModel', $true)
$outputType = $assembly.GetType('VanyaTools.Native.LoftPartitionOutput', $true)
$tabType = $assembly.GetType('VanyaTools.Native.LoftPartitionTab', $true)
$checks = 0
# Fixed-opening fixtures exercise manual dimensions independently of automatic fitting.
function Options { $o=[Activator]::CreateInstance($optionsType, $true); $o.AutoTopColumns=$false; $o.FitDoorToColumns=$false; $o.DoorX=1100; $o }
function Build($o) { $modelType.GetMethod('Build').Invoke($null, @($o)) }
function Check($value, [string]$message) { if (-not $value) { throw $message }; $script:checks++ }
function Near([double]$actual, [double]$expected) { Check ([Math]::Abs($actual - $expected) -lt 0.002) "Expected $expected, got $actual" }
function Reject($o) { $failed = $false; try { $null = Build $o } catch { $failed = $true }; Check $failed ("Invalid layout accepted: " + ($o | ConvertTo-Json -Compress)) }
function Verify($p) {
    $o = $p.Options
    $all = @($p.Members) + @($p.Cells)
    Check (@($all.Id | Select-Object -Unique).Count -eq $all.Count) 'Duplicate IDs'
    $area = 0.0
    foreach ($part in $all) {
        Check ($part.Width -gt 0 -and $part.Height -gt 0) 'Empty rectangle'
        Check ($part.X -ge -0.001 -and $part.Y -ge -0.001 -and $part.X + $part.Width -le $o.Width + 0.001 -and $part.Y + $part.Height -le $o.Height + 0.001) "Outside envelope: $($part.Id)"
        $area += $part.Width * $part.Height
    }
    if ($o.DoorEnabled) { $area += $o.DoorWidth * $o.DoorHeight; $all += [pscustomobject]@{ Id = 'DOOR'; Bounds = $p.Door } }
    Near $area ($o.Width * $o.Height)
    for ($i = 0; $i -lt $all.Count; $i++) {
        for ($j = $i + 1; $j -lt $all.Count; $j++) {
            $a = $all[$i].Bounds; $b = $all[$j].Bounds
            $overlapX = [Math]::Min($a.Right, $b.Right) - [Math]::Max($a.Left, $b.Left)
            $overlapY = [Math]::Min($a.Bottom, $b.Bottom) - [Math]::Max($a.Top, $b.Top)
            Check ($overlapX -lt 0.001 -or $overlapY -lt 0.001) "Collision: $($all[$i].Id) / $($all[$j].Id)"
        }
    }
    $byId = @{}; foreach ($m in $p.Members) { $byId[$m.Id] = $m }
    foreach ($wall in $p.WallSupports) { $byId[$wall.Id] = $wall }
    foreach ($c in $p.Cells) {
        $l = $byId[$c.Left]; $r = $byId[$c.Right]; $b = $byId[$c.Bottom]; $t = $byId[$c.Top]
        Check ($l -and $r -and $b -and $t) 'Missing boundary member'
        Near ($l.X + $l.Width) $c.X; Near $r.X ($c.X + $c.Width)
        Near ($b.Y + $b.Height) $c.Y; Near $t.Y ($c.Y + $c.Height)
        foreach ($side in @($l, $r)) { Check ($side.Y -le $c.Y + 0.001 -and $side.Y + $side.Height -ge $c.Y + $c.Height - 0.001) 'Short vertical cell boundary' }
        foreach ($rail in @($b, $t)) { Check ($rail.X -le $c.X + 0.001 -and $rail.X + $rail.Width -ge $c.X + $c.Width - 0.001) 'Short horizontal cell boundary' }
    }
    foreach ($m in @($p.Members | Where-Object { -not $_.Vertical })) {
        Near $m.X ($byId[$m.StartSupport].X + $byId[$m.StartSupport].Width)
        Near ($m.X + $m.Width) $byId[$m.EndSupport].X
    }
}
$p = Build (Options)
Check ($p.Cells.Count -eq 18 -and $p.Members.Count -eq 30) 'Unexpected default topology'
$side = $p.Cells | Where-Object Zone -eq L | Select-Object -First 1
Near $side.Width 490; Near $side.Height 587.5
$top = @($p.Cells | Where-Object Zone -eq T)
Check ($top.Count -eq 2) 'Default transom glass is not divided into vertical segments'
foreach($c in $top){Near $c.Width 380; Near $c.Height 440}
Near ($p.Members | Where-Object Id -eq 'H-D').Length 800
Check (($p.Members | Where-Object Id -eq 'T-V01').StartSupport -eq 'H-D') 'Transom divider does not stand on continuous header'
Verify $p
foreach($case in @('default','center','left','right','left-post','right-post','wide','eight','ten','whole-wall','no-door')){
    $automatic=[Activator]::CreateInstance($optionsType,$true)
    switch($case){
        left {$automatic.DoorX=0}
        center {$automatic.DoorX=1100}
        right {$automatic.DoorX=2200}
        left-post {$automatic.DoorX=40}
        right-post {$automatic.DoorX=2160}
        wide {$automatic.DoorWidth=1500;$automatic.RequestedDoorWidth=1500;$automatic.DoorX=750}
        eight {$automatic.TotalColumns=8}
        ten {$automatic.TotalColumns=10}
        whole-wall {$automatic.DoorWidth=3000;$automatic.RequestedDoorWidth=3000;$automatic.DoorX=0}
        no-door {$automatic.DoorEnabled=$false;$automatic.TotalColumns=10}
    }
    $fitted=Build $automatic;Verify $fitted
    $row=@($fitted.Cells | Where-Object Row -eq 1)
    foreach($c in $row){Near $c.Width $row[0].Width}
    Check ($row.Count -eq $automatic.TotalColumns) 'Global column count does not include transom and side columns'
    Check ($fitted.Options.AutoTopColumns -and $fitted.Options.FitDoorToColumns) 'Automatic fitting flags lost'
    Near (Build $fitted.Options).Options.DoorWidth $fitted.Options.DoorWidth
    if($case -eq 'default'){Near $fitted.Options.DoorWidth (2960.0/3);Near $fitted.Options.DoorX 0;Near $row[0].Width (1360.0/3)}
    if($case -eq 'center'){Near $fitted.Options.DoorWidth (2840.0/3);Near $fitted.Options.DoorX (3080.0/3)}
    if($case -eq 'eight'){Near $row[0].Width 330;Near $fitted.Options.DoorWidth 740;Check ($fitted.Options.TopColumns -eq 2) 'Eight-column door span wrong'}
    if($case -eq 'ten'){Near $row[0].Width 256;Near $fitted.Options.DoorWidth 888;Check ($fitted.Options.TopColumns -eq 3) 'Ten-column door span wrong'}
    if($case -eq 'left'){Near $fitted.Options.DoorX 0}
    if($case -eq 'right'){Near ($fitted.Options.DoorX+$fitted.Options.DoorWidth) 3000}
}
$automatic=[Activator]::CreateInstance($optionsType,$true);$automatic.FitDoorToColumns=$false
$fixed=Build $automatic;Near $fixed.Options.DoorWidth 800;Near $fixed.Options.DoorX 0;Check ($fixed.Options.TopColumns -eq 2) 'Automatic count without door resizing failed'
$automatic.LeftWidths='500 *';$automatic.FitDoorToColumns=$true;Reject $automatic
$o=Options; $o.TopColumns=1; Verify (Build $o)
$o=Options; $o.TopWidths='200 *'; $sizedTop=@((Build $o).Cells | Where-Object Zone -eq T); Near $sizedTop[0].Width 200; Near $sizedTop[1].Width 560
foreach ($offset in @(0, 40, 400, 1100, 1900, 2160, 2200)) { $o = Options; $o.DoorX = $offset; Verify (Build $o) }
foreach ($offset in @(0, 2200)) {
    $o = Options; $o.DoorX = $offset; $p = Build $o
    Check ($p.WallSupports.Count -eq 1) 'Missing wall support'
    $edgePost = $p.Members | Where-Object Id -eq $(if ($offset -eq 0) { 'V-L' } else { 'V-R' })
    Near $edgePost.Y 2030; Near $edgePost.Height 470
    $header = $p.Members | Where-Object Id -eq 'H-D'
    if ($offset -eq 0) { Check ($header.StartSupport -eq 'WALL-L') 'Left header is not connected to wall'; Near $p.Door.X 0 }
    else { Check ($header.EndSupport -eq 'WALL-R') 'Right header is not connected to wall'; Near $p.Door.Right 3000 }
}
$o = Options; $o.DoorWidth = 3000; $o.DoorX = 0; $p = Build $o; Verify $p
Check ($p.WallSupports.Count -eq 2) 'Door between both walls lost a support'
foreach ($offset in @(0, 1100, 2200)) {
    $o = Options; $o.DoorX = $offset; $o.AlignTopRowWithDoor = $true; $p = Build $o; Verify $p
    foreach ($c in @($p.Cells | Where-Object { $_.Zone -ne 'T' -and $_.Row -eq 4 })) { Near $c.Height 440; Near $c.Y 2030 }
}
$o = Options; $o.AlignTopRowWithDoor = $true; $o.TopRows = 2; $o.TopHeights = '150 *'; $p = Build $o; Verify $p
foreach ($c in @($p.Cells | Where-Object { $_.Zone -ne 'T' -and $_.Row -eq 4 })) { Near $c.Height 260; Near $c.Y 2210 }
$o = Options; $o.AlignTopRowWithDoor = $true; $o.RowHeights = '500 600 *'; $p = Build $o; Verify $p
Near ($p.Cells | Where-Object { $_.Zone -eq 'L' -and $_.Column -eq 1 -and $_.Row -eq 3 }).Height 810
$o = Options; $o.AlignTopRowWithDoor = $true; $o.Rows = 1; Reject $o
$o = Options; $o.DoorX = -1; Reject $o
$o = Options; $o.DoorX = 2201; Reject $o
$o = Options; $o.TopColumns = 3; $o.TopRows = 2; $p = Build $o; Verify $p
Check (@($p.Members | Where-Object Id -eq 'H-D').Count -eq 1) 'Door header was split'
foreach ($m in @($p.Members | Where-Object Id -Like 'T-V*')) { Near $m.Y 2030 }
$o = Options; $o.DoorEnabled = $false; $o.DoorX = [double]::NaN; $p = Build $o; Verify $p
Check ($p.Door.IsEmpty -and $p.Cells.Count -eq 8) 'Door-free layout wrong'
$o = Options; $o.LeftWidths = '500 *'; $o.RowHeights = '500 600 * 600'; $p = Build $o; Verify $p
Near ($p.Cells | Where-Object { $_.Zone -eq 'L' -and $_.Column -eq 2 -and $_.Row -eq 3 }).Width 480
Near ($p.Cells | Where-Object { $_.Zone -eq 'L' -and $_.Column -eq 2 -and $_.Row -eq 3 }).Height 650
$o = Options; $o.LeftWidths = '490,0;490'; Verify (Build $o)
$o = Options; $o.LeftWidths = '490 491'; Reject $o
$o = Options; $o.LeftWidths = '* *'; Reject $o
$o = Options; $o.LeftWidths = 'NaN *'; Reject $o
$o = Options; $o.DoorX = 60; Reject $o
$o = Options; $o.DoorHeight = 2480; Reject $o
$o = Options; $o.VerticalFace = 4; Reject $o
$o = Options; $o.Width = [double]::PositiveInfinity; Reject $o
$o = Options; $o.Rows = 0; Reject $o
$o = Options; $p = Build $o; $o.Width = 5000; Near $p.Options.Width 3000
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path
$folder = $outputType.GetMethod('Save').Invoke($null, @($OutputDirectory, $p))
$loaded = $outputType.GetMethod('Load').Invoke($null, @([string](Join-Path $folder 'model.json')))
Near $loaded.SheetThickness 2; Near $loaded.VerticalFace 40; Near $loaded.HorizontalFace 30
Verify (Build $loaded)
$bad = Join-Path $OutputDirectory 'wrong-product.json'
[IO.File]::WriteAllText($bad, '{"schema":1,"product":"other","options":{}}')
$failed = $false; try { $null = $outputType.GetMethod('Load').Invoke($null, @([string]$bad)) } catch { $failed = $true }
Check $failed 'Foreign model accepted'
[xml]$svg = Get-Content -LiteralPath (Join-Path $folder '01-assembly.svg') -Raw
Check ($svg.DocumentElement.width.EndsWith('mm')) 'SVG missing mm units'
Check (($svg.SelectNodes('//@*').Value -join ' ') -notmatch '\b(NaN|Infinity)\b') 'Invalid SVG coordinates'
Check (-not (Test-Path -LiteralPath (Join-Path $folder 'НЕ_ЗАВЕРШЕНО.txt'))) 'Incomplete export'
Check ((Import-Csv -LiteralPath (Join-Path $folder '02-members.csv') -Delimiter ';').Count -eq 30) 'Missing member rows'
Check ((Import-Csv -LiteralPath (Join-Path $folder '03-apertures.csv') -Delimiter ';').Count -eq 18) 'Missing aperture rows'

# Exercise the real form, including immediate stale-export prevention.
$tab = [Activator]::CreateInstance($tabType, [Reflection.BindingFlags]'Instance,Public,NonPublic', $null, @([Action[string,bool]]{param($m,$e)}), $null)
function Field([string]$name) { $tabType.GetField($name, [Reflection.BindingFlags]'Instance,NonPublic').GetValue($tab) }
function RefreshTab { $null = $tabType.GetMethod('Update', [Reflection.BindingFlags]'Instance,NonPublic').Invoke($tab, @()) }
Check ((Field '_draw').IsEnabled) 'Default form invalid'
$fields = Field '_fields'
Near ([double]$fields['DoorWidth'].Text) (2960.0/3)
Check ((Field '_autoTopColumns').IsChecked -and (Field '_fitDoor').IsChecked) 'Automatic transom defaults missing'
$fields['TotalColumns'].Text='8';RefreshTab;Near (Field '_model').Options.DoorWidth 740;Near (Field '_model').Cells[0].Width 330
$fields['TotalColumns'].Text='10';RefreshTab;Near (Field '_model').Options.DoorWidth 888;Near (Field '_model').Cells[0].Width 256
Near ([double]$fields['RequestedDoorWidth'].Text) 800;Near ([double]$fields['TopColumns'].Text) 3
$fields['TotalColumns'].Text='6';RefreshTab
(Field '_fitDoor').IsChecked=$false;RefreshTab;Near ([double]$fields['DoorWidth'].Text) 800;Near ([double]$fields['DoorX'].Text) 0
(Field '_fitDoor').IsChecked=$true;RefreshTab;Near ([double]$fields['DoorWidth'].Text) (2960.0/3)
(Field '_autoTopColumns').IsChecked=$false;(Field '_fitDoor').IsChecked=$false
$fields['DoorWidth'].Text='800';$fields['DoorX'].Text='1100';RefreshTab
Near ([double]$fields['TopColumns'].Text) 2
$topCounter=[Windows.Controls.Grid]$fields['TopColumns'].Parent
$topPlus=$topCounter.Children | Where-Object { $_ -is [Windows.Controls.Primitives.RepeatButton] -and $_.Content -eq '+' }
$topMinus=$topCounter.Children | Where-Object { $_ -is [Windows.Controls.Primitives.RepeatButton] -and $_.Content -eq '−' }
$topPlus.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent)); RefreshTab
Check (@((Field '_model').Cells | Where-Object Zone -eq T).Count -eq 3) 'Transom segment counter did not rebuild cells'
$topMinus.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent)); RefreshTab
$fields['SheetThickness'].Text = '2,0'; Check (-not (Field '_draw').IsEnabled) 'Stale drawing export still enabled'; RefreshTab
Check ((Field '_draw').IsEnabled) 'Decimal comma rejected'
$fields['LeftWidths'].Text = '* *'; RefreshTab; Check (-not (Field '_save').IsEnabled) 'Invalid widths can be saved'
$fields['LeftWidths'].Text = ''; RefreshTab
$fields['DoorX'].Text = 'bad'; RefreshTab; Check (-not (Field '_draw').IsEnabled) 'Bad door offset accepted'
(Field '_door').IsChecked = $false; RefreshTab; Check ((Field '_draw').IsEnabled) 'Inactive door invalidates form'
$fields['DoorX'].Text = '1100'; (Field '_door').IsChecked = $true; RefreshTab
Check ((Field '_draw').IsEnabled) 'Door restore failed'
(Field '_alignTop').IsChecked = $true; RefreshTab
Check ((Field '_draw').IsEnabled) 'Top alignment checkbox invalidates form'
$alignedModel = Field '_model'
Near ($alignedModel.Cells | Where-Object { $_.Zone -eq 'L' -and $_.Row -eq 4 } | Select-Object -First 1).Height 440
# Use the actual counter controls, including clamping and stale-export prevention.
$counter = [Windows.Controls.Grid]$fields['Rows'].Parent
$plus = $counter.Children | Where-Object { $_ -is [Windows.Controls.Primitives.RepeatButton] -and $_.Content -eq '+' }
$minus = $counter.Children | Where-Object { $_ -is [Windows.Controls.Primitives.RepeatButton] -and $_.Content -eq '−' }
Check ($plus -and $minus) 'Counter buttons missing'
$plus.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
Check ($fields['Rows'].Text -eq '5' -and -not (Field '_draw').IsEnabled) 'Plus counter did not invalidate pending drawing'
$minus.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent)); Near ([double]$fields['Rows'].Text) 4
$fields['Rows'].Text = '20'; $plus.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent)); Near ([double]$fields['Rows'].Text) 20
$fields['Rows'].Text = '1'; $minus.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent)); Near ([double]$fields['Rows'].Text) 1
$fields['Rows'].Text = '4'; RefreshTab
# Placement buttons now mean flush with the wall, not a 40 mm inset.
$position = $tabType.GetMethod('PositionDoor', [Reflection.BindingFlags]'Instance,NonPublic')
$position.Invoke($tab, @('Слева')); RefreshTab; Near ([double]$fields['DoorX'].Text) 0
Check ((Field '_draw').IsEnabled) 'Door flush left invalidates form'
$wallFolder = $outputType.GetMethod('Save').Invoke($null, @($OutputDirectory, (Field '_model')))
$wallPreview = (Field '_preview').Source
Copy-Item -LiteralPath (Join-Path $wallFolder '01-assembly.svg') -Destination (Join-Path $OutputDirectory 'wall-aligned.svg') -Force
Copy-Item -LiteralPath (Join-Path $wallFolder 'model.json') -Destination (Join-Path $OutputDirectory 'wall-aligned.json') -Force
$wallLoaded = $outputType.GetMethod('Load').Invoke($null, @([string](Join-Path $wallFolder 'model.json')))
Check $wallLoaded.AlignTopRowWithDoor 'Top alignment was not saved'; Near $wallLoaded.DoorX 0; Verify (Build $wallLoaded)
$position.Invoke($tab, @('Справа')); RefreshTab; Near ([double]$fields['DoorX'].Text) 2200
Check ((Field '_draw').IsEnabled) 'Door flush right invalidates form'
$position.Invoke($tab, @('По центру')); (Field '_alignTop').IsChecked = $false; RefreshTab
function Render($element, [int]$width, [int]$height, [string]$path) {
    $element.Measure([Windows.Size]::new($width, $height))
    $element.Arrange([Windows.Rect]::new(0, 0, $width, $height)); $element.UpdateLayout()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($width, $height, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($element)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new(); $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.File]::Create($path); try { $encoder.Save($stream) } finally { $stream.Dispose() }
}
$image = [Windows.Controls.Image]::new(); $image.Source = (Field '_preview').Source; $image.Stretch = 'Uniform'
Render $image 1200 1040 (Join-Path $OutputDirectory 'preview.png')
$wallImage = [Windows.Controls.Image]::new(); $wallImage.Source = $wallPreview; $wallImage.Stretch = 'Uniform'
Render $wallImage 1200 1040 (Join-Path $OutputDirectory 'wall-aligned-preview.png')
$tabHost = [Windows.Controls.Border]::new(); $tabHost.Background = [Windows.Media.Brushes]::White; $tabHost.Child = $tab
$themeType = $assembly.GetType('VanyaTools.Native.DockerTheme', $true)
$dark = $themeType.GetField('_dark', [Reflection.BindingFlags]'Static,NonPublic')
if ($dark) { $dark.SetValue($null, $false); $null = $themeType.GetMethod('Apply').Invoke($null, @($tabHost)) }
Render $tabHost 380 920 (Join-Path $OutputDirectory 'tab-preview.png')
# The preview, grid counters and primary actions stay fixed while only details scroll.
$settings = Field '_settingsScroll'
$preview = Field '_preview'
$sheetSettings = Field '_sheetSettings'
Check (-not $sheetSettings.IsExpanded) 'Sheet settings clutter the initial view'
function ExpandSections($node, [bool]$expanded) {
    if ($node -is [Windows.Controls.Expander]) { $node.IsExpanded = $expanded }
    if ($node -is [Windows.DependencyObject]) {
        foreach ($child in [Windows.LogicalTreeHelper]::GetChildren($node)) { ExpandSections $child $expanded }
    }
}
foreach ($size in @(@(380,920), @(280,520))) {
    Render $tabHost $size[0] $size[1] (Join-Path $OutputDirectory "tab-$($size[0])-top.png")
    $before = $preview.TranslatePoint([Windows.Point]::new(0,0), $tab)
    ExpandSections $settings.Content $true
    $tabHost.UpdateLayout(); $settings.ScrollToEnd(); $tabHost.UpdateLayout()
    Check ($settings.VerticalOffset -gt 0) 'Settings did not scroll in constrained viewport'
    $after = $preview.TranslatePoint([Windows.Point]::new(0,0), $tab)
    Near $before.X $after.X; Near $before.Y $after.Y
    Check ($preview.ActualHeight -ge 90) 'Pinned preview collapsed'
    foreach ($control in @($fields['TotalColumns'], $fields['Rows'], (Field '_threeD'), (Field '_draw'), (Field '_save'))) {
        $point = $control.TranslatePoint([Windows.Point]::new(0,0), $tab)
        Check ($point.Y -ge 0 -and $point.Y+$control.ActualHeight -le $tab.ActualHeight+.1) 'Quick controls outside viewport'
        $parent=$control.Parent
        while ($parent) { Check ($parent -ne $settings) 'Quick control scrolls with details'; $parent=[Windows.LogicalTreeHelper]::GetParent($parent) }
    }
    Render $tabHost $size[0] $size[1] (Join-Path $OutputDirectory "tab-$($size[0])-scrolled.png")
    ExpandSections $settings.Content $false
    $settings.ScrollToTop(); $tabHost.UpdateLayout()
    $sheetSettings.IsExpanded=$true
    Render $tabHost $size[0] $size[1] (Join-Path $OutputDirectory "tab-$($size[0])-sheet.png")
    Check ($preview.ActualHeight -ge 90) 'Opening sheet controls hides the preview'
    foreach ($control in @($fields['NestSheetWidth'],$fields['NestSheetHeight'],(Field '_nest'))) {
        $point=$control.TranslatePoint([Windows.Point]::new(0,0),$tab)
        $gridPoint=$fields['Rows'].TranslatePoint([Windows.Point]::new(0,0),$tab)
        Check ($point.Y -gt $gridPoint.Y -and $point.Y+$control.ActualHeight -le $tab.ActualHeight+.1) 'Sheet controls are not visible at the bottom'
    }
    $sheetSettings.IsExpanded=$false; $tabHost.UpdateLayout()
}
Render $tabHost 380 920 (Join-Path $OutputDirectory 'tab-preview.png')
if ($dark) {
    $dark.SetValue($null, $true); $null = $themeType.GetMethod('Apply').Invoke($null, @($tabHost))
    Render $tabHost 380 920 (Join-Path $OutputDirectory 'tab-preview-dark.png')
}
Write-Output "Passed $checks checks. Demo project: $folder"
