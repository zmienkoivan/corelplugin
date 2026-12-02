$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$installer = Join-Path $PSScriptRoot 'Install-Standalone.ps1'
$parseErrors = $null; $tokens = $null
$ast = [Management.Automation.Language.Parser]::ParseInput([IO.File]::ReadAllText($installer,[Text.Encoding]::UTF8),[ref]$tokens,[ref]$parseErrors)
if (@($parseErrors).Count) { throw 'Installer syntax failed' }
# Load only the filesystem helper, never the installer body, detection, UAC,
# shortcuts or any COM/native-app code.
foreach ($functionName in @('Copy-AddonPackageDirectory','Test-VectorToolProcessPath')) {
    $function = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $functionName }, $true)
    if ($null -eq $function) { throw ('Installer helper missing: '+$functionName) }
    . ([scriptblock]::Create($function.Extent.Text))
}
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$fixture = Join-Path $tempRoot ('Vanya-vector-install-checks-'+[Guid]::NewGuid().ToString('N'))
try {
    $source = Join-Path $fixture 'source'; $target = Join-Path $fixture 'target'
    foreach ($relative in @('runtime\pythonw.exe','runtime\Lib\site-packages\numpy\nested\data.bin','app\apparel_vector\launcher.py','app\рисунок & фон.json','licenses\Tcl.txt')) {
        $file = Join-Path $source $relative
        $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $file)
        [IO.File]::WriteAllBytes($file,[byte[]]@(1,4,0,255,73))
    }
    $null = New-Item -ItemType Directory -Force -Path $target
    [IO.File]::WriteAllText((Join-Path $target 'keep.txt'),'existing unrelated file')
    Copy-AddonPackageDirectory -SourceDirectory $source -TargetDirectory $target
    $count = 0
    foreach ($file in Get-ChildItem -LiteralPath $source -File -Recurse) {
        $relative = $file.FullName.Substring($source.Length+1)
        $copied = Join-Path $target $relative
        if (-not (Test-Path -LiteralPath $copied -PathType Leaf)) { throw ('Nested file lost: '+$relative) }
        if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $copied).Hash) { throw ('Content changed: '+$relative) }
        $count++
    }
    if ([IO.File]::ReadAllText((Join-Path $target 'keep.txt')) -ne 'existing unrelated file') { throw 'Unrelated target file changed' }
    [IO.File]::WriteAllText((Join-Path $source 'app\apparel_vector\launcher.py'),'new version')
    Copy-AddonPackageDirectory -SourceDirectory $source -TargetDirectory $target
    if ([IO.File]::ReadAllText((Join-Path $target 'app\apparel_vector\launcher.py')) -ne 'new version') { throw 'Update did not overwrite old module' }
    $rejected = $false
    try { Copy-AddonPackageDirectory -SourceDirectory (Join-Path $fixture 'missing') -TargetDirectory $target } catch { $rejected=$true }
    if (-not $rejected) { throw 'Missing source accepted' }
    $install = Join-Path $fixture 'Corel\Programs64\Addons\VanyaToolsNative'
    $runtime = Join-Path $install 'VectorApparelTool\runtime'
    $pathCases = @(
        @((Join-Path $runtime 'python.exe'),$true),
        @((Join-Path $runtime 'pythonw.exe'),$true),
        @((Join-Path $runtime 'PYTHONW.EXE').ToUpperInvariant(),$true),
        @((Join-Path $fixture 'GlobalPython\python.exe'),$false),
        @((Join-Path $install 'VectorApparelTool\runtime-old\python.exe'),$false),
        @((Join-Path $runtime 'child\python.exe'),$false),
        @('',$false),
        @((Join-Path $runtime 'other.exe'),$false),
        @((Join-Path $fixture 'AnotherCorel\VectorApparelTool\runtime\pythonw.exe'),$false)
    )
    foreach ($case in $pathCases) {
        if ((Test-VectorToolProcessPath -ExecutablePath $case[0] -InstallDirectory $install) -ne $case[1]) { throw ('Exact-path running-tool check failed for synthetic path: '+$case[0]) }
    }
    Write-Output "Vector installer checks passed: $($count+3+$pathCases.Count). No installer, windows, processes, process queries or COM were executed."
} finally {
    $absoluteTarget = [IO.Path]::GetFullPath($fixture)
    if (-not $absoluteTarget.StartsWith($tempRoot.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase) -or -not ([IO.Path]::GetFileName($absoluteTarget)).StartsWith('Vanya-vector-install-checks-')) { throw 'Unsafe fixture cleanup path' }
    if (Test-Path -LiteralPath $absoluteTarget) { Remove-Item -LiteralPath $absoluteTarget -Recurse -Force }
}
