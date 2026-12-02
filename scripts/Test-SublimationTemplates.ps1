[CmdletBinding()]
param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Run this script with powershell.exe -STA.' }
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Xaml, System.Web.Extensions
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$dll = Join-Path $repo "native\VanyaTools.Native\bin\x64\$Configuration\net48\VanyaTools.Native.dll"
$assembly = [Reflection.Assembly]::LoadFrom($dll)
$references = @('System.dll', 'System.Core.dll', 'System.Web.Extensions.dll',
    [Windows.Controls.UserControl].Assembly.Location, [Windows.Media.Imaging.BitmapSource].Assembly.Location,
    [Windows.Threading.Dispatcher].Assembly.Location, [System.Xaml.XamlReader].Assembly.Location)
Add-Type -Path @((Join-Path $PSScriptRoot 'SublimationKitChecks.cs'), (Join-Path $PSScriptRoot 'SublimationKitTemplateChecks.cs'), (Join-Path $PSScriptRoot 'SublimationGroupCaptureChecks.cs')) -ReferencedAssemblies $references
$testRoot = Join-Path (Split-Path -Parent $dll) ('Sublimation-Checks-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
$previousTemp = $env:TEMP
$previousTmp = $env:TMP
try {
    # Keep auto-restoration and all new jobs isolated from the operator's real jobs.
    $env:TEMP = $testRoot
    $env:TMP = $testRoot
    [SublimationKitChecks]::Run($assembly, $testRoot)
    [SublimationKitTemplateChecks]::Run($assembly, $testRoot)
    [SublimationGroupCaptureChecks]::Run($assembly, $testRoot)
} finally {
    $env:TEMP = $previousTemp
    $env:TMP = $previousTmp
}
