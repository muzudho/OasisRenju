# OasisRenju

Game Oasis 向けの連珠 GUI です。C# と MonoGame で、ローカル PC 上の対局と棋譜レビューを作ります。

## 連珠ローカル対局コネクター

### 開発版 0.2.0：単一エンジン・複数設定のリーグ

既定はゲームオアシスのコンピューターエントリーを直接起動するリーグです。参加者は任意に選択でき、最大9名です。各対局は黒白の別プロセスで行い、対戦回数の少ない組合せから黒白を交換して総当たりします。既定の間隔は30分±2分。切替ラッパーは通しません。

思考エンジンは **KifuwarabeRenjuSilicone ひとつ**です。9エントリーは同じ実行ファイルを参照し、即勝ち・即負け防御・両狙い・先回り防御の4オプションを変えた比較設定です。本体のハッシュ、起動引数、実効オプションが同じ登録は同一参加者として扱います。棋譜には要求した設定とエンジンが実際に適用した設定を両方保存します。設定を確認できない旧エンジンを、黙って設定付きとして扱いません。

順位表は保存先の `league-table.json`、参加版の記録は各棋譜フォルダーの `league-game.json`、予定は `league-state.json` です。勝ち1点・引き分け0.5点。中断・エラー・反則は通常の勝率へ混ぜません。本体や設定の更新後は別参加版として記録し、旧版の成績は残します。基準役の自動更新は、その基準役との直接対局40局以上・黒白各20局以上・得点率65%以上で判定し、`league-champion.json` に根拠を保存します。総当たり全体の勝率だけでは昇格させません。

新版は `RenjuLeague/Candidates/` へ検証済み候補として置き、対局が終わりエンジン停止を確認してから登録先を更新します。実行中の本体は上書きしません。登録する思考エンジンは1件で、既存のエントリー名と利用者のオプション編集は更新時にも保持します。別のエントリーや囲碁・将棋の登録は残します。ゲームオアシスの登録画面に反映されない場合は画面を開き直してください。

`sourceRepository` を指定すると、コネクターと一緒にソース監視が動きます（PowerShell 7 と .NET SDK が必要）。新しい**コミット済みで作業ツリーがクリーンな版**を検出したとき、ソースとルールを固定したコピーからビルドし、9設定の適用・合法手・即勝ち・防御を検証してから候補へ入れます。取り込みは対局の合間です。監視ログは `CandidateBuildLogs/`、ソース固定版はロビーの `RenjuLeague/SourceSnapshots/` に残します。現在の未コミット版を一度だけ評価するときは、明示して次を実行します。

```powershell
./scripts/Publish-LeagueCandidate.ps1 -SourceRepository ../KifuwarabeRenjuSilicone -AllowWorkingTreeSnapshot
```

オプション比較・リーグの検証は `OasisRenju.Connectors.Local.LeagueChecks`、実際の GameOasis 4.6.0 配布DLLとの検証は `OasisRenju.Connectors.Local.HostCompatibilityChecks --league <パッケージ>` で行います。`leagueEnabled: false` は旧切替方式の互換モードです。そのパッケージを必要とする開発検証だけ `Publish-LocalConnector.ps1 -IncludeLegacySwitching` を指定します。

### 0.1.1 以前の切替方式

0.1.1 では、切替処理と対局用の JSON 補助型を共有ソースからコネクター専用の `OasisRenju.EngineSwitching.dll` へビルドします。ホストが読み込んだ同名型の別 ABI を使わないよう、GUI モジュールはこの私有アセンブリーを別名参照します。これにより、GameOasis 4.6.0 配布版での `EngineLaunch.get_Process()` の MissingMethodException と `LocalApplicationRequest.Json` の MissingFieldException を防ぎます。共有 GUI 契約は引き続きホストのものを利用します。

ホスト互換チェックは、開発中の共有プロジェクトではなく、実際の GameOasis 配布フォルダーの DLL を指定してビルドします。既存の切替要求を適用し、画面なしの2局完了と停止まで確認します。

```powershell
dotnet build OasisRenju.Connectors.Local.HostCompatibilityChecks -c Release -p:HostDirectory=<GameOasisの配布フォルダー> -o artifacts/host-abi-check-bin
dotnet artifacts/host-abi-check-bin/OasisRenju.Connectors.Local.HostCompatibilityChecks.dll <コネクターの配布フォルダー>
```

ゲームオアシスの［接続状況］だけで連続自己対局できます。コネクターの画面や観戦を閉じても進行し、ゲームオアシス本体の終了時に停止します。プレイルーム版の連続対局とは別の起動方法です。

```powershell
./scripts/Publish-LocalConnector.ps1 -Destination artifacts/Renju-Local-Connector -SelfContained -Package -EngineDirectory artifacts/release-v0.4.0-input/Silicone-v0.1.0
```

`-EngineDirectory` は公開済みエンジン等の publish フォルダーです。エンジンの作業中ソースはビルドしません。作成したフォルダー一式を固定の場所へ置き、ゲームオアシス 4.6.0 以降のコネクター登録画面で `OasisRenju.Connectors.Local.Host.exe` を登録します。コネクター画面の［連続対局を開始］後はロビー・接続状況へ戻れます。接続状況から停止・観戦でき、停止完了まで黒白の子プロセスを回収します。

既定は2系と3系、30分±2分。黒白の主系、棋譜、記事候補、自動昇格条件は既存の連続対局と共通です。同じ系統棚を使う別ウィンドウ・ロビーでの連続対局の二重起動を拒否します。初期の1〜3系は同じ本体です。

保護ソフトが切替ラッパーとエンジンをそれぞれ起動検査する場合に備え、初期化だけ最大5分待ちます。接続状況には待機中と起動待ちの説明を出し、その間も停止できます。着手の応答期限は15秒のままです。5分で初期化できなければエラーとして停止し、棋譜と通信ログを残します。

設定は `%LOCALAPPDATA%/OasisRenju/Connector/settings.local.json`。停止中に［設定 JSON を読み込む］から保存先・系統・間隔を変更できます。同梱の `settings.example.json` は NAS `Z:/muzudho-with-ai-agent/OasisRenju/LocalMatch/Continuous` の例です。環境に合わせて絶対パスを修正してください。対局開始時に `outputDirectory` に書き込めなければ、任意の `secondaryOutputDirectory` に切り替えます。保存先は停止して再開するまで固定され、棋譜保存先レポートには両方を掲載します。既存棋譜は自動移動せず、セッションで使用する保存先の棋譜を記事候補・昇格の集計に使います。既存の保存先は `%LOCALAPPDATA%/OasisRenju/LocalMatch/Continuous/`、コネクターの診断ログはその中の `ConnectorLogs/` です。

実パッケージのロードと、描画・画面更新なしでの2局完了、観戦の開閉、黒白別プロセス、二重起動の拒否、停止・棋譜の合法再生は次のチェックで検証します。

```powershell
dotnet run --project OasisRenju.Connectors.Local.Checks -c Release -- artifacts/Renju-Local-Connector
```

## 人間対エンジン「連珠ローカルマッチ」

### 配布 ZIP から使う

[GitHub Releases](https://github.com/muzudho/OasisRenju/releases/tag/v0.4.0) の `OasisRenju-v0.4.0-win-x64.zip` をすべて固定のフォルダーへ展開してください。Windows x64 用で、.NET ランタイム・Silicone v0.1.0・連珠用切替ラッパーを同梱しています。
**連続対局は `Start-Continuous.cmd` →［連続対局を開始］**で始められます。アプリ起動中に30分±2分で巡回します。詳しい開始手順・保存先は同梱の `START-HERE.txt` を参照してください。
`Register-GameOasis.cmd` を実行すると、ゲームオアシスのエンジン一覧とロビーへ登録します。ゲームオアシス 4.6.0 以降で［連珠ローカルマッチ］を開いてください。
単独起動は `Start-LocalMatch.cmd` または `OasisRenju.exe`。手動登録の手順は同梱の `START-HERE.txt` にあります。Release の `zip.sha256` ファイルで ZIP の検証ができます。

### ソースから使う

Windows と .NET 8 Desktop Runtime が必要です（開発には .NET SDK 8 以降）。隣に `KifuwarabeRenjuSilicone` と `KifuwarabeGo2026` のチェックアウトを置きます。

```powershell
# GUI と Silicone を配置。初回、またはソース更新後に実行
./scripts/Publish-LocalMatch.ps1
# 単独で起動
./artifacts/OasisRenju-LocalMatch/OasisRenju.exe
# ゲームオアシスのエンジン一覧・ロビーの両方へ登録する場合
./scripts/Publish-LocalMatch.ps1 -Register
# ランタイム同梱の配布 ZIP と SHA-256 を新しいフォルダーへ作成
./scripts/Publish-LocalMatch.ps1 -Destination artifacts/releases/OasisRenju-v0.4.0-win-x64 -SelfContained -Package
# 公開済みエンジンの配置を固定して同梱する場合
./scripts/Publish-LocalMatch.ps1 -Destination artifacts/releases/OasisRenju-v0.4.0-win-x64 -SelfContained -Package -EngineDirectory ../KifuwarabeRenjuSilicone/artifacts/release-final/KifuwarabeRenjuSilicone-v0.1.0-win-x64
```

準備画面で対局モードと黒番・白番の対局者を選び、［対局をはじめる］を押します。初期値は「あなたが黒、Silicone が白」です。［あなたの黒白を交換］で色を変更できます。黒の初手は中央 H8。以後は交点をクリックして着手します。
初版の Silicone は近くの合法手をランダムに選び、先読みや勝ちを狙う探索はまだ行いません。

ゲームオアシス 4.6.0 以降では、登録後のロビーに［連珠ローカルマッチ］が現れます。起動中のロビーに反映されない場合は開き直してください。既存のエンジン一覧のバックアップは `GtpEngines/gtp-engine-list.json.before-renju.bak` に作ります。他の登録や囲碁用設定は保持します。
別設定のロビーには `-Register -DataDirectory <設定フォルダー>` を指定します。

ロビーから渡された登録済みエンジン・コンピューターのエントリーを候補として表示し、クリックで順に選びます。引数と作業フォルダーも引き継ぎます。GTP/USI のみ確認済みの候補は表示しません。未確認候補は選べますが、開始時に `renju-json-v1` の応答を確認します。今回の版はエントリーのオプション設定に対応せず、設定のあるエントリーは開始時にエラーとして記録します。Silicone 本体の登録を選んでください。

### 今回の対局ルール

15路盤・色固定・黒が中央から開始する簡易開始方式です。黒の三々・四々・長連を検査し、人間の禁手は置く前に拒否します。エンジンの反則手はエンジンの負けです。黒は五連、白は五連以上で勝ちます。黒の五連は同時にできる禁手より優先します。三々は直四へ伸ばす手自体の禁手も再帰的に調べます。
判定の参照先は [RIF 国際ルール 3・9](https://www.renju.net/rifrules/) です。**タラグチ10などの正式な開始手順はまだ実装していません。**

最初の3手を除いてパス可能で、連続2パス・満盤は引き分けです。［投了］で終局します。持ち時間なしで、エンジン初期化の待機は120秒、着手応答は15秒が上限です。通信異常は対局エラーとして保存します。
対局中も棋譜を戻せます。閲覧中は着手できず、エンジンの応答が来ても表示局面を維持します。［最新へ］で続行します。

終局・中断時の保存先は `%LOCALAPPDATA%/OasisRenju/LocalMatch/Records/<日時-ID>/` です。`record.json` に開始方式・対局者・エンジン名と版・着手・結果を、`engine.log` に通信を保存します。［対局準備へ］で中断保存して次の一局を準備できます。ウィンドウを閉じると子エンジンも終了します。保存したファイルを GUI で開き直す機能は今後対応します。

### v0.2.1 の診断ログ（ローカル開発版）

起動直後から `%LOCALAPPDATA%/OasisRenju/Logs/session-*.jsonl` へ時刻付きで記録します。起動した版・exe・作業フォルダー・OS/.NET・描画設定とアダプター・初期化の進行・ウィンドウの状態・色やエンジンの選択・着手と拒否理由・棋譜移動・エンジン応答時間・終局や中断・例外の内部原因とスタックを追えます。
書込みはイベントごとにフラッシュし、描画の毎フレームやマウス移動は記録しません。1ファイル約2MiBで分割し、新しい40ファイルを保持します（別プロセスが使用中のファイルは削除しません）。通常の保存先が使えないときは `%TEMP%/OasisRenju/Logs` へ保存を試みます。

エンジン通信は対局フォルダーの `engine.log` に逐次追記し、棋譜も一手ごとに `record.json` を更新します。対局中は `result: running`、終局・中断後に結果へ更新します。異常終了した場合も直前までの棋譜を残し、対局ファイルの `sessionLog` で診断ログと結び付けます。
起動エラーでは `last-error.log` に詳細を保存し、ダイアログに実際の保存先を表示します。ログはローカル保存で、自動送信しません。起動引数の値やロビーの起動要求全文は記録しません。

このログ強化は既存の v0.2.0 配布版には含まれません。ソースまたは v0.2.1 のローカルビルドを使ってください。

### エンジン同士の対局（v0.3.0 ローカル版）

準備画面の［対局モード］を「エンジン vs エンジン」に切り替えます。黒番・白番の欄をクリックして、それぞれのエンジンを選べます。同じ Silicone を両方に指定できます。黒白は必ず別プロセスで、通信ストリームと状態も別々です。観戦時は一手ごとに約350msの間隔を設け、［一時停止］［再開］［対局を中断］を操作できます。棋譜を戻している間は表示局面を維持します。

```powershell
# 自己対局の準備画面を開く
dotnet run -- --self-play
# 描画を初期化せず、Silicone 同士で10局。局ごとに新しい2プロセスを起動
dotnet run -- --self-play --headless --games 10 --output artifacts/selfplay
# 配置済み exe を待機・終了コードの検査付きで実行
./scripts/Run-SelfPlay.ps1 -Games 10 -Output artifacts/selfplay
# 別の配置場所の exe を指定
./scripts/Run-SelfPlay.ps1 -Executable artifacts/OasisRenju-v0.3.0-selfplay/OasisRenju.exe -Games 2 -Output artifacts/selfplay
```

`--headless` では `--engine <exe/dll>` で両者に同じエンジン、`--black-engine` と `--white-engine` で別々のエンジンを指定できます。画面からの起動と同じ対局進行・合法手判定を使います。終了コードは正常0、対局エラー/エンジン反則1、中止130です。バッチ中のエラーでは後続局を開始しません。

指定した出力フォルダー（未指定なら `%LOCALAPPDATA%/OasisRenju/LocalMatch/SelfPlay`）の下に毎回別の `selfplay-日時-ID/` を作成し、各局の `game-0001/record.json`、黒白別の `black-engine.log` / `white-engine.log`、両者を区別した `engine.log`、全局の `summary.json` を保存します。棋譜の schemaVersion 2 は、黒白それぞれの種別・エンジン名・版・登録名・プロセスID・実行本体の SHA-256 と開始・終了時刻を持ちます。終局・中断・エラー時に両方の子プロセスを終了します。

これらを将来の定期自己対局・分析記事の入力に使えます。ワラベンチャーへの記事投稿は、この版ではまだ接続していません。

### 切替ラッパーと30分毎の連続対局（v0.4.0）

準備画面の対局モードを［連続対局（30分毎・±2分）］にし、対象系統を選んで開始します。最初の1局はすぐ開始し、その後の開始予定に±2分の一様ジッターを付けます。対局の重複起動はせず、長引いた局・スリープ復帰による期限超過では過去の予定をまとめて実行しません。終了局面と次局予定時刻を表示し、［連続対局を停止］やウィンドウを閉じる操作で停止します。アプリ起動中に動く機能で、Windows の常駐サービスや Codex の定期タスクを登録するものではありません。

系統本体の棚は `%LOCALAPPDATA%/OasisRenju/EngineSwitch/slots.json`、常用主系の制御は `instances/black/engine-switch.json` と `instances/white/engine-switch.json` に分かれます。**棚に共通の primary はありません。** 各インスタンスは自分の primary、切替要求、受付結果、状態記録を持ち、双方の engines が同じ1～9系の本体を参照できます。各局の比較用設定も `switch-snapshot/black/` と `white/` に独立保存し、2系対3系、次は3系対2系のように常用主系と候補を比較します。対局中の本体や参照先は交換しません。

初期の1～3系は同じ Silicone 本体を参照します。系統番号を変えただけでは成長と判定しません。新版を開発・publishしたら、次のコマンドで未使用の系統へ配置できます。

```powershell
./scripts/Update-SwitchSlot.ps1 -Slot 1 -SourceDirectory ../KifuwarabeRenjuSilicone/artifacts/engine -Executable artifacts/OasisRenju-v0.4.0-continuous/OasisRenju.exe
```

配置は新しい `versions/slot-N-日時-ID/` にコピーして棚の参照先を更新する方式です。既存の実行ファイルは上書きしません。どちらかの常用主系・採用待ちの系統への配置は拒否するので、空いている番号を使ってください。ソースコードの改良・新しい版のビルドは別工程です。

自動昇格の初期条件は、**現行の常用主系の本体と比較して40局以上、候補が黒・白で各20局以上、得点率65%以上**です。黒白から同数の棋譜を使い、勝ち1・引き分け0.5・負け0で数えます。同じSHA-256、別ルール、中断・エラーの対局は昇格根拠にしません。改版した本体は別集計になります。設定は棚の `promotion-policy.json` で変更できます。

基準達成後は、該当インスタンスだけに切替要求を作り、次局境界で Shared の `EngineSwitchController` に採用させます。根拠棋譜・版のSHA-256・得点率・受付結果は各インスタンスの `promotion-decisions/` に残ります。黒の昇格で白の主系を変更しません。画面のカードにはその局で実際に使った系統、下部には比較基準となる黒白それぞれの常用主系を表示します。

棋譜の保存先は `%LOCALAPPDATA%/OasisRenju/LocalMatch/Continuous/`。初登場の序盤8手（回転・反転を同一視）や初使用の本体を `article-candidate.json` / `.md` に残し、同じ棋譜を重複して候補にしません。昇格の比較根拠も記事素材にできます。初登場の変化や採用基準の達成を、一般的な棋力向上の証明とは扱いません。記事の選定・編集・ワラベンチャーへの公開は別工程です。

```powershell
# 画面を開く
dotnet run -- --continuous
# 画面なしで連続対局（Ctrl+Cで停止）。各組合せは黒白交換して巡回
dotnet run -- --continuous --headless --slots 1,2,3 --output artifacts/continuous
# インスタンスを指定した手動の次回主系変更（棚ルートではなく制御ルート）
dotnet run -- --request-primary 3 --switch-root "$env:LOCALAPPDATA/OasisRenju/EngineSwitch/instances/black"
```

## GUI プレビュー「夜の水盤」

深い青緑の水盤、黒曜石と真珠をイメージした石、着手の波紋、ゆっくり浮かぶ光を描画します。画像素材のダウンロードは不要です。Windows と .NET 8 SDK 以降で起動できます。

```powershell
dotnet run -- --board
dotnet run -- --demo
```

- 交点をクリック：黒白交互に着手。最後の石を金色の輪で表示します。
- ［最初］［前へ］［次へ］［最新へ］、または左右キー・Home / End：棋譜を移動します。
- 盤の下の時間軸：クリックまたはドラッグで表示局面を選びます。
- 棋譜を閲覧中は着手できません。［最新へ］で対局を再開できます。
- ［デモ棋譜］：サンプル局面に置き換えます。［盤をクリア］：全着手を消します。どちらも現在の棋譜を置き換えます。
- ウィンドウはサイズ変更可能です。縦横比を保ち、クリック位置も追従します。

`--board` / `--demo` は従来の自由配置プレビューです。このモードではルール判定せず、終了すると棋譜は失われます。通常の起動または `--local-match` が人間対エンジンの入口です。

```powershell
# 棋譜モデルのチェック（画面は開きません）
dotnet run -- --checks
# デモ画面を PNG に保存して終了（描画可能なデスクトップが必要）
dotnet run -- --capture artifacts/water-board.png
# 実エンジン通信・合法手・終局・人間の黒白・中断・異常応答・登録を検証
dotnet run --project tests/OasisRenju.Checks.csproj -c Release
# 準備画面、および人間初手に実エンジンが応答した画面を保存して終了
dotnet run -- --capture-room artifacts/local-match-setup.png
dotnet run -- --play-smoke artifacts/local-match-playing.png
```

`OasisRenju.Rules` がルール判定を所有し、GUI と Silicone が同じライブラリーを参照します。ゲームオアシスとの起動契約は OasisShogi と同じ公開ソース `GameOasis.Shared/LocalApplications/LocalApplication.cs` をリンクします。本体のソースは変更しません。別配置の場合は `-p:GameOasisRoot=<KifuwarabeGo2026のパス>` を指定できます。

## 初版の目標

- 15路盤で思考エンジン同士が一局対戦し、終局後に棋譜をたどれるようにする。
- 黒の禁手と勝敗を判定する。基本ルールと珠型を選ぶ手順を分け、最初の珠型にはタラグチ10を予定する。 [国際連珠ルール](https://www.renju.net/rifrules/) · [タラグチ10の開始手順](https://www.renju.net/starting/)
- 結果、棋譜、珠型、エンジンの名前と版を保存し、ワラベンチャーの対局記事に使えるようにする。

思考エンジンは [KifuwarabeRenjuSilicone](https://github.com/muzudho/KifuwarabeRenjuSilicone) で開発します。
