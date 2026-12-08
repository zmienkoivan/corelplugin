[CmdletBinding()]
param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$worker = Join-Path $repo "native\VanyaTools.Updater\bin\x64\$Configuration\net48\VanyaTools.Updater.exe"
$root = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetDirectoryName($worker)) ('Analysis-Transport-' + [Guid]::NewGuid().ToString('N')))
$models = @{'analysis.txt'='google/gemini-2.5-flash'; 'sleeve-focus-v2.txt'='openai/gpt-5-mini'; 'set-analysis.txt'='anthropic/claude-sonnet-4.6'}
foreach ($filename in $models.Keys) {
    $output = Join-Path $root.FullName $filename
    $expected = '{"parts":[]}'
    $result = if ($filename -eq 'analysis.txt') { $expected } else { ,@('{"par','ts":','[]}') }
    $state = @{ status = 'succeeded'; output = $result } | ConvertTo-Json -Compress
    [IO.File]::WriteAllText(($output + '.prediction.json'), $state)
    $job = @{
        token = 'offline'; model = $models[$filename]; resume_only = $true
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
        if ($process.ExitCode -ne 0 -or !$json.ok) { throw "Cached worker response failed for $filename ($($json.error))" }
        if ([IO.File]::ReadAllText($output) -cne $expected) { throw "Text chunks changed in $filename" }
    } finally { $process.Dispose() }
}
Write-Output 'Three cached analyser outputs verified with the production worker, including string arrays.'
