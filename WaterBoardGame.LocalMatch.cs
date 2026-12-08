using Microsoft.Xna.Framework;
using Color = Microsoft.Xna.Framework.Color;
using Rectangle = Microsoft.Xna.Framework.Rectangle;

internal sealed partial class WaterBoardGame
{
    private readonly List<EngineSpec> roomEngines = [];
    private int blackEngine, whiteEngine, activeSeat = 2, humanColour = 1;
    private bool roomSetup, playSmoke, selfPlay;
    private LocalMatch? match;
    private string setupNotice = "黒は中央 H8 から。あなたの色とエンジンを選んで開始。";
    private readonly Rectangle modeButton = new(116, 282, 560, 44), blackEngineButton = new(116, 380, 560, 48), whiteEngineButton = new(116, 490, 560, 48);
    private readonly Rectangle colourButton = new(328, 550, 348, 42);
    private readonly Rectangle browseButton = new(116, 550, 200, 42), startButton = new(826, 663, 245, 57);
    private readonly Rectangle backToSetup = new(934, 738, 160, 36);
    private static string Short(string s, int count) => s.Length <= count ? s : s[..(count - 1)] + "…";

    private void InitializeRoom(IReadOnlyList<EngineSpec>? engines)
    {
        roomSetup = true;
        if (engines is not null) roomEngines.AddRange(engines);
        if (EngineSpec.Default() is { } fallback)
        {
            int index = roomEngines.FindIndex(e => e.Options is not { Count: > 0 } && string.Equals(e.Executable, fallback.Executable, StringComparison.OrdinalIgnoreCase));
            if (index < 0) roomEngines.Insert(0, fallback);
            else blackEngine = whiteEngine = index;
        }
        AppLog.Write("ui.setup.open", new { candidates = roomEngines.Count, blackEngine, whiteEngine, humanColour, selfPlay });
    }
    private void StartMatch()
    {
        if (roomEngines.Count == 0) { setupNotice = "エンジンを追加してください。"; return; }
        AppLog.Write("ui.match.start", new { humanColour, selfPlay, black = roomEngines[blackEngine].Name, white = roomEngines[whiteEngine].Name });
        string? recordDirectory = playSmoke && capture is not null ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(capture)!, "smoke-records", Guid.NewGuid().ToString("N")) : null;
        match = new(selfPlay || humanColour != 1 ? roomEngines[blackEngine] : null, selfPlay || humanColour != 2 ? roomEngines[whiteEngine] : null, directory: recordDirectory, moveDelayMilliseconds: selfPlay ? 350 : 0);
        record = match.Record; roomSetup = false; rippleStart = -10;
    }
    private void ReturnToSetup()
    {
        AppLog.Write("ui.setup.return");
        match?.Dispose(); match = null;
        record = new(); roomSetup = true; dragging = false;
        setupNotice = "対局は記録しました。設定を選んでもう一局どうぞ。";
    }
    private void TickRoom()
    {
        if (playSmoke && roomSetup) StartMatch();
        if (match is null) return;
        if (match.Tick() && record.Cursor == record.Moves.Count && record.Moves.Count > 0)
        {
            var last = record.Moves[^1];
            if (last.X >= 0) { ripple = Position(last.X, last.Y); rippleStart = seconds; }
        }
        if (playSmoke && match.HumanTurn && record.Moves.Count == 0) match.HumanMove(new(7, 7));
        if (playSmoke && (match.Result == "error" || (!selfPlay && match.Result is not null) || seconds > 140)) throw new InvalidOperationException("Play-room smoke failed: " + match.Notice);
    }
    private void UpdateSetup(bool pressed)
    {
        if (!pressed) return;
        if (modeButton.Contains(mouse)) { selfPlay = !selfPlay; AppLog.Write("ui.mode", new { selfPlay }); }
        if (!selfPlay && colourButton.Contains(mouse)) { humanColour = humanColour == 1 ? 2 : 1; activeSeat = humanColour == 1 ? 2 : 1; AppLog.Write("ui.colour", new { humanColour }); }
        if (roomEngines.Count > 0)
        {
            if (blackEngineButton.Contains(mouse) && (selfPlay || humanColour != 1)) { activeSeat = 1; blackEngine = (blackEngine + 1) % roomEngines.Count; AppLog.Write("ui.engine.select", new { colour = 1, name = roomEngines[blackEngine].Name }); }
            if (whiteEngineButton.Contains(mouse) && (selfPlay || humanColour != 2)) { activeSeat = 2; whiteEngine = (whiteEngine + 1) % roomEngines.Count; AppLog.Write("ui.engine.select", new { colour = 2, name = roomEngines[whiteEngine].Name }); }
        }
        if (browseButton.Contains(mouse))
        {
            using var dialog = new System.Windows.Forms.OpenFileDialog
            {
                Title = "renju-json-v1 対応エンジンを選択", Filter = "Engine (*.exe;*.dll)|*.exe;*.dll", CheckFileExists = true
            };
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                roomEngines.Add(new(System.IO.Path.GetFileNameWithoutExtension(dialog.FileName), dialog.FileName));
                if (activeSeat == 1) blackEngine = roomEngines.Count - 1; else whiteEngine = roomEngines.Count - 1;
                AppLog.Write("ui.engine.add", new { executable = dialog.FileName });
            }
        }
        if (startButton.Contains(mouse)) StartMatch();
    }
    private void DrawSetup()
    {
        Fill(new(76, 145, 1048, 590), new(13, 35, 46));
        Label("連珠ローカルマッチ", 108, 170, 32, Bright);
        Label("夜の水盤で、まずは一局。", 111, 220, 18, Mist);
        Button(modeButton, selfPlay ? "対局モード：エンジン vs エンジン    ↔ 切替" : "対局モード：人間 vs エンジン    ↔ 切替");
        Label("01   BLACK / 黒番", 113, 345, 16, Aqua);
        Button(blackEngineButton, !selfPlay && humanColour == 1 ? "あなた（黒・先手）" : EngineLabel(blackEngine), selfPlay || humanColour != 1);
        Label("02   WHITE / 白番", 113, 455, 16, Aqua);
        Button(whiteEngineButton, !selfPlay && humanColour == 2 ? "あなた（白・後手）" : EngineLabel(whiteEngine), selfPlay || humanColour != 2);
        Button(browseButton, "エンジンを追加…");
        if (!selfPlay) Button(colourButton, "あなたの黒白を交換");
        else Label("黒白の欄をクリックして個別に選択", 328, 559, 16, Mist);
        Label("R E N J U   /   F I R S T   M A T C H", 746, 291, 14, Gold);
        Label("15路盤・黒の初手は中央", 748, 334, 20, Bright);
        Label("黒の三々・四々・長連を検査", 748, 380, 18, Mist);
        Label("黒は五連、白は五連以上で勝ち", 748, 420, 18, Mist);
        Label("持ち時間なし / エンジン応答15秒", 748, 460, 17, Mist);
        Label("タラグチ10の交換・選択は未対応", 748, 500, 17, Gold);
        Label("終局・中断時に棋譜を自動保存", 748, 540, 17, Mist);
        Label(selfPlay ? "同じエンジンでも、黒白で独立した2プロセスを起動。" : Short(setupNotice, 47), 111, 635, 17, Gold);
        Button(startButton, "対局をはじめる  →", roomEngines.Count > 0);
        Label("OASIS RENJU   ·   LOCAL PLAY ROOM", 110, 777, 14, Aqua);
        Label("エンジンは連珠専用通信で起動時に確認します。", 110, 804, 15, Mist);
    }
    private string EngineLabel(int index) => roomEngines.Count == 0 ? "エンジン未選択" : Short(roomEngines[index].Name, 36) + $"  [{index + 1}/{roomEngines.Count}]";
}
