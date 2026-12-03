param(
    [string]$SdkDir = "C:\Program Files\Microsoft Visual Studio\18\Community\Common7\IDE\PrivateAssemblies",
    [string]$Destination = (Join-Path $PSScriptRoot '..\..\addon\VanyaApparelCanvas')
)
$ErrorActionPreference = 'Stop'
$runtime = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$ref = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$window = New-Item -ItemType Directory -Force -Path (Join-Path $Destination 'window')
$addon = New-Item -ItemType Directory -Force -Path $Destination
$references = @('mscorlib', 'System', 'System.Core', 'System.Xaml', 'PresentationCore', 'PresentationFramework', 'WindowsBase') | ForEach-Object { "/reference:$ref\$_.dll" }
$compilerArgs = @('/noconfig', '/nologo', '/platform:x64', '/optimize+', '/nostdlib+', '/codepage:65001', '/utf8output') + $references
$compiler = Join-Path $runtime 'csc.exe'
$native = $PSScriptRoot
$sdkRoot = Join-Path $env:ProgramFiles 'dotnet\sdk'
$roslyn = Get-ChildItem -LiteralPath $sdkRoot -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'Roslyn\bincore\csc.dll') } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $roslyn) { throw 'A .NET SDK with Roslyn is required to build the Corel launcher.' }
& dotnet (Join-Path $roslyn.FullName 'Roslyn\bincore\csc.dll') @compilerArgs "/reference:$ref\Microsoft.CSharp.dll" /target:library "/out:$addon\Vanya.Apparel.Launcher.dll" "$PSScriptRoot\CanvasLauncher.cs" "$PSScriptRoot\CorelSelectionSource.cs" "$native\AiSelectionCapture.cs" "$native\CorelConstants.cs" "$native\Log.cs"
if ($LASTEXITCODE) { throw 'Launcher compilation failed.' }
$sdkRefs = @('Microsoft.Web.WebView2.Wpf', 'Microsoft.Web.WebView2.Core') | ForEach-Object { "/reference:$SdkDir\$_.dll" }
& $compiler @compilerArgs @sdkRefs /target:winexe "/out:$window\ApparelCanvas.exe" "$PSScriptRoot\CanvasWindow.cs"
if ($LASTEXITCODE) { throw 'Window compilation failed.' }
foreach ($lib in 'Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.Wpf.dll','WebView2Loader.dll') {
    Copy-Item -LiteralPath (Join-Path $SdkDir $lib) -Destination $window.FullName -Force
}
