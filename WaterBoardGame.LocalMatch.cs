using Microsoft.Xna.Framework;
using Color = Microsoft.Xna.Framework.Color;
using Rectangle = Microsoft.Xna.Framework.Rectangle;

internal sealed partial class WaterBoardGame
{
    private readonly List<EngineSpec> roomEngines = [];
    private int selectedEngine, humanColour = 1;
    private bool roomSetup, playSmoke;
    private LocalMatch? match;
    private string setupNotice = "黒は中央 H8 から。あなたの色とエンジンを選んで開始。";
    private readonly Rectangle colourButton = new(116, 330, 390, 55), selectEngineButton = new(116, 480, 560, 55);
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
            else selectedEngine = index;
        }
        AppLog.Write("ui.setup.open", new { candidates = roomEngines.Count, selectedEngine, humanColour });
    }
    private void StartMatch()
    {
        if (roomEngines.Count == 0) { setupNotice = "エンジンを追加してください。"; return; }
        AppLog.Write("ui.match.start", new { humanColour, engine = roomEngines[selectedEngine].Name });
        match = new(roomEngines[selectedEngine], humanColour);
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
        if (playSmoke && (match.Result is not null || seconds > 140)) throw new InvalidOperationException("Play-room smoke failed: " + match.Notice);
    }
    private void UpdateSetup(bool pressed)
    {
        if (!pressed) return;
        if (colourButton.Contains(mouse)) { humanColour = humanColour == 1 ? 2 : 1; AppLog.Write("ui.colour", new { humanColour }); }
        if (selectEngineButton.Contains(mouse) && roomEngines.Count > 0) { selectedEngine = (selectedEngine + 1) % roomEngines.Count; AppLog.Write("ui.engine.select", new { selectedEngine, name = roomEngines[selectedEngine].Name }); }
        if (browseButton.Contains(mouse))
        {
            using var dialog = new System.Windows.Forms.OpenFileDialog
            {
                Title = "renju-json-v1 対応エンジンを選択", Filter = "Engine (*.exe;*.dll)|*.exe;*.dll", CheckFileExists = true
            };
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                roomEngines.Add(new(System.IO.Path.GetFileNameWithoutExtension(dialog.FileName), dialog.FileName));
                selectedEngine = roomEngines.Count - 1;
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
        Label("01   YOUR SIDE", 113, 288, 16, Aqua);
        Button(colourButton, humanColour == 1 ? "あなた：黒（先手）    ↔ 白に変更" : "あなた：白（後手）    ↔ 黒に変更");
        Label("02   OPPONENT ENGINE", 113, 426, 16, Aqua);
        Button(selectEngineButton, roomEngines.Count == 0 ? "エンジン未選択" : Short(roomEngines[selectedEngine].Name, 42) + $"   [{selectedEngine + 1}/{roomEngines.Count}]");
        Button(browseButton, "エンジンを追加…");
        Label("クリックで登録候補を切り替えます。", 328, 559, 16, Mist);
        Label("R E N J U   /   F I R S T   M A T C H", 746, 291, 14, Gold);
        Label("15路盤・黒の初手は中央", 748, 334, 20, Bright);
        Label("黒の三々・四々・長連を検査", 748, 380, 18, Mist);
        Label("黒は五連、白は五連以上で勝ち", 748, 420, 18, Mist);
        Label("持ち時間なし / エンジン応答15秒", 748, 460, 17, Mist);
        Label("タラグチ10の交換・選択は未対応", 748, 500, 17, Gold);
        Label("終局・中断時に棋譜を自動保存", 748, 540, 17, Mist);
        Label(Short(setupNotice, 47), 111, 635, 17, Gold);
        Button(startButton, "対局をはじめる  →", roomEngines.Count > 0);
        Label("OASIS RENJU   ·   LOCAL PLAY ROOM", 110, 777, 14, Aqua);
        Label("エンジンは連珠専用通信で起動時に確認します。", 110, 804, 15, Mist);
    }
}
