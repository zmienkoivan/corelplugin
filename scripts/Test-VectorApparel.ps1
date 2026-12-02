[CmdletBinding()]
param(
    [string]$RuntimeDirectory,
    [string[]]$TestFiles = @('test_inspect_optitex_dsn.py','test_dsn_grading_audit.py','test_dsn_multisize.py',
        'test_dsn_grade_steps.py','test_grade_warp.py','test_apparel_vector_launcher.py','test_apparel_vector_patterns.py',
        'test_apparel_production_qa.py','test_apparel_source_export_qa.py','test_apparel_curve_audit.py','test_vector_render.py')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (-not $RuntimeDirectory) { $RuntimeDirectory = Join-Path $repo 'addon\VanyaToolsNative\VectorApparelTool\runtime' }
$python = Join-Path $RuntimeDirectory 'python.exe'
if (-not (Test-Path -LiteralPath $python -PathType Leaf)) { throw 'Build the portable vector tool before running its headless tests.' }
foreach ($test in $TestFiles) {
    if ([IO.Path]::GetFileName($test) -ne $test -or -not (Test-Path -LiteralPath (Join-Path $PSScriptRoot $test) -PathType Leaf)) { throw "Missing synthetic test suite: $test" }
}
$code = @'
import json,sys,unittest
from pathlib import Path
repo=Path(sys.argv[1]).resolve()
# The bundled interpreter still supplies every dependency. Only frozen source
# and synthetic test modules are added; no user/global Python paths are used.
sys.path.insert(0,str(repo))
sys.path.insert(0,str(repo/'scripts'))
suite=unittest.TestSuite()
for filename in sys.argv[2:]:
    suite.addTests(unittest.defaultTestLoader.discover(str(repo/'scripts'),pattern=filename))
result=unittest.TextTestRunner(verbosity=1).run(suite)
report={'passed':result.wasSuccessful(),'testsRun':result.testsRun,'failures':len(result.failures),'errors':len(result.errors),'guiOpened':False,'privateFixturesUsed':False}
(repo/'release').mkdir(exist_ok=True)
(repo/'release'/'vector-apparel-tests.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
raise SystemExit(0 if result.wasSuccessful() else 1)
'@
& $python -B -X utf8 -c $code $repo @TestFiles
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
