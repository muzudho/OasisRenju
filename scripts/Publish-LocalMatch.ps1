param([string]$Destination = 'artifacts/OasisRenju-LocalMatch', [switch]$Register, [string]$DataDirectory)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$repo = Split-Path $PSScriptRoot -Parent
$output = [IO.Path]::GetFullPath((Join-Path $repo $Destination))
if (-not $output.StartsWith($repo + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Output must stay inside OasisRenju' }
$engineRepo = Join-Path (Split-Path $repo -Parent) 'KifuwarabeRenjuSilicone'
& (Join-Path $engineRepo 'scripts/Publish-Engine.ps1')
dotnet publish (Join-Path $repo 'OasisRenju.csproj') -c Release --self-contained false -p:NuGetAudit=false --ignore-failed-sources -o $output
if ($LASTEXITCODE -ne 0) { throw 'GUI publish failed' }
$engineOutput = Join-Path $output 'engines/Silicone'
New-Item -ItemType Directory -Path $engineOutput -Force | Out-Null
Copy-Item -Path (Join-Path $engineRepo 'artifacts/engine/*') -Destination $engineOutput -Recurse -Force
if ($Register) {
    if (-not $DataDirectory) {
        $DataDirectory = if ($env:GAMEOASIS_DATA_DIRECTORY) { $env:GAMEOASIS_DATA_DIRECTORY } else { Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'KifuwarabeGo2026' }
    }
    & dotnet (Join-Path $output 'OasisRenju.dll') --register-engine (Join-Path $engineOutput 'KifuwarabeRenjuSilicone.exe') --data-directory $DataDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Engine registration failed' }
    & dotnet (Join-Path $output 'OasisRenju.dll') --register-with-game-oasis --data-directory $DataDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Local application registration failed' }
}
Write-Output "LOCAL_MATCH_OUTPUT=$output"
