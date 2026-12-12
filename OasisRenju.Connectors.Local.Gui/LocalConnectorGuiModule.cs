namespace OasisRenju.Connectors.Local.Gui;

using GameOasis.Shared.Connectors;
using GameOasis.Shared.Gui.Connectors;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using StationeryUI.MonoGame.Controls.Button;

public sealed class LocalConnectorGuiModule : IConnectorGuiModule, IDisposable
{
    public const string ConnectorId = "io.github.muzudho.oasisrenju.connectors.local";
    public const string ConnectionId = "renju-local";
    private ConnectorGuiContext host = null!;
    private readonly LocalConnector connector = new();
    private LocalConnectorSettings settings = new();
    private bool watching;
    private string? message;
    private KeyboardState prior;
    private LeagueRegistration[] entryRows=[];
    private int entryPage;
    private DateTime nextEntryRefresh;
    private readonly Button start = new(new(170, 720, 410, 64), "連続対局を開始", .4f);
    private readonly Button stop = new(new(610, 720, 300, 64), "停止", .4f);
    private readonly Button watch = new(new(940, 720, 300, 64), "観戦", .4f);
    private readonly Button lobby = new(new(1430, 130, 300, 64), "ロビーへ", .4f);
    private readonly Button slots = new(new(170, 510, 650, 64), "", .4f);
    private readonly Button import = new(new(170, 610, 650, 64), "設定 JSON を読み込む", .38f);
    private readonly Button back = new(new(1430, 220, 300, 64), "接続画面へ", .35f);
    private int preset;
    private static readonly int[][] Presets = [[2, 3], [1, 2], [1, 3], [1, 2, 3]];
    private readonly string settingsPath;
    public LocalConnectorGuiModule() : this(LocalConnectorSettings.DefaultPath) { }
    public LocalConnectorGuiModule(string settingsPath) { this.settingsPath = Path.GetFullPath(settingsPath); }
    public string Id => ConnectorId;
    public string Title => "連珠ローカル対局コネクター";
    public string Caption => "プレイルームを開かずに連続自己対局";
    public bool IsOpen { get; private set; }
    public bool IsRunning => connector.IsRunning;
    public string ScreenPath => watching ? "Connectors/Renju/Watch" : "Connectors/Renju/Connection";
    public string Breadcrumb => "LOBBY > RENJU > " + (watching ? "WATCH" : "LOCAL MATCH");
    public IReadOnlyList<ConnectorProfileFile> ProfileFiles => [new(settingsPath, "RenjuConnector/settings.local.json")];
    public void Initialize(ConnectorGuiContext context)
    {
        host = context;
        context.RegisterConnection(ConnectionId, Activity, connector.StopAsync, Dispose);
        try { settings = LocalConnectorSettings.Load(settingsPath); settings.Validate(); settings.PublishRecordFolders(); }
        catch (Exception e) when (e is not OutOfMemoryException) { message = "設定を確認してください: " + e.Message; }
        if(settings.LeagueEnabled){start.Bounds=new(170,850,410,64);stop.Bounds=new(610,850,300,64);watch.Bounds=new(940,850,300,64);import.Bounds=new(970,930,650,50);}
    }
    public void Open() { IsOpen = true; watching = false; RefreshEntries(); }
    private void RefreshEntries()
    {
        try{entryRows=CandidateInbox.Read(settings.GameOasisDataDirectory).OrderBy(e=>e.Id.StartsWith("io.github.muzudho.renju-league-")?0:1).ToArray();}
        catch(Exception e)when(e is IOException or System.Text.Json.JsonException){message=e.Message;}
        nextEntryRefresh=DateTime.UtcNow.AddSeconds(2);
    }
    public void Hide() { IsOpen = false; watching = false; }
    public bool OpenConnection(string connectionId, bool watch)
    {
        if (connectionId != ConnectionId) return false;
        IsOpen = true; watching = watch; return true;
    }
    private ConnectorActivity Activity()
    {
        var state = connector.Snapshot;
        return new(connector.IsRunning, state.Phase, state.Status, state.Stones?.Length ?? 0, state.Stones is not null);
    }
    public void Click(Point point)
    {
        try
        {
            if (lobby.IsHit(point)) { Hide(); host.ReturnToLobby(); return; }
            if (watching) { if (back.IsHit(point)) watching = false; return; }
            if(settings.LeagueEnabled)
            {
                if(new Rectangle(170,930,360,50).Contains(point)){entryPage=(entryPage+1)%Math.Max(1,(entryRows.Length+8)/9);return;}
                if(!connector.IsRunning)
                    for(int i=0;i<9;i++)if(new Rectangle(170,330+i*52,780,46).Contains(point)&&entryPage*9+i<entryRows.Length)
                    {
                        var ids=(settings.SelectAllEntries?entryRows.Take(9).Select(e=>e.Id):settings.EntryIds).ToHashSet();string id=entryRows[entryPage*9+i].Id;
                        if(!ids.Remove(id)){if(ids.Count>=9){message="参加者は最大9名です。";return;}ids.Add(id);}
                        settings=settings with{SelectAllEntries=false,EntryIds=ids.ToArray()};return;
                    }
            }
            if (stop.IsHit(point)) { _ = connector.StopAsync(); return; }
            if (watch.IsHit(point)) { watching = true; return; }
            if (connector.IsRunning) return;
            if (slots.IsHit(point)) { preset = (preset + 1) % Presets.Length; settings = settings with { Slots = Presets[preset].ToArray() }; }
            else if (import.IsHit(point))
            {
                string? path = host.OpenFile("連珠コネクター設定", ["*.json"]);
                if (path is not null) { var candidate = LocalConnectorSettings.Load(path); candidate.Validate(); settings = candidate; message = "設定を読み込みました（開始時に保存）"; }
            }
            else if (start.IsHit(point))
            {
                if (!host.CanStart(ConnectionId)) { message = "停止処理の完了を待ってください。"; return; }
                var package = host.FindConnector("RENJU") ?? throw new InvalidOperationException("コネクターを登録し直してください。");
                settings.Save(settingsPath);
                connector.Start(settings, Path.GetDirectoryName(package.Executable)!);
                host.Started(ConnectionId, new(Title, "連珠", settings.LeagueEnabled?"連珠リーグ / 最大9エントリー":"ローカル / " + string.Join("・", settings.Slots) + "系", "Silicone（黒白は別プロセス）"));
                host.Log("連珠連続対局開始", string.Join(",", settings.Slots)); message = null;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { message = e.Message; host.Log("連珠コネクター操作失敗", e.GetType().Name); }
    }
    public void UpdateKeyboard(KeyboardState keyboard, GameTime time, bool acceptsInput)
    {
        if(DateTime.UtcNow>=nextEntryRefresh)RefreshEntries();
        if (IsOpen && acceptsInput && keyboard.IsKeyDown(Keys.Escape) && prior.IsKeyUp(Keys.Escape))
        { if (watching) watching = false; else { Hide(); host.ReturnToLobby(); } }
        prior = keyboard;
    }
    public bool TryInputCharacter(char value) => false;
    public void Draw(Point physicalMouse)
    {
        var state = connector.Snapshot;
        var draw = host.Drawing(); var mouse = draw.ToVirtualPoint(physicalMouse);
        draw.Begin(); host.DrawBackground();
        draw.FillRectangle(new(100, 76, 1720, 932), new Color(7, 22, 32));
        void Text(string value, int x, int y, int width = 1500, float scale = .4f) => draw.DrawDynamicText(value, new(x, y, width, 48), Color.White, scale);
        void DrawButton(Button button)
        {
            var bounds = button.Bounds;
            draw.FillRoundedRectangle(bounds, 3, !button.IsEnabled ? new Color(22, 29, 35) : bounds.Contains(mouse) ? new Color(48, 79, 87) : new Color(32, 48, 60));
            draw.DrawRectangle(bounds, 1, new Color(103, 144, 151));
            // The host's fixed SpriteFont may omit Japanese glyphs; dynamic text uses its platform rasterizer.
            draw.DrawDynamicText(button.Label, new(bounds.X + 20, bounds.Y + 6, bounds.Width - 40, bounds.Height - 12), button.IsEnabled ? Color.White : new Color(100, 118, 124), button.LabelScale);
        }
        Text(Title, 170, 130, 1200, .6f); DrawButton(lobby);
        string phase = state.Phase switch { "Playing" => "対局中", "Waiting" => "待機中", "Stopping" => "停止処理中", "Error" => "エラー", _ => "停止中" };
        Text(phase + " / " + state.Status, 170, 220, 1200);
        if (watching)
        {
            DrawButton(back);
            const int left = 230, top = 320, step = 36;
            var grid = new Color(69, 128, 132);
            draw.FillRectangle(new(left - 20, top - 20, step * 14 + 40, step * 14 + 40), new Color(22, 58, 65));
            for (int i = 0; i < 15; i++)
            {
                draw.FillRectangle(new(left, top + i * step, step * 14, 1), grid);
                draw.FillRectangle(new(left + i * step, top, 1, step * 14), grid);
                draw.DrawDynamicText(((char)('A' + i)).ToString(), new(left + i * step - 6, top + 14 * step + 12, 30, 30), Color.White, .25f);
                draw.DrawDynamicText((15 - i).ToString(), new(left - 40, top + i * step - 12, 34, 30), Color.White, .25f);
            }
            foreach (var stone in (state.Stones ?? []).Where(s => s.X is >= 0 and < 15 && s.Y is >= 0 and < 15))
                draw.DrawCircleSurface(new(left + stone.X * step - 15, top + stone.Y * step - 15, 30, 30), stone.Colour == 1 ? new Color(7, 15, 25) : new Color(225, 241, 231));
            Text("黒: " + state.Black, 850, 350, 850);
            Text("白: " + state.White, 850, 410, 850);
            Text($"{state.Stones?.Length ?? 0} 手 / 完了 {state.CompletedGames} 局", 850, 480, 850);
            Text("この画面を閉じても対局は続きます。", 850, 600, 850, .33f);
        }
        else
        {
            if(settings.LeagueEnabled)
            {
                Text($"リーグ / 完了 {state.CompletedGames} 局 / {settings.IntervalSeconds/60:0.##} 分 ± {settings.JitterSeconds/60:0.##} 分",170,280,1500,.32f);
                for(int i=0;i<9;i++)
                {
                    int index=entryPage*9+i;if(index>=entryRows.Length)break;var entry=entryRows[index];
                    bool selected=settings.SelectAllEntries?index<9:settings.EntryIds.Contains(entry.Id);
                    draw.FillRectangle(new(170,330+i*52,780,46),selected?new Color(25,65,72):new Color(20,32,40));
                    Text((selected?"☑ ":"☐ ")+entry.Name,190,330+i*52,740,.3f);
                }
                if(entryRows.Length==0)Text("連珠のコンピューターエントリーを登録してください。",170,350,780,.32f);
                Text("順位 / 勝－分－敗 / 得点率",1030,280,700,.32f);
                int rank=0;foreach(var row in (state.Standings??[]).Where(s=>s.Active).Take(9))
                {
                    Text($"{++rank}. {row.Name}",1030,330+(rank-1)*52,700,.28f);
                    Text($"{row.Wins}－{row.Draws}－{row.Losses} / {(row.Games==0?0:row.Points/row.Games):P0} / {row.Version.Split('+')[0]}",1030,351+(rank-1)*52,700,.23f);
                }
                start.Bounds=new(170,850,410,64);stop.Bounds=new(610,850,300,64);watch.Bounds=new(940,850,300,64);import.Bounds=new(970,930,650,50);
                start.IsEnabled=!connector.IsRunning;stop.IsEnabled=connector.IsRunning;watch.IsEnabled=state.Stones is not null;import.IsEnabled=!connector.IsRunning;
                DrawButton(start);DrawButton(stop);DrawButton(watch);DrawButton(import);
                DrawButton(new Button(new(170,930,360,50),$"参加者一覧 {entryPage+1} / {Math.Max(1,(entryRows.Length+8)/9)}",.3f));
                if(message is not null)Text(message,170,985,1500,.24f);
                draw.End();return;
            }
            Text($"完了 {state.CompletedGames} 局 / 黒白のエンジンを別々に起動して対局", 170, 310);
            Text($"間隔 {settings.IntervalSeconds / 60:0.##} 分 ± {settings.JitterSeconds / 60:0.##} 分", 170, 400);
            // Labels use ordinary host drawing so no additional graphics device is constructed.
            start.IsEnabled = slots.IsEnabled = import.IsEnabled = !connector.IsRunning;
            stop.IsEnabled = connector.IsRunning; watch.IsEnabled = state.Stones is not null;
            slots.Label = "対象: " + string.Join("・", settings.Slots) + "系（停止中に変更）";
            DrawButton(slots); DrawButton(import);
            DrawButton(start); DrawButton(stop); DrawButton(watch);
            Text("ロビー・接続状況へ戻っても継続。ゲームオアシス終了時は停止。", 170, 825, 1500, .32f);
            Text("棋譜: " + settings.OutputDirectory, 170, 885, 1500, .28f);
            if (message is not null) Text(message, 170, 945, 1500, .3f);
        }
        draw.End();
    }
    public void Dispose() { connector.Dispose(); }
}
