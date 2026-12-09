param([string]$SourceRepository, [string]$DataDirectory, [string]$LeagueDirectory, [switch]$AllowWorkingTreeSnapshot, [switch]$Watch, [int]$ParentProcessId=0, [int]$PollSeconds=60)
$ErrorActionPreference='Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$repo=Split-Path $PSScriptRoot -Parent
if(-not $SourceRepository){$SourceRepository=Join-Path (Split-Path $repo -Parent) 'KifuwarabeRenjuSilicone'}
if(-not $DataDirectory){$DataDirectory=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'KifuwarabeGo2026'}
$SourceRepository=[IO.Path]::GetFullPath($SourceRepository);$DataDirectory=[IO.Path]::GetFullPath($DataDirectory)
if($Watch -and $AllowWorkingTreeSnapshot){throw 'Watch mode accepts clean commits only. Use the snapshot switch for a single approved working-tree snapshot.'}
$checks=Join-Path $repo 'OasisRenju.Connectors.Local.LeagueChecks/bin/Release/net8.0-windows/OasisRenju.Connectors.Local.LeagueChecks.dll'
if(Test-Path (Join-Path $repo 'candidate-checks/OasisRenju.Connectors.Local.LeagueChecks.dll')){$checks=Join-Path $repo 'candidate-checks/OasisRenju.Connectors.Local.LeagueChecks.dll'}
if(-not(Test-Path $checks)){throw 'Build OasisRenju.Connectors.Local.LeagueChecks first.'}
$stateFile=Join-Path $DataDirectory 'RenjuLeague/source-feed-state.json'
function Publish-One {
    if($ParentProcessId -gt 0 -and -not(Get-Process -Id $ParentProcessId -ErrorAction SilentlyContinue)){return $false}
    $head=(& git -C $SourceRepository rev-parse HEAD).Trim();if($LASTEXITCODE -ne 0){throw 'Not an engine repository'}
    $dirty=@(& git -C $SourceRepository status --porcelain)
    if($dirty.Count -and -not $AllowWorkingTreeSnapshot){if($Watch){return $true}else{throw 'Uncommitted changes require -AllowWorkingTreeSnapshot'}}
    if($Watch -and (Test-Path $stateFile) -and ((Get-Content -Raw $stateFile|ConvertFrom-Json).commit -eq $head)){return $true}
    $running=if($LeagueDirectory){Join-Path $LeagueDirectory 'league-state.json'}else{Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'OasisRenju/LocalMatch/Continuous/league-state.json'}
    if($Watch -and (Test-Path $running) -and (Get-Content -Raw $running|ConvertFrom-Json).activeRecord){return $true}
    $id=[DateTime]::UtcNow.ToString('yyyyMMddTHHmmss')+'-'+[Guid]::NewGuid().ToString('N').Substring(0,8)
    $snapshot=Join-Path $DataDirectory ('RenjuLeague/SourceSnapshots/'+$id)
    $engineSource=Join-Path $snapshot 'Engine';$rulesSource=Join-Path $snapshot 'Rules'
    New-Item -ItemType Directory -Path $engineSource,$rulesSource -Force|Out-Null
    $original=@{}
    $rulesRepository=Join-Path (Split-Path $SourceRepository -Parent) 'OasisRenju/OasisRenju.Rules'
    foreach($pair in @(@($SourceRepository,$engineSource),@($rulesRepository,$rulesSource))){
        foreach($file in Get-ChildItem -LiteralPath $pair[0] -File -Filter '*.cs'){
            $original[$file.FullName]=(Get-FileHash $file.FullName -Algorithm SHA256).Hash
            Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $pair[1] $file.Name)
        }
    }
    foreach($file in $original.Keys){if((Get-FileHash $file -Algorithm SHA256).Hash -ne $original[$file]){throw 'Source changed during snapshot. Retry once editing has settled.'}}
    Copy-Item (Join-Path $rulesRepository 'OasisRenju.Rules.csproj') (Join-Path $rulesSource 'OasisRenju.Rules.csproj')
    $project='<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup><ItemGroup><ProjectReference Include="../Rules/OasisRenju.Rules.csproj" /></ItemGroup></Project>'
    [IO.File]::WriteAllText((Join-Path $engineSource 'KifuwarabeRenjuSilicone.csproj'),$project)
    $candidate=Join-Path $DataDirectory ('RenjuLeague/Candidates/'+$id);$payload=Join-Path $candidate 'payload'
    $baseVersion=[string]([xml](Get-Content -Raw (Join-Path $SourceRepository 'KifuwarabeRenjuSilicone.csproj'))).Project.PropertyGroup.Version
    $version=$baseVersion.Split('-')[0]+'-dev.'+[DateTime]::UtcNow.ToString('yyyyMMddHHmmss')
    dotnet publish (Join-Path $engineSource 'KifuwarabeRenjuSilicone.csproj') -c Release -r win-x64 --self-contained true -p:Version=$version -p:SourceRevisionId=$head -p:NuGetAudit=false --ignore-failed-sources --disable-build-servers -o $payload
    if($LASTEXITCODE -ne 0){throw 'Candidate build failed'}
    $report=Join-Path $candidate 'validation.json'
    dotnet $checks --probe (Join-Path $payload 'KifuwarabeRenjuSilicone.dll') $report
    if($LASTEXITCODE -ne 0){throw 'Candidate validation failed; it was not queued'}
    $validation=Get-Content -Raw $report|ConvertFrom-Json
    $manifest=@{schemaVersion=1;validated=$true;binaryHash=$validation.binaryHash;label=$version;executable='payload/KifuwarabeRenjuSilicone.exe';commit=$head;workingTree=($dirty.Count -gt 0);sourceFiles=$original;createdAt=[DateTimeOffset]::Now}
    $ready=Join-Path $candidate 'candidate.ready.json'
    [IO.File]::WriteAllText(($ready+'.tmp'),($manifest|ConvertTo-Json -Depth 8));[IO.File]::Move(($ready+'.tmp'),$ready)
    [IO.File]::WriteAllText($stateFile,(@{commit=$head;candidate=$candidate;workingTree=($dirty.Count -gt 0)}|ConvertTo-Json))
    Write-Output "CANDIDATE_READY=$candidate"
    return $true
}
do {
    if($ParentProcessId -gt 0 -and -not(Get-Process -Id $ParentProcessId -ErrorAction SilentlyContinue)){break}
    if($Watch){try{Publish-One|ForEach-Object{if($_ -isnot [bool]){Write-Output $_}}}catch{Write-Error $_ -ErrorAction Continue};Start-Sleep -Seconds ([Math]::Max(5,$PollSeconds))}
    else{Publish-One|ForEach-Object{if($_ -isnot [bool]){Write-Output $_}}}
}while($Watch)
