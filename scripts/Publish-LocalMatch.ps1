param([string]$Destination = 'artifacts/OasisRenju-LocalMatch', [switch]$Register, [string]$DataDirectory, [switch]$SelfContained, [switch]$Package)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$repo = Split-Path $PSScriptRoot -Parent
$version = [string]([xml](Get-Content -Raw -LiteralPath (Join-Path $repo 'OasisRenju.csproj'))).Project.PropertyGroup.Version
$output = [IO.Path]::GetFullPath((Join-Path $repo $Destination))
if (-not $output.StartsWith($repo + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Output must stay inside OasisRenju' }
$engineRepo = Join-Path (Split-Path $repo -Parent) 'KifuwarabeRenjuSilicone'
if ($Package -and ((Test-Path -LiteralPath $output) -or (Test-Path -LiteralPath ($output + '.zip')))) { throw 'Package output already exists; choose a fresh directory' }
$engineBuild = if ($SelfContained) { 'artifacts/engine-win-x64-self-contained' } else { 'artifacts/engine' }
& (Join-Path $engineRepo 'scripts/Publish-Engine.ps1') -Destination $engineBuild -SelfContained:$SelfContained
dotnet publish (Join-Path $repo 'OasisRenju.csproj') -c Release -r win-x64 --self-contained $SelfContained.IsPresent.ToString().ToLowerInvariant() -p:NuGetAudit=false --ignore-failed-sources -o $output
if ($LASTEXITCODE -ne 0) { throw 'GUI publish failed' }
dotnet publish (Join-Path $repo 'OasisRenju.Tools.RenjuEngineSwitch/OasisRenju.Tools.RenjuEngineSwitch.csproj') -c Release -r win-x64 --self-contained $SelfContained.IsPresent.ToString().ToLowerInvariant() -p:NuGetAudit=false --ignore-failed-sources -o (Join-Path $output 'tools/RenjuEngineSwitch')
if ($LASTEXITCODE -ne 0) { throw 'Switch wrapper publish failed' }
$engineOutput = Join-Path $output 'engines/Silicone'
New-Item -ItemType Directory -Path $engineOutput -Force | Out-Null
Copy-Item -Path (Join-Path $engineRepo "$engineBuild/*") -Destination $engineOutput -Recurse -Force
[IO.File]::WriteAllText((Join-Path $output 'Start-LocalMatch.cmd'), "@echo off`r`n`"%~dp0OasisRenju.exe`" --local-match`r`n")
[IO.File]::WriteAllText((Join-Path $output 'Start-SelfPlay.cmd'), "@echo off`r`n`"%~dp0OasisRenju.exe`" --self-play`r`n")
[IO.File]::WriteAllText((Join-Path $output 'Start-Continuous.cmd'), "@echo off`r`n`"%~dp0OasisRenju.exe`" --continuous`r`n")
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Run-SelfPlay.ps1') -Destination (Join-Path $output 'Run-SelfPlay.ps1')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Update-SwitchSlot.ps1') -Destination (Join-Path $output 'Update-SwitchSlot.ps1')
if ($Package) {
    $readme = @'
OasisRenju __VERSION__ / Windows x64 / Silicone v0.1.0 同梱

1. ZIP 内のすべてのファイルを、固定のフォルダーへ展開します。
2. Register-GameOasis.cmd を実行すると、エンジンと連珠ローカルマッチを登録します。
3. ゲームオアシス 4.6.0 以降のロビーで［連珠ローカルマッチ］を開きます。
4. あなたの色を選び［対局をはじめる］。黒の初手は中央 H8 です。
エンジン同士の場合は対局モードを切り替え、黒番・白番のエンジンを選びます。
同じ exe を選んでも、黒白で別々のプロセスを起動します。

単独で対局する場合は Start-LocalMatch.cmd または OasisRenju.exe を開きます。
手動登録の場合：ロビーの［ローカルアプリ登録］で local-app.json、
［エンジン登録］で engines/Silicone/KifuwarabeRenjuSilicone.exe を選びます。
エンジンの引数は空、作業フォルダーはエンジン exe のフォルダーです。

登録先は通常 %LOCALAPPDATA%/KifuwarabeGo2026 です。
別設定のロビーには OasisRenju.exe --register-package --data-directory <設定フォルダー>
を実行してください。登録後にロビーへ反映されない場合は開き直してください。
登録後に配置フォルダーを移動した場合は登録し直してください。

黒の三々・四々・長連を検査します。中央開始・色固定の簡易開始方式で、
タラグチ10など正式な開始手順は未対応です。Silicone は合法手をランダムに選びます。
終局・中断時の棋譜は %LOCALAPPDATA%/OasisRenju/LocalMatch/Records に保存します。
SelfContained で作成した配布版は .NET ランタイムを同梱します。
'@
    [IO.File]::WriteAllText((Join-Path $output 'START-HERE.txt'), $readme.Replace('__VERSION__', "v$version"))
    [IO.File]::WriteAllText((Join-Path $output 'Register-GameOasis.cmd'), "@echo off`r`nstart `"`" /wait `"%~dp0OasisRenju.exe`" --register-package`r`nif errorlevel 1 (echo Registration failed. See %LOCALAPPDATA%\OasisRenju\last-error.log) else (echo Registered. Open Game Oasis lobby.)`r`npause`r`n")
    if (Get-ChildItem -LiteralPath $output -Recurse -File | Where-Object { $_.Name -like '*.local.json' -or $_.Extension -in @('.log','.bak') }) { throw 'Private files must not be packaged' }
    Compress-Archive -Path (Join-Path $output '*') -DestinationPath ($output + '.zip') -CompressionLevel Optimal
    $hash = (Get-FileHash -LiteralPath ($output + '.zip') -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($output + '.zip.sha256', "$hash  $([IO.Path]::GetFileName($output)).zip`n")
}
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
