[CmdletBinding()]
param(
    [string]$RuntimeSource,
    [string]$DesignSource,
    [string]$ApplicationSource,
    [string]$SiblingSource,
    [string]$OutputDirectory,
    [string]$CacheDirectory,
    [string]$Python = 'python',
    [string]$TkPython,
    [string]$PythonArchive,
    [string]$Wheelhouse
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'This builder targets Windows x64.' }
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$assets = Join-Path $PSScriptRoot 'vector-runtime'
if (-not $ApplicationSource) { $ApplicationSource = Join-Path $PSScriptRoot 'apparel_vector' }
if (-not $SiblingSource) { $SiblingSource = Split-Path -Parent $ApplicationSource }
if (-not $DesignSource) { $DesignSource = Join-Path $ApplicationSource 'master-design.json' }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo 'addon\VanyaToolsNative\VectorApparelTool' }
if (-not $CacheDirectory) { $CacheDirectory = Join-Path $repo 'release\vector-apparel-cache' }
if (-not $TkPython) { $TkPython = $Python }

function Absolute-Path([string]$Path) { return [IO.Path]::GetFullPath($Path) }
function Assert-Within([string]$Path, [string]$Root) {
    $absolute = (Absolute-Path $Path).TrimEnd('\', '/')
    $boundary = (Absolute-Path $Root).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    if (-not $absolute.StartsWith($boundary, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing filesystem mutation outside the checked target: $absolute (root $Root)"
    }
    # Reject junction/symlink ancestry: lexical containment alone is not enough
    # before recursive deletion or moving a generated tree on Windows.
    $cursor = $absolute
    $rootAbsolute = (Absolute-Path $Root).TrimEnd('\', '/')
    while ($cursor -and $cursor.Length -ge $rootAbsolute.Length) {
        if (Test-Path -LiteralPath $cursor) {
            $item = Get-Item -LiteralPath $cursor -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Refusing filesystem mutation through a reparse point: $cursor" }
        }
        if ($cursor -eq $rootAbsolute) { break }
        $cursor = [IO.Path]::GetDirectoryName($cursor)
    }
    return $absolute
}
function Remove-Checked([string]$Path, [string]$Root) {
    $checked = Assert-Within $Path $Root
    if (Test-Path -LiteralPath $checked) { Remove-Item -LiteralPath $checked -Recurse -Force }
}
function Copy-Tree([string]$Source, [string]$Target) {
    if (-not (Test-Path -LiteralPath $Source -PathType Container)) { throw "Missing source directory: $Source" }
    New-Item -ItemType Directory -Path $Target -Force | Out-Null
    foreach ($entry in Get-ChildItem -LiteralPath $Source -Force) {
        Copy-Item -LiteralPath $entry.FullName -Destination (Join-Path $Target $entry.Name) -Recurse -Force
    }
}
function Check-Hash([string]$Path, [string]$Expected) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Missing pinned file: $Path" }
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $Expected.ToLowerInvariant()) { throw "SHA256 mismatch for $Path; expected $Expected, got $actual" }
}
function Read-Python([string]$Executable) {
    $probe = & $Executable -B -c "import json,sys,struct;print(json.dumps({'version':sys.version.split()[0],'bits':struct.calcsize('P')*8,'base':sys.base_prefix}))"
    if ($LASTEXITCODE -ne 0) { throw "Could not inspect Python executable: $Executable" }
    $value = ($probe -join "`n") | ConvertFrom-Json
    if ($value.version -ne '3.12.10' -or $value.bits -ne 64) { throw "Python3.12.10 x64 is required; found $($value.version) / $($value.bits)-bit" }
    return $value
}
function Write-Utf8([string]$Path, [string]$Value) {
    [IO.File]::WriteAllText($Path, $Value, (New-Object Text.UTF8Encoding($false)))
}

$target = Assert-Within $OutputDirectory $repo
$defaultTarget = Absolute-Path (Join-Path $repo 'addon\VanyaToolsNative\VectorApparelTool')
if (-not $target.Equals($defaultTarget, [StringComparison]::OrdinalIgnoreCase)) {
    [void](Assert-Within $target (Join-Path $repo 'release'))
}
$cache = Assert-Within $CacheDirectory (Join-Path $repo 'release')
$ApplicationSource = (Resolve-Path -LiteralPath $ApplicationSource).Path
$SiblingSource = (Resolve-Path -LiteralPath $SiblingSource).Path
$DesignSource = (Resolve-Path -LiteralPath $DesignSource).Path
$design = Get-Content -LiteralPath $DesignSource -Raw -Encoding UTF8 | ConvertFrom-Json
if ($design.schema -ne 'apparel-master-design/v1' -or @($design.overlays).Count -ne 0) {
    throw 'DesignSource must explicitly identify the generic background-only apparel-master-design/v1 preset.'
}

$applicationFiles = @('__init__.py', '__main__.py', 'design.py', 'field.py', 'geometry.py', 'grade_warp.py',
    'launcher.py', 'patterns.py', 'pipeline.py', 'preview.py', 'production_qa.py', 'render.py', 'source_export_qa.py', 'family_qa.py', 'curve_audit.py')
$siblingFiles = @('dsn_natural_chord.py', 'inspect-optitex-dsn.py', 'inspect-optitex-dsn-multisize.py', 'decode-optitex-dsn-grading.py')
foreach ($name in $applicationFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $ApplicationSource $name) -PathType Leaf)) { throw "Missing production module: $name" }
}
foreach ($name in $siblingFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $SiblingSource $name) -PathType Leaf)) { throw "Missing DSN helper: $name" }
}
$launcher = Join-Path $SiblingSource 'Launch-ApparelVector.bat'
if (-not (Test-Path -LiteralPath $launcher -PathType Leaf)) { throw "Missing launcher: $launcher" }
$manifestTemplate = Get-Content -LiteralPath (Join-Path $assets 'runtime-manifest.json') -Raw | ConvertFrom-Json
$pythonArchiveHash = '4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3'
$staging = Assert-Within (Join-Path $repo ('release\vector-tool-build-' + [Guid]::NewGuid().ToString('N'))) $repo
New-Item -ItemType Directory -Path $staging -Force | Out-Null

try {
    $app = Join-Path $staging 'app'
    $package = Join-Path $app 'apparel_vector'
    $runtime = Join-Path $staging 'runtime'
    New-Item -ItemType Directory -Path $package -Force | Out-Null
    foreach ($name in $applicationFiles) { Copy-Item -LiteralPath (Join-Path $ApplicationSource $name) -Destination (Join-Path $package $name) -Force }
    foreach ($name in $siblingFiles) { Copy-Item -LiteralPath (Join-Path $SiblingSource $name) -Destination (Join-Path $app $name) -Force }
    Copy-Item -LiteralPath $DesignSource -Destination (Join-Path $app 'master-design.json') -Force
    Copy-Item -LiteralPath $launcher -Destination (Join-Path $staging 'Launch-ApparelVector.bat') -Force

    if ($RuntimeSource) {
        $RuntimeSource = (Resolve-Path -LiteralPath $RuntimeSource).Path
        if ($RuntimeSource.StartsWith($target + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'RuntimeSource cannot be inside the destination being replaced.' }
        $reparse = @(Get-ChildItem -LiteralPath $RuntimeSource -Recurse -Force | Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 })
        if ($reparse.Count) { throw 'RuntimeSource must be a self-contained tree without junctions or symlinks.' }
        Copy-Tree $RuntimeSource $runtime
        $mode = 'verified-local-runtime-copy'
    } else {
        $pythonInfo = Read-Python $Python
        $tkInfo = Read-Python $TkPython
        New-Item -ItemType Directory -Path $cache -Force | Out-Null
        if (-not $PythonArchive) {
            $PythonArchive = Join-Path $cache 'python-3.12.10-embed-amd64.zip'
            if (-not (Test-Path -LiteralPath $PythonArchive -PathType Leaf)) {
                [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
                $download = Assert-Within ($PythonArchive + '.download-' + [Guid]::NewGuid().ToString('N')) $cache
                try {
                    Invoke-WebRequest -UseBasicParsing -Uri 'https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip' -OutFile $download
                    Check-Hash $download $pythonArchiveHash
                    Move-Item -LiteralPath $download -Destination $PythonArchive
                } finally {
                    if (Test-Path -LiteralPath $download) { Remove-Checked $download $cache }
                }
            }
        }
        $PythonArchive = (Resolve-Path -LiteralPath $PythonArchive).Path
        Check-Hash $PythonArchive $pythonArchiveHash
        Expand-Archive -LiteralPath $PythonArchive -DestinationPath $runtime -Force
        $tkBase = [string]$tkInfo.base
        foreach ($name in @('_tkinter.pyd', 'tcl86t.dll', 'tk86t.dll', 'zlib1.dll')) {
            $component = Join-Path (Join-Path $tkBase 'DLLs') $name
            $expected = @($manifestTemplate.additionalBinaryComponents | Where-Object file -EQ $name)
            if ($expected.Count -ne 1) { throw "No pinned Tcl/Tk component hash for $name" }
            Check-Hash $component $expected[0].sha256
            Copy-Item -LiteralPath $component -Destination (Join-Path $runtime $name) -Force
        }
        Copy-Tree (Join-Path $tkBase 'Lib\tkinter') (Join-Path $runtime 'Lib\tkinter')
        Copy-Tree (Join-Path $tkBase 'tcl') (Join-Path $runtime 'tcl')
        $packages = Join-Path $runtime 'Lib\site-packages'
        New-Item -ItemType Directory -Path $packages -Force | Out-Null
        $pipSources = @('--index-url', 'https://pypi.org/simple')
        if ($Wheelhouse) {
            $Wheelhouse = (Resolve-Path -LiteralPath $Wheelhouse).Path
            $pipSources = @('--no-index', '--find-links', $Wheelhouse)
        }
        & $Python -B -m pip --isolated install --target $packages --no-deps --only-binary=:all: --require-hashes --no-compile --disable-pip-version-check --cache-dir (Join-Path $cache 'pip') @pipSources -r (Join-Path $assets 'requirements.lock.txt')
        if ($LASTEXITCODE -ne 0) { throw 'Pinned target-only dependency installation failed.' }
        $mode = 'pinned-embed-and-same-version-tk-clean-build'
    }

    foreach ($component in $manifestTemplate.additionalBinaryComponents) {
        Check-Hash (Join-Path $runtime $component.file) $component.sha256
    }
    $localLicenses = Join-Path $runtime 'licenses'
    Copy-Tree (Join-Path $assets 'licenses') $localLicenses
    foreach ($name in @('requirements.lock.txt', 'verify_runtime.py', 'RUNTIME-README.txt')) {
        Copy-Item -LiteralPath (Join-Path $assets $name) -Destination (Join-Path $runtime $name) -Force
    }
    Write-Utf8 (Join-Path $runtime 'python312._pth') "python312.zip`r`n.`r`nLib`r`nLib/site-packages`r`n../app`r`n"

    # Prune only inside this checked, generated runtime. Keep vendor license files.
    $prune = @(Get-ChildItem -LiteralPath $runtime -Directory -Recurse -Force |
        Where-Object { $_.Name -in @('__pycache__', 'tests', 'test') } |
        Sort-Object { $_.FullName.Length } -Descending)
    foreach ($directory in $prune) { Remove-Checked $directory.FullName $runtime }
    $consoleTools = Join-Path $runtime 'Lib\site-packages\bin'
    Remove-Checked $consoleTools $runtime
    foreach ($wheel in @(Get-ChildItem -LiteralPath (Join-Path $runtime 'Lib\site-packages') -File -Filter '*.whl')) {
        Remove-Checked $wheel.FullName $runtime
    }

    $runtimePython = Join-Path $runtime 'python.exe'
    foreach ($name in @('python.exe', 'pythonw.exe', 'python312.dll', 'python312.zip', 'LICENSE.txt')) {
        if (-not (Test-Path -LiteralPath (Join-Path $runtime $name) -PathType Leaf)) { throw "Incomplete runtime: $name" }
    }
    $checkedVersion = & $runtimePython -B -c "import sys,struct;assert sys.version_info[:3]==(3,12,10) and struct.calcsize('P')==8;assert sys.flags.isolated==1 and sys.flags.no_site==1;print(sys.version.split()[0])"
    if ($LASTEXITCODE -ne 0) { throw 'Portable interpreter version/isolation check failed.' }
    & $runtimePython -B (Join-Path $runtime 'verify_runtime.py') --report (Join-Path $runtime 'runtime-check.json')
    if ($LASTEXITCODE -ne 0) { throw 'Headless portable-runtime verification failed.' }
    $check = Get-Content -LiteralPath (Join-Path $runtime 'runtime-check.json') -Raw | ConvertFrom-Json
    if ($check.python -ne '3.12.10' -or $check.tclVersion -ne '8.6.15' -or $check.tkWindowCreated) { throw 'Unexpected headless runtime report.' }
    foreach ($dependency in $manifestTemplate.dependencies) {
        if ($check.dependencies.($dependency.name) -ne $dependency.version) { throw "Dependency version mismatch: $($dependency.name)" }
    }
    $check.runtime = 'runtime/'
    Write-Utf8 (Join-Path $runtime 'runtime-check.json') ($check | ConvertTo-Json -Depth 20)
    & $runtimePython -B -m apparel_vector --help
    if ($LASTEXITCODE -ne 0) { throw 'Packaged production CLI did not start headlessly.' }
    & $runtimePython -B -c "import apparel_vector.pipeline, apparel_vector.launcher, apparel_vector.production_qa, apparel_vector.source_export_qa, apparel_vector.family_qa; print('Production and QA module imports passed without GUI.')"
    if ($LASTEXITCODE -ne 0) { throw 'Packaged production module dependency import failed.' }

    $licenseFiles = @(Get-ChildItem -LiteralPath $runtime -File -Recurse | Where-Object { $_.Name -match '(?i)license|copying' } |
        ForEach-Object { $_.FullName.Substring($runtime.Length + 1).Replace('\', '/') } | Sort-Object -Unique)
    $manifestTemplate.licenseFiles = $licenseFiles
    $manifestTemplate | Add-Member -NotePropertyName buildMode -NotePropertyValue $mode -Force
    $manifestTemplate | Add-Member -NotePropertyName generatedBy -NotePropertyValue 'Build-VectorApparelTool.ps1' -Force
    Write-Utf8 (Join-Path $runtime 'runtime-manifest.json') ($manifestTemplate | ConvertTo-Json -Depth 30)
    $hashLines = @(Get-ChildItem -LiteralPath $runtime -File -Recurse | Where-Object Name -NE 'runtime.sha256' |
        Sort-Object FullName | ForEach-Object {
            (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + ' *' + $_.FullName.Substring($runtime.Length + 1).Replace('\', '/')
        })
    Write-Utf8 (Join-Path $runtime 'runtime.sha256') (($hashLines -join "`n") + "`n")
    $appManifest = [ordered]@{
        schema = 'apparel-vector-tool/v1'; runtime = 'runtime/pythonw.exe'; application = 'app/apparel_vector';
        defaultDesign = 'app/master-design.json'; guiExecutedDuringBuild = $false; customerFilesIncluded = $false;
        moduleWhitelist = $applicationFiles; dsnHelperWhitelist = $siblingFiles;
        designSha256 = (Get-FileHash -LiteralPath (Join-Path $app 'master-design.json') -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    Write-Utf8 (Join-Path $staging 'tool-manifest.json') ($appManifest | ConvertTo-Json -Depth 12)
    Write-Utf8 (Join-Path $staging 'README.txt') "Vector Apparel Tool`r`n`r`nOpen Launch-ApparelVector.bat to choose a pattern file and build a vector print.`r`nThe bundled Python runtime is isolated and requires no global Python installation.`r`nNo customer pattern files or example geometry are included.`r`nRuntime imports, rendering primitives and the CLI help were verified without a Tk window.`r`n"

    $appExtras = @(Get-ChildItem -LiteralPath $app -Recurse -File | Where-Object { $_.Extension -notin @('.py', '.json') })
    if ($appExtras.Count) { throw 'Unexpected non-source assets in the whitelisted application tree.' }
    $jsonFiles = @(Get-ChildItem -LiteralPath $app -Recurse -File -Filter '*.json')
    if ($jsonFiles.Count -ne 1 -or $jsonFiles[0].FullName -ne (Join-Path $app 'master-design.json')) { throw 'Only the explicitly selected generic design JSON may enter the app tree.' }
    $targetParent = Split-Path -Parent $target
    [void](Assert-Within $targetParent $repo)
    New-Item -ItemType Directory -Path $targetParent -Force | Out-Null
    Remove-Checked $target $repo
    [void](Assert-Within $staging $repo)
    Move-Item -LiteralPath $staging -Destination $target
    Write-Host "Vector Apparel Tool prepared: $target"
    Write-Output $target
} finally {
    if (Test-Path -LiteralPath $staging) { Remove-Checked $staging $repo }
}
