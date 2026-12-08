param([Parameter(Mandatory)][ValidateRange(1,9)][int]$Slot, [Parameter(Mandatory)][string]$SourceDirectory, [string]$Executable, [string]$SwitchRoot)
$ErrorActionPreference = 'Stop'
if (-not $Executable) { $Executable = Join-Path $PSScriptRoot 'OasisRenju.exe'; if (-not (Test-Path -LiteralPath $Executable)) { $Executable = Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts/OasisRenju-LocalMatch/OasisRenju.exe' } }
if (-not $SwitchRoot) { $SwitchRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'OasisRenju/EngineSwitch' }
$start = [Diagnostics.ProcessStartInfo]::new([IO.Path]::GetFullPath($Executable))
$start.UseShellExecute = $false; $start.CreateNoWindow = $true
$start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
foreach ($argValue in @('--deploy-slot', $Slot.ToString(), '--source', [IO.Path]::GetFullPath($SourceDirectory), '--switch-root', [IO.Path]::GetFullPath($SwitchRoot))) { $start.ArgumentList.Add($argValue) }
$process = [Diagnostics.Process]::Start($start)
try {
    $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw $stderr.GetAwaiter().GetResult() }
    Write-Output $stdout.GetAwaiter().GetResult().Trim()
}
finally { $process.Dispose() }
