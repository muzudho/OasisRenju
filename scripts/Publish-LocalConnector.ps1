param([string]$Destination='artifacts/Renju-Local-Connector', [Parameter(Mandatory=$true)][string]$EngineDirectory, [switch]$SelfContained, [switch]$Package,[switch]$IncludeLegacySwitching)
$ErrorActionPreference='Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$repo=Split-Path $PSScriptRoot -Parent
$output=[IO.Path]::GetFullPath((Join-Path $repo $Destination))
if(-not $output.StartsWith($repo+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Output must stay inside OasisRenju'}
if(Test-Path -LiteralPath $output){throw 'Choose a fresh output directory'}
$engine=[IO.Path]::GetFullPath($EngineDirectory)
foreach($file in @('KifuwarabeRenjuSilicone.exe','KifuwarabeRenjuSilicone.dll','KifuwarabeRenjuSilicone.deps.json','KifuwarabeRenjuSilicone.runtimeconfig.json','OasisRenju.Rules.dll')){if(-not(Test-Path -LiteralPath (Join-Path $engine $file))){throw "Missing engine runtime: $file"}}
if($SelfContained -and -not(Test-Path -LiteralPath (Join-Path $engine 'coreclr.dll'))){throw 'Self-contained engine required'}
dotnet publish (Join-Path $repo 'OasisRenju.Connectors.Local.Host/OasisRenju.Connectors.Local.Host.csproj') -c Release -r win-x64 --self-contained $SelfContained.IsPresent.ToString().ToLowerInvariant() -p:NuGetAudit=false --ignore-failed-sources --disable-build-servers -o $output
if($LASTEXITCODE -ne 0){throw 'Connector publish failed'}
if($IncludeLegacySwitching){
    dotnet publish (Join-Path $repo 'OasisRenju.Tools.RenjuEngineSwitch/OasisRenju.Tools.RenjuEngineSwitch.csproj') -c Release -r win-x64 --self-contained $SelfContained.IsPresent.ToString().ToLowerInvariant() -p:NuGetAudit=false --ignore-failed-sources --disable-build-servers -o (Join-Path $output 'tools/RenjuEngineSwitch')
    if($LASTEXITCODE -ne 0){throw 'Wrapper publish failed'}
}
dotnet publish (Join-Path $repo 'OasisRenju.Connectors.Local.LeagueChecks/OasisRenju.Connectors.Local.LeagueChecks.csproj') -c Release -r win-x64 --self-contained false -p:NuGetAudit=false --ignore-failed-sources --disable-build-servers -o (Join-Path $output 'candidate-checks')
if($LASTEXITCODE -ne 0){throw 'Candidate checks publish failed'}
New-Item -ItemType Directory -Path (Join-Path $output 'scripts') -Force|Out-Null
Copy-Item (Join-Path $PSScriptRoot 'Publish-LeagueCandidate.ps1') (Join-Path $output 'scripts/Publish-LeagueCandidate.ps1')
$engineOutput=Join-Path $output 'engines/Silicone'
New-Item -ItemType Directory -Path $engineOutput -Force | Out-Null
Copy-Item -Path (Join-Path $engine '*') -Destination $engineOutput -Recurse
if(-not $IncludeLegacySwitching){
    dotnet (Join-Path $output 'candidate-checks/OasisRenju.Connectors.Local.LeagueChecks.dll') --probe (Join-Path $engineOutput 'KifuwarabeRenjuSilicone.dll') (Join-Path $output 'engine-validation.json')
    if($LASTEXITCODE -ne 0){throw 'Bundled engine does not pass league option validation'}
}
Copy-Item -LiteralPath (Join-Path $repo 'connectors/LocalConnector/settings.example.json') -Destination $output
Copy-Item -LiteralPath (Join-Path $repo 'connectors/LocalConnector/START-HERE.txt') -Destination $output
if($IncludeLegacySwitching){Copy-Item -LiteralPath (Join-Path $repo 'scripts/Update-SwitchSlot.ps1') -Destination $output}
if($Package){
    if(Get-ChildItem -LiteralPath $output -File -Recurse | Where-Object {$_.Name -like '*.local.json' -or $_.Extension -in @('.log','.bak','.dmp')}){throw 'Private files must not be packaged'}
    if(Test-Path -LiteralPath ($output+'.zip')){throw 'ZIP already exists'}
    Compress-Archive -Path (Join-Path $output '*') -DestinationPath ($output+'.zip')
    $hash=(Get-FileHash -LiteralPath ($output+'.zip') -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($output+'.zip.sha256',"$hash  $([IO.Path]::GetFileName($output)).zip`n")
}
Write-Output "CONNECTOR_OUTPUT=$output"
