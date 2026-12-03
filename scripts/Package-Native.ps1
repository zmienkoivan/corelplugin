[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$VectorRuntimeSource,
    [string]$VectorDesignSource,
    [switch]$SkipVectorToolBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path (Split-Path -Parent $PSCommandPath) "..")).Path
$vectorArguments = @{}
if ($VectorRuntimeSource) { $vectorArguments.RuntimeSource = $VectorRuntimeSource }
if ($VectorDesignSource) { $vectorArguments.DesignSource = $VectorDesignSource }
if ($SkipVectorToolBuild) {
    # Explicit local reuse keeps a running headless verification on this frozen
    # tool intact. CI/default builds still always reconstruct the whole tool.
    $vectorTool = Join-Path $repoRoot 'addon\VanyaToolsNative\VectorApparelTool'
    $manifestPath = Join-Path $vectorTool 'tool-manifest.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw 'Build the portable vector tool before requesting reuse.' }
    $manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
    foreach ($module in $manifest.moduleWhitelist) {
        if ([IO.Path]::GetFileName($module) -ne $module) { throw 'Invalid production module identity in tool manifest.' }
        $source = Join-Path $repoRoot ('scripts\apparel_vector\'+$module)
        $target = Join-Path $vectorTool ('app\apparel_vector\'+$module)
        if ((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $target).Hash) { throw "Prepared vector module differs from frozen source: $module" }
    }
    foreach ($helper in $manifest.dsnHelperWhitelist) {
        if ([IO.Path]::GetFileName($helper) -ne $helper) { throw 'Invalid DSN helper identity in tool manifest.' }
        if ((Get-FileHash -LiteralPath (Join-Path $repoRoot ('scripts\'+$helper))).Hash -ne (Get-FileHash -LiteralPath (Join-Path $vectorTool ('app\'+$helper))).Hash) { throw "Prepared DSN helper differs from frozen source: $helper" }
    }
    $designSource = if ($VectorDesignSource) { $VectorDesignSource } else { Join-Path $repoRoot 'scripts\apparel_vector\master-design.json' }
    if ((Get-FileHash -LiteralPath $designSource).Hash -ne (Get-FileHash -LiteralPath (Join-Path $vectorTool 'app\master-design.json')).Hash) { throw 'Prepared vector design differs from the selected generic preset.' }
} else {
    & (Join-Path $repoRoot "scripts\Build-VectorApparelTool.ps1") @vectorArguments
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
& (Join-Path $repoRoot "build-native.ps1") -Configuration $Configuration -SkipSign
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$updaterProject = Join-Path $repoRoot "native\VanyaTools.Updater\VanyaTools.Updater.csproj"
& dotnet build $updaterProject --configuration $Configuration -p:Platform=x64 --no-incremental
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
$updaterBuild = Join-Path $repoRoot "native\VanyaTools.Updater\bin\x64\$Configuration\net48\VanyaTools.Updater.exe"
if (-not (Test-Path -LiteralPath $updaterBuild -PathType Leaf)) {
    throw "Updater build finished but executable was not found: $updaterBuild"
}

$releaseDir = Join-Path $repoRoot "release"
$packageDir = Join-Path $releaseDir "VanyaToolsNative"
$installScript = Join-Path $releaseDir "Install.ps1"
$updaterScript = Join-Path $releaseDir "Update.ps1"
$updaterBat = Join-Path $releaseDir "UPDATE.bat"
$updaterExe = Join-Path $releaseDir "VanyaTools.Updater.exe"
$zipPath = Join-Path $releaseDir "VanyaToolsNative.zip"
$canvasHelper = Join-Path $releaseDir 'CanvasPackage.ps1'
Copy-Item -LiteralPath (Join-Path $repoRoot 'scripts\CanvasPackage.ps1') -Destination $canvasHelper -Force
. $canvasHelper
$canvasDir = Join-Path $releaseDir 'VanyaApparelCanvas'
Copy-PublicCanvasPayload -Source (Join-Path $repoRoot 'addon\VanyaApparelCanvas') -Target $canvasDir
# Fail on stale extra payload left by a previous build.
$expectedCanvasPaths = @($canvasPayload | ForEach-Object { Join-Path $canvasDir $_ })
foreach ($file in Get-ChildItem -LiteralPath $canvasDir -Recurse -File -Force) {
    if ($expectedCanvasPaths -notcontains $file.FullName) { throw "Unexpected canvas file: $($file.Name)" }
}

if (Test-Path -LiteralPath $packageDir) {
    Remove-Item -LiteralPath $packageDir -Recurse -Force
}

New-Item -ItemType Directory -Path $packageDir | Out-Null
Get-ChildItem -LiteralPath (Join-Path $repoRoot "addon\VanyaToolsNative") -Force | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $packageDir $_.Name) -Recurse -Force
}

$installSource = Join-Path $repoRoot "scripts\Install-Standalone.ps1"
$updateSource = Join-Path $repoRoot "scripts\Update-FromGitHub.ps1"
Copy-Item -LiteralPath $installSource -Destination $installScript -Force
Copy-Item -LiteralPath $updateSource -Destination $updaterScript -Force
# Windows PowerShell 5.1 treats UTF-8 scripts without a BOM as ANSI. Re-save
# distributed scripts with a UTF-8 BOM so Cyrillic text cannot break parsing.
$utf8Bom = New-Object -TypeName System.Text.UTF8Encoding -ArgumentList @($true)
$installText = [System.IO.File]::ReadAllText($installSource, [System.Text.Encoding]::UTF8)
$updateText = [System.IO.File]::ReadAllText($updateSource, [System.Text.Encoding]::UTF8)
[System.IO.File]::WriteAllText($installScript, $installText, $utf8Bom)
[System.IO.File]::WriteAllText($updaterScript, $updateText, $utf8Bom)
Copy-Item -LiteralPath (Join-Path $repoRoot "scripts\UPDATE.bat") -Destination $updaterBat -Force
Copy-Item -LiteralPath $updaterBuild -Destination $updaterExe -Force

# Удобный батник: даблклик сразу запустит установку с обходом политики.
# Имена файлов латиницей, чтобы кодировка не искажалась в распаковщике Windows.
$batPath = Join-Path $releaseDir "INSTALL.bat"
@'
@echo off
chcp 65001 >nul
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install.ps1"
pause
'@ | Set-Content -LiteralPath $batPath -Encoding UTF8

$readmePath = Join-Path $releaseDir "README.txt"
@'
Vanya Tools — аддон для CorelDRAW

ТРЕБОВАНИЯ
- Windows x64 и CorelDRAW x64.

УСТАНОВКА
1. Распакуйте архив целиком в любую папку.
2. Запустите INSTALL.bat двойным щелчком.
3. Выберите найденную версию CorelDRAW. Если программа не найдена,
   укажите путь к Programs64 или Programs64\Addons.
4. Подтвердите запрос Windows на права администратора, если он появится.
5. Перезапустите CorelDRAW и откройте:
   Окно > Окна настройки (Dockers) > Vanya Tools Native.
   Кнопки обрезки и рамки можно показать или скрыть во вкладке «Настройки».
   Кнопка V остаётся для открытия докера.
   Векторный фон по DSN: Развёртка формы > Векторный принт.
   Python и зависимости находятся в VectorApparelTool; сохраняйте эту папку целиком.
   Если кнопки на панели Corel отсутствуют: откройте докер через меню Окно,
   затем Настройки > Обновление и интерфейс > Восстановить кнопки на панели Corel.

ОБНОВЛЕНИЕ ЧЕРЕЗ GITHUB
Для обновления откройте «Настройки > Обновление и интерфейс», нажмите «Обновить Vanya Tools», сохраните документы и
закройте CorelDRAW после загрузки. Установка продолжится автоматически.
Также можно запустить проверку из меню Пуск > Vanya Tools. Updater получает последний публичный релиз
zmienkoivan/corelplugin и переустанавливает аддон. Git не требуется.

Не запускайте CorelDRAW во время установки. Для обновления установите пакет
поверх предыдущей версии тем же способом.
Перед обновлением завершите построения и закройте также отдельное окно
«Векторный принт». Затем начинайте установку.
'@ | Set-Content -LiteralPath $readmePath -Encoding UTF8

if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}

Compress-Archive -Path @($packageDir, $canvasDir, $canvasHelper, $installScript, $batPath, $readmePath, $updaterScript, $updaterBat, $updaterExe) -DestinationPath $zipPath

Write-Host ""
Write-Host "Пакет аддона собран:" -ForegroundColor Green
Write-Host "  $zipPath"
Write-Host ""
Write-Host "Передайте VanyaToolsNative.zip на другой ПК."
Write-Host "Распаковать -> запустить INSTALL.bat -> перезапустить CorelDRAW."
