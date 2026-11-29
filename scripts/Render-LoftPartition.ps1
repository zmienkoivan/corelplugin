[CmdletBinding()]
param([string]$KitDirectory = '', [string]$OutputDirectory = '', [string]$SvgFile = '', [string]$PngFile = '', [int]$Width = 1600)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo 'release\loft-patterns-qa' }
if (-not $KitDirectory -and -not $SvgFile) { $KitDirectory = [IO.File]::ReadAllText((Join-Path $OutputDirectory 'latest-kit.txt')).Trim() }
function Number([string]$value) { [double]::Parse($value,[Globalization.CultureInfo]::InvariantCulture) }
function Brush([string]$color) {
    if ($color -eq 'none' -or -not $color) { return $null }
    [Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString($color))
}
function DrawNode($node, $dc, [hashtable]$inherited) {
    if ($node.NodeType -ne [Xml.XmlNodeType]::Element -or $node.LocalName -eq 'title') { return }
    $style = $inherited.Clone()
    foreach ($name in @('fill','stroke','stroke-width','stroke-dasharray','font-size','text-anchor','font-family')) {
        if ($node.HasAttribute($name)) { $style[$name] = $node.GetAttribute($name) }
    }
    $pushed = $false
    if ($node.HasAttribute('transform')) {
        $trans = $node.GetAttribute('transform')
        $n = @([regex]::Matches($trans,'[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?') | ForEach-Object { Number $_.Value })
        if ($trans.StartsWith('matrix')) { $matrix = [Windows.Media.Matrix]::new($n[0],$n[1],$n[2],$n[3],$n[4],$n[5]); $dc.PushTransform([Windows.Media.MatrixTransform]::new($matrix)) }
        elseif ($trans.StartsWith('translate')) { $dc.PushTransform([Windows.Media.TranslateTransform]::new($n[0],$n[1])) }
        elseif ($trans.StartsWith('rotate')) { $dc.PushTransform([Windows.Media.RotateTransform]::new($n[0],$n[1],$n[2])) }
        else { throw "Unsupported SVG transform: $trans" }
        $pushed = $true
    }
    $fill = Brush $style['fill']; $stroke = Brush $style['stroke']; $pen = $null
    # Visible hairlines only in QA PNG; source SVG dimensions stay untouched.
    if ($stroke) { $pen = [Windows.Media.Pen]::new($stroke,[Math]::Max(.18,(Number $style['stroke-width']))) }
    if ($pen -and $style['stroke-dasharray'] -and $style['stroke-dasharray'] -ne 'none') {
        $dashes = [Windows.Media.DoubleCollection]::new()
        foreach ($dash in $style['stroke-dasharray'].Split(' ')) { $dashes.Add((Number $dash)/$pen.Thickness) }
        $pen.DashStyle = [Windows.Media.DashStyle]::new($dashes,0)
    }
    switch ($node.LocalName) {
        path { $geometry = [Windows.Media.Geometry]::Parse($node.GetAttribute('d')); $dc.DrawGeometry($fill,$pen,$geometry) }
        rect { $dc.DrawRectangle($fill,$pen,[Windows.Rect]::new((Number $node.GetAttribute('x')),(Number $node.GetAttribute('y')),(Number $node.GetAttribute('width')),(Number $node.GetAttribute('height')))) }
        text {
            $ft = [Windows.Media.FormattedText]::new($node.InnerText,[Globalization.CultureInfo]::GetCultureInfo('ru-RU'),[Windows.FlowDirection]::LeftToRight,[Windows.Media.Typeface]::new($style['font-family']),(Number $style['font-size']),$fill,1.0)
            $x = Number $node.GetAttribute('x'); $y = Number $node.GetAttribute('y')
            if ($style['text-anchor'] -eq 'middle') { $x -= $ft.Width/2 }
            $dc.DrawText($ft,[Windows.Point]::new($x,$y-$ft.Baseline))
        }
        default { foreach ($child in $node.ChildNodes) { DrawNode $child $dc $style } }
    }
    if ($pushed) { $dc.Pop() }
}
function Render([string]$source, [string]$destination, [int]$width) {
    [xml]$svg = [IO.File]::ReadAllText($source)
    $box = @($svg.DocumentElement.viewBox.Split(' ') | ForEach-Object { Number $_ })
    $scale = $width/$box[2]; $height = [int][Math]::Ceiling($box[3]*$scale)
    $visual = [Windows.Media.DrawingVisual]::new(); $dc = $visual.RenderOpen()
    $dc.DrawRectangle([Windows.Media.Brushes]::White,$null,[Windows.Rect]::new(0,0,$width,$height))
    $dc.PushTransform([Windows.Media.ScaleTransform]::new($scale,$scale))
    DrawNode $svg.DocumentElement $dc @{fill='#000000';stroke='none';'stroke-width'='0.01';'font-size'='3';'text-anchor'='start';'font-family'='Arial'}
    $dc.Pop(); $dc.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($width,$height,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new(); $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.File]::Create($destination); try { $encoder.Save($stream) } finally { $stream.Dispose() }
}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
if ($SvgFile) {
    if (-not $PngFile) { $PngFile = [IO.Path]::ChangeExtension([IO.Path]::GetFullPath($SvgFile),'.png') }
    Render $SvgFile $PngFile $Width
    Write-Output "Rendered $PngFile"
    exit
}
$model = [IO.File]::ReadAllText((Join-Path $KitDirectory 'model.json')) | ConvertFrom-Json
function PartFile([string]$id) {
    $p = $model.flatParts | Where-Object Id -eq $id
    if(-not $p){$alternate=if($id.StartsWith('L-')){'R-'+$id.Substring(2)}else{$id.Replace('-L-','-R-')};$p=$model.flatParts | Where-Object Id -eq $alternate}
    if(-not $p){throw ('No example part: '+$id)}
    $code = if ($p.MarkCode) { $p.MarkCode } else { $id }
    'parts-tech\' + $code + '.svg'
}
foreach ($page in @(
    @((PartFile 'BF-L-01-01-B'),'bead-preview.png',1600),
    @((PartFile 'BR-L-01-01-B'),'rear-stop-preview.png',1600),
    @((PartFile 'L-H01-01'),'rail-preview.png',1600),
    @('08-glazing-section.svg','glazing-preview.png',1000),
    @('13-test-map.svg','test-coupons-preview.png',1600)
)) { Render (Join-Path $KitDirectory $page[0]) (Join-Path $OutputDirectory $page[1]) $page[2] }
Write-Output "Rendered 5 actual SVG previews in $OutputDirectory"
