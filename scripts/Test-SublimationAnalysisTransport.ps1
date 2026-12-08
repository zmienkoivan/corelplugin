[CmdletBinding()]
param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$worker = Join-Path $repo "native\VanyaTools.Updater\bin\x64\$Configuration\net48\VanyaTools.Updater.exe"
$root = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetDirectoryName($worker)) ('Analysis-Transport-' + [Guid]::NewGuid().ToString('N')))
function Invoke-CachedWorker($output, $model) {
    $job = @{
        token = 'offline'; model = $model; resume_only = $true
        input = @{ prompt = 'Synthetic'; images = @('unused fixture'); max_output_tokens = 1024 }
        output_path = $output
    } | ConvertTo-Json -Depth 4 -Compress
    $input64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($job))
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = $worker; $info.Arguments = '--replicate-worker'; $info.UseShellExecute = $false
    $info.EnvironmentVariables['TEMP'] = $root.FullName
    $info.EnvironmentVariables['TMP'] = $root.FullName
    $info.CreateNoWindow = $true; $info.RedirectStandardInput = $true; $info.RedirectStandardOutput = $true
    $process = [Diagnostics.Process]::Start($info)
    try {
        $process.StandardInput.Write($input64); $process.StandardInput.Close()
        $response = $process.StandardOutput.ReadToEnd().Trim(); $process.WaitForExit()
        $json = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($response)) | ConvertFrom-Json
        if (($process.ExitCode -eq 0) -ne $json.ok) { throw 'Worker exit code disagrees with its response.' }
        return $json
    } finally { $process.Dispose() }
}

$models = @{'analysis.txt'='google/gemini-2.5-flash'; 'sleeve-focus-v2.txt'='openai/gpt-5-mini'; 'set-analysis.txt'='anthropic/claude-sonnet-4.6'}
foreach ($filename in $models.Keys) {
    $output = Join-Path $root.FullName $filename
    $expected = '{"parts":[]}'
    $result = if ($filename -eq 'analysis.txt') { $expected } else { ,@('{"par','ts":','[]}') }
    $state = @{ status = 'succeeded'; output = $result } | ConvertTo-Json -Compress
    [IO.File]::WriteAllText(($output + '.prediction.json'), $state)
    $json = Invoke-CachedWorker $output $models[$filename]
    if (!$json.ok -or [IO.File]::ReadAllText($output) -cne $expected) { throw "Wrong text result for $filename ($($json.error))" }
}

$cases = @(
    @{Name='missing'; Kind='empty'}, @{Name='null'; Value=$null; Kind='empty'},
    @{Name='blank'; Value=" `t`n"; Kind='empty'}, @{Name='empty-string'; Value=''; Kind='empty'},
    @{Name='bom'; Value=([string][char]0xFEFF); Kind='empty'},
    @{Name='blank-chunks'; Value=@(' ',[string][char]0xFEFF,"`r`n"); Kind='empty'},
    @{Name='empty-array'; Value=@(); Kind='empty'},
    @{Name='object'; Value=@{ answer='wrong shape' }; Kind='format'},
    @{Name='mixed-array'; Value=@('valid prefix',42); Kind='format'},
    @{Name='null-chunk'; Value=@('prefix',$null); Kind='format'},
    @{Name='number'; Value=5; Kind='format'}
)
$errors = @{}
$model = $models['analysis.txt']
foreach ($case in $cases) {
    $output = Join-Path $root.FullName ($case.Name + '.txt')
    $state = @{status='succeeded'; id='offline-succeeded'}
    if ($case.ContainsKey('Value')) { $state['output'] = $case.Value }
    $sidecars = @{
        '.prediction.json'=($state | ConvertTo-Json -Compress -Depth 6)
        '.submitted'='sent'
        '.submission.json'=(@{ Model=$model } | ConvertTo-Json -Compress)
    }
    foreach ($extension in $sidecars.Keys) { [IO.File]::WriteAllText(($output + $extension), $sidecars[$extension]) }
    $response = Invoke-CachedWorker $output $model
    if ($response.ok -or !$response.error -or !$response.error.Contains($model) -or $response.cancelled) {
        throw "Expected a model-specific analysis error for $($case.Name): $($response.error)"
    }
    if ((Test-Path -LiteralPath $output) -or (Test-Path -LiteralPath ($output + '.part'))) { throw "Invalid output written for $($case.Name)" }
    if ($errors.ContainsKey($case.Kind) -and $errors[$case.Kind] -ne $response.error) { throw "Wrong error category for $($case.Name)" }
    $errors[$case.Kind] = $response.error
    foreach ($extension in $sidecars.Keys) {
        if ([IO.File]::ReadAllText(($output + $extension)) -cne $sidecars[$extension]) { throw "Worker rewrote $extension for $($case.Name)" }
    }
}
if ($errors['empty'] -eq $errors['format']) { throw 'Malformed output should be distinguishable from an empty response.' }
Write-Output "Verified 3 valid and $($cases.Count) invalid cached analyser responses with the production worker."
