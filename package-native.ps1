param(
    [string]$Configuration = "Release",
    [string]$VectorRuntimeSource,
    [string]$VectorDesignSource,
    [switch]$SkipVectorToolBuild
)

$script = Join-Path $PSScriptRoot "scripts\Package-Native.ps1"
& $script @PSBoundParameters
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
