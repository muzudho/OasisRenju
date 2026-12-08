param(
    [ValidateRange(1, 1000)][int]$Games = 1,
    [string]$Executable,
    [string]$Output,
    [string]$BlackEngine,
    [string]$WhiteEngine
)
$ErrorActionPreference = 'Stop'
if (-not $Executable) {
    $Executable = Join-Path $PSScriptRoot 'OasisRenju.exe'
    if (-not (Test-Path -LiteralPath $Executable)) {
        $Executable = Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts/OasisRenju-LocalMatch/OasisRenju.exe'
    }
}
$Executable = [IO.Path]::GetFullPath($Executable)
if (-not (Test-Path -LiteralPath $Executable)) { throw 'Publish OasisRenju first, or supply -Executable.' }
$start = [Diagnostics.ProcessStartInfo]::new($Executable)
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
foreach ($argument in @('--self-play', '--headless', '--games', $Games.ToString())) { $start.ArgumentList.Add($argument) }
foreach ($pair in @(@('--output', $Output), @('--black-engine', $BlackEngine), @('--white-engine', $WhiteEngine))) {
    if ($pair[1]) { $start.ArgumentList.Add($pair[0]); $start.ArgumentList.Add([IO.Path]::GetFullPath($pair[1])) }
}
$process = [Diagnostics.Process]::Start($start)
try {
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    $process.WaitForExit()
    $outputText = $stdout.GetAwaiter().GetResult().Trim()
    $errorText = $stderr.GetAwaiter().GetResult().Trim()
    if ($outputText) { Write-Output $outputText }
    if ($process.ExitCode -ne 0) { throw "Self-play failed (exit $($process.ExitCode)): $errorText" }
}
finally { $process.Dispose() }
