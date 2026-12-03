# The public editor is installed alongside the main docker. Templates are loaded
# by the user after installation and must never be embedded in the update ZIP.
$canvasPayload = @(
    'AppUI.xslt', 'UserUI.xslt', 'Coreldrw.addon', 'Vanya.Apparel.Launcher.dll',
    'window\ApparelCanvas.exe', 'window\index.html', 'window\Microsoft.Web.WebView2.Wpf.dll',
    'window\Microsoft.Web.WebView2.Core.dll', 'window\WebView2Loader.dll'
)

function Assert-PublicCanvasPayload {
    param([string]$Source)
    foreach ($name in $canvasPayload) {
        if (-not (Test-Path -LiteralPath (Join-Path $Source $name) -PathType Leaf)) {
            throw "Incomplete canvas package: $name"
        }
    }
    $html = [IO.File]::ReadAllText((Join-Path $Source 'window\index.html'))
    if ($html -notmatch '<script id="canvas-data" type="application/json">\s*</script>' -or
        $html -match 'data:image/[^;]+;base64,[A-Za-z0-9+/]{64}') {
        throw 'Public canvas must load pattern geometry and artwork from a local template.'
    }
}

function Copy-PublicCanvasPayload {
    param([string]$Source, [string]$Target)
    Assert-PublicCanvasPayload $Source
    foreach ($name in $canvasPayload) {
        $destination = Join-Path $Target $name
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
        Copy-Item -LiteralPath (Join-Path $Source $name) -Destination $destination -Force
    }
}
