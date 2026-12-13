using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Color = Microsoft.Xna.Framework.Color;
using Rectangle = Microsoft.Xna.Framework.Rectangle;
using Point = Microsoft.Xna.Framework.Point;
using Keys = Microsoft.Xna.Framework.Input.Keys;
using ButtonState = Microsoft.Xna.Framework.Input.ButtonState;
using D = System.Drawing;

internal sealed partial class WaterBoardGame : Game
{
    private const int Width = 1200, Height = 850;
    private const float Left = 100, Top = 156, Step = 36;
    private static readonly Color Mist = new(174, 209, 211), Bright = new(227, 242, 235), Gold = new(224, 190, 130), Aqua = new(89, 211, 199);
    private BoardRecord record = new();
    private readonly string? capture;
    private SpriteBatch batch = null!;
    private Texture2D pixel = null!, disc = null!, blackStone = null!, whiteStone = null!;
    private RenderTarget2D canvas = null!;
    private readonly Dictionary<(string, int), Texture2D> text = [];
    private MouseState lastMouse;
    private KeyboardState lastKeys;
    private Vector2 mouse;
    private double seconds, rippleStart = -10;
    private Vector2 ripple;
    private bool dragging;
    private int frames;
    private bool firstFrameLogged;
    private Rectangle viewport;
    private readonly Rectangle timeline = new(92, 749, 560, 24);
    private readonly Rectangle[] buttons = [new(92, 790, 116, 36), new(218, 790, 116, 36), new(344, 790, 116, 36), new(470, 790, 182, 36)];
    private readonly Rectangle demoButton = new(760, 686, 160, 40), clearButton = new(934, 686, 160, 40);

    public WaterBoardGame(bool demo, string? capture, bool localMatch = false, IReadOnlyList<EngineSpec>? engines = null, bool playSmoke = false, bool engineSelfPlay = false, bool continuousMode = false, bool launchedByLobby = false)
    {
        this.launchedByLobby = launchedByLobby;
        this.capture = capture;
        this.playSmoke = playSmoke;
        selfPlay = engineSelfPlay;
        continuous = continuousMode;
        if (localMatch) InitializeRoom(engines);
        var graphics = new GraphicsDeviceManager(this) { PreferredBackBufferWidth = Width, PreferredBackBufferHeight = Height };
        graphics.DeviceCreated += (_, _) => AppLog.Write("graphics.device.created", new { adapter = GraphicsDevice.Adapter.Description, profile = GraphicsDevice.GraphicsProfile.ToString() });
        graphics.DeviceResetting += (_, _) => AppLog.Write("graphics.device.resetting");
        graphics.DeviceReset += (_, _) => AppLog.Write("graphics.device.reset");
        Window.ClientSizeChanged += (_, _) => AppLog.Write("window.resize", new { width = Window.ClientBounds.Width, height = Window.ClientBounds.Height });
        Activated += (_, _) => AppLog.Write("window.activated");
        Deactivated += (_, _) => AppLog.Write("window.deactivated");
        Exiting += (_, _) => AppLog.Write("window.exiting");
        AppLog.Write("graphics.configured", new { Width, Height, backend = "DesktopGL", profile = graphics.GraphicsProfile.ToString() });
        Window.Title = "OasisRenju · 夜の水盤";
        Window.AllowUserResizing = true;
        IsMouseVisible = true;
        if (demo) record.Demo();
    }

    protected override void LoadContent()
    {
        AppLog.Write("graphics.content.begin");
        batch = new(GraphicsDevice);
        pixel = new(GraphicsDevice, 1, 1); pixel.SetData([Color.White]);
        canvas = new(GraphicsDevice, Width, Height);
        disc = MakeDisc(null); blackStone = MakeDisc(false); whiteStone = MakeDisc(true);
        AppLog.Write("graphics.content.ready", new { width = GraphicsDevice.Viewport.Width, height = GraphicsDevice.Viewport.Height });
    }

    private Texture2D MakeDisc(bool? white)
    {
        const int size = 128;
        var data = new Color[size * size];
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
        {
            float nx = (x - 63.5f) / 62, ny = (y - 63.5f) / 62;
            float radius = MathF.Sqrt(nx * nx + ny * ny);
            float alpha = Math.Clamp((1 - radius) * 45, 0, 1);
            float light = MathF.Exp(-((nx + .32f) * (nx + .32f) + (ny + .4f) * (ny + .4f)) * 5);
            Color c = white is null ? Color.White : white.Value
                ? Color.Lerp(new(135, 168, 169), new(255, 253, 232), .34f + light * .66f)
                : Color.Lerp(new(5, 13, 22), new(83, 114, 128), light * .8f);
            data[y * size + x] = c * alpha;
        }
        var texture = new Texture2D(GraphicsDevice, size, size); texture.SetData(data); return texture;
    }

    private Rectangle Viewport()
    {
        float scale = Math.Min(GraphicsDevice.Viewport.Width / (float)Width, GraphicsDevice.Viewport.Height / (float)Height);
        int w = (int)(Width * scale), h = (int)(Height * scale);
        return new((GraphicsDevice.Viewport.Width - w) / 2, (GraphicsDevice.Viewport.Height - h) / 2, w, h);
    }

    protected override void Update(GameTime gameTime)
    {
        seconds = gameTime.TotalGameTime.TotalSeconds;
        var m = Mouse.GetState(); var k = Keyboard.GetState();
        viewport = Viewport();
        mouse = new((m.X - viewport.X) * Width / (float)Math.Max(1, viewport.Width), (m.Y - viewport.Y) * Height / (float)Math.Max(1, viewport.Height));
        bool pressed = m.LeftButton == ButtonState.Pressed && lastMouse.LeftButton == ButtonState.Released;
        bool Key(Keys key) => k.IsKeyDown(key) && lastKeys.IsKeyUp(key);
        TickRoom();
        if (roomSetup)
        {
            if (IsActive) UpdateSetup(pressed);
            lastMouse = m; lastKeys = k;
            base.Update(gameTime); return;
        }
        if (IsActive)
        {
            if (Key(Keys.Left)) SeekRecord(record.Cursor - 1, "key.left");
            if (Key(Keys.Right)) SeekRecord(record.Cursor + 1, "key.right");
            if (Key(Keys.Home)) SeekRecord(0, "key.home");
            if (Key(Keys.End)) SeekRecord(record.Moves.Count, "key.end");
            if (pressed)
            {
                if (timeline.Contains(mouse)) dragging = true;
                for (int i = 0; i < buttons.Length; i++) if (buttons[i].Contains(mouse))
                    SeekRecord(i switch { 0 => 0, 1 => record.Cursor - 1, 2 => record.Cursor + 1, _ => record.Moves.Count }, "button.navigation");
                if (demoButton.Contains(mouse)) { AppLog.Write("ui.action", new { action = match is null ? "demo" : match.IsSelfPlay ? "pause" : "pass" }); if (match is null && series is null) record.Demo(); else if (match is not null) { if (match.IsSelfPlay) match.TogglePause(); else match.HumanMove(OasisRenju.Rules.Move.Pass); } rippleStart = -10; }
                if (clearButton.Contains(mouse)) { AppLog.Write("ui.action", new { action = series is not null ? "stop-series" : match is null ? "clear" : "resign" }); if (series is not null) StopSeries(); else if (match is null) record.Clear(); else match.Resign(); rippleStart = -10; }
                if (match is not null && backToSetup.Contains(mouse)) ReturnToSetup();
                int x = (int)MathF.Round((mouse.X - Left) / Step), y = (int)MathF.Round((mouse.Y - Top) / Step);
                if (x >= 0 && x < 15 && y >= 0 && y < 15 && Vector2.Distance(mouse, Position(x, y)) < Step * .46f && (match is null ? !roomSetup && series is null && record.Place(x, y) : match.HumanMove(new(x, y))))
                { ripple = Position(x, y); rippleStart = seconds; }
            }
            if (dragging && m.LeftButton == ButtonState.Pressed)
                SeekRecord((int)MathF.Round(Math.Clamp((mouse.X - timeline.X) / timeline.Width, 0, 1) * record.Moves.Count), "timeline");
        }
        if (!IsActive || m.LeftButton == ButtonState.Released) dragging = false;
        lastMouse = m; lastKeys = k;
        base.Update(gameTime);
    }

    private static Vector2 Position(int x, int y) => new(Left + x * Step, Top + y * Step);
    private void SeekRecord(int cursor, string source)
    {
        int previous = record.Cursor; record.Seek(cursor);
        if (previous != record.Cursor) AppLog.Write("ui.review", new { source, previous, cursor = record.Cursor, total = record.Moves.Count });
    }
    private void Fill(Rectangle r, Color c) => batch.Draw(pixel, r, c);
    private void Line(Vector2 a, Vector2 b, Color c, float thickness = 1)
    {
        var d = b - a;
        batch.Draw(pixel, a, null, c, MathF.Atan2(d.Y, d.X), Vector2.Zero, new Vector2(d.Length(), thickness), SpriteEffects.None, 0);
    }
    private void Circle(Vector2 p, float radius, Color c, float thickness = 1)
    {
        for (int i = 0; i < 96; i++)
        {
            float a = i * MathHelper.TwoPi / 96, b = (i + 1) * MathHelper.TwoPi / 96;
            Line(p + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius, p + new Vector2(MathF.Cos(b), MathF.Sin(b)) * radius, c, thickness);
        }
    }
    private void Disc(Texture2D texture, Vector2 p, float radius, Color c) => batch.Draw(texture, p, null, c, 0, new(64), radius / 64, SpriteEffects.None, 0);
    private void Label(string value, int x, int y, int size, Color color)
    {
        if (!text.TryGetValue((value, size), out var texture))
        {
            using var font = new D.Font("Yu Gothic UI", size, D.FontStyle.Regular, D.GraphicsUnit.Pixel);
            using var measure = new D.Bitmap(1, 1);
            using var g0 = D.Graphics.FromImage(measure);
            var extent = g0.MeasureString(value, font);
            using var bitmap = new D.Bitmap((int)Math.Ceiling(extent.Width) + 4, (int)Math.Ceiling(extent.Height) + 4);
            using (var g = D.Graphics.FromImage(bitmap))
            {
                g.TextRenderingHint = D.Text.TextRenderingHint.AntiAliasGridFit;
                g.DrawString(value, font, D.Brushes.White, 0, 0);
            }
            var data = new Color[bitmap.Width * bitmap.Height];
            for (int j = 0; j < bitmap.Height; j++) for (int i = 0; i < bitmap.Width; i++)
                data[j * bitmap.Width + i] = Color.White * (bitmap.GetPixel(i, j).A / 255f);
            texture = new(GraphicsDevice, bitmap.Width, bitmap.Height); texture.SetData(data); text.Add((value, size), texture);
        }
        batch.Draw(texture, new Vector2(x, y), color);
    }
    private void Button(Rectangle r, string label, bool enabled = true)
    {
        Fill(r, r.Contains(mouse) && enabled ? new(34, 83, 88) : new(19, 46, 55));
        Line(new(r.Left, r.Bottom), new(r.Right, r.Bottom), enabled ? Aqua * .6f : Mist * .15f);
        Label(label, r.X + 13, r.Y + 7, 17, enabled ? Bright : Mist * .35f);
    }

    protected override void Draw(GameTime gameTime)
    {
        GraphicsDevice.SetRenderTarget(canvas);
        GraphicsDevice.Clear(new Color(6, 17, 28));
        batch.Begin(blendState: BlendState.AlphaBlend, samplerState: SamplerState.LinearClamp);
        for (int y = 0; y < Height; y += 4)
            Fill(new(0, y, Width, 4), Color.Lerp(new(7, 17, 31), new(12, 40, 48), y / (float)Height));
        for (int i = 0; i < 30; i++)
        {
            var p = new Vector2((i * 193 + 37) % Width, (float)((i * 137 + seconds * (3 + i % 3)) % Height));
            Disc(disc, p, 1.2f + i % 3 * .5f, Aqua * (.08f + .07f * (float)(1 + Math.Sin(seconds + i))));
        }
        Label("O A S I S   /   R E N J U", 70, 26, 17, Aqua);
        Label("夜の水盤", 68, 51, 36, Bright);
        Label("一石から、静けさが動き出す。", 310, 68, 17, Mist);
        Label("LOCAL BOARD   /   15 × 15", 858, 51, 16, Gold);
        Line(new(70, 110), new(1130, 110), Mist * .2f);

        if (roomSetup) { DrawSetup(); FinishDraw(); return; }

        Fill(new(69, 125, 566, 566), new(7, 22, 32));
        for (int y = 0; y < 550; y += 2)
            Fill(new(77, 133 + y, 550, 2), Color.Lerp(new(24, 69, 77), new(13, 44, 56), y / 550f));
        Line(new(77, 133), new(627, 133), Aqua * .5f);
        Line(new(77, 133), new(77, 683), Aqua * .3f);
        for (int i = 0; i < 15; i++)
        {
            Line(Position(0, i), Position(14, i), Aqua * .32f);
            Line(Position(i, 0), Position(i, 14), Aqua * .32f);
            Label(((char)('A' + i)).ToString(), (int)(Left + i * Step - 5), (int)(Top + 14 * Step + 10), 12, Mist);
            Label((15 - i).ToString(), 80, (int)(Top + i * Step - 8), 11, Mist);
        }
        foreach (var p in new Point[] { new(3,3), new(11,3), new(7,7), new(3,11), new(11,11) }) Disc(disc, Position(p.X, p.Y), 3, Aqua * .8f);
        float age = (float)(seconds - rippleStart);
        if (age < 1.5f)
        {
            Circle(ripple, 17 + age * 48, Aqua * ((1 - age / 1.5f) * .65f), 1.4f);
            Circle(ripple, 17 + age * 28, Mist * ((1 - age / 1.5f) * .4f));
        }
        for (int i = 0; i < record.Cursor; i++)
        {
            var move = record.Moves[i]; var p = Position(move.X, move.Y);
            if (move.X < 0) continue;
            Disc(disc, p + new Vector2(2, 4), 17, Color.Black * .38f);
            Disc(i % 2 == 0 ? blackStone : whiteStone, p, 15.7f, Color.White);
            if (i == record.Cursor - 1) { Circle(p, 19, Gold * .9f, 1.4f); Disc(disc, p, 2.1f, i % 2 == 0 ? Gold : new Color(45, 87, 91)); }
        }
        int hx = (int)MathF.Round((mouse.X - Left) / Step), hy = (int)MathF.Round((mouse.Y - Top) / Step);
        if (IsActive && hx >= 0 && hx < 15 && hy >= 0 && hy < 15 && record.Cursor == record.Moves.Count && record.StoneAt(hx, hy) == 0 && (match is null ? series is null : match.HumanTurn))
        { Disc(record.Cursor % 2 == 0 ? blackStone : whiteStone, Position(hx, hy), 15.7f, Color.White * .4f); Circle(Position(hx, hy), 19, Aqua * .5f); }

        Label("T H E   P L A Y E R S", 760, 139, 15, Aqua);
        for (int i = 0; i < 2; i++)
        {
            int y = 180 + i * 126;
            bool turn = match is null ? series is null && record.Cursor % 2 == i : match.Result is null && match.Position.Turn == i + 1;
            Fill(new(748, y, 358, 108), turn ? new(24, 60, 67) : new(14, 35, 46));
            if (turn) Fill(new(748, y, 3, 108), Aqua);
            Disc(i == 0 ? blackStone : whiteStone, new(790, y + 48), 23, Color.White);
            Label(i == 0 ? "黒  /  OBSIDIAN" : "白  /  PEARL", 831, y + 16, 18, Bright);
            Label(match is null ? series is null ? "ローカルプレイヤー" : "切替ラッパー（待機中）" : Short(match.PlayerName(i + 1), 24), 831, y + 47, 16, Mist);
            Label(turn ? "● 手番" : "待機", 831, y + 76, 13, turn ? Aqua : Mist * .5f);
        }
        Label($"{record.Cursor:000}", 756, 455, 58, Bright);
        Label($"/ {record.Moves.Count:000} 手", 893, 490, 20, Mist);
        Label(record.Cursor == record.Moves.Count ? Short(MatchNotice, 23) : "棋譜を閲覧中 · ［最新へ］で再開", 760, 551, 17, Gold);
        Label(match is null && series is null ? "自由配置の GUI プレビュー" : "連珠 · 中央開始 / 黒の禁手あり", 760, 596, 16, Bright);
        Label(series is not null ? $"常用主系：黒 {series.BlackPrimary}系 / 白 {series.WhitePrimary}系" : match is null ? "勝敗・禁手・珠型の判定は今後対応。" : "簡易開始方式 · タラグチ10は今後対応", 760, 624, 15, Mist);
        Button(demoButton, match is null ? series is null ? "デモ棋譜" : "待機中" : match.IsSelfPlay ? match.Paused ? "再開" : "一時停止" : "パス", match is null ? series is null : (match.IsSelfPlay ? match.Result is null : match.HumanTurn && match.Position.Moves.Count >= 3 && record.Cursor == record.Moves.Count));
        Button(clearButton, series is not null ? "連続対局を停止" : match is null ? "盤をクリア" : match.IsSelfPlay ? "対局を中断" : "投了", series is not null || match?.Result is null);
        if (match is not null || series is not null) Button(backToSetup, "対局準備へ");
        Label("M O V E   T I M E L I N E", 90, 709, 13, Aqua);
        Line(new(timeline.Left, 761), new(timeline.Right, 761), Mist * .25f, 2);
        float progress = record.Moves.Count == 0 ? 0 : record.Cursor / (float)record.Moves.Count;
        Line(new(timeline.Left, 761), new(timeline.Left + timeline.Width * progress, 761), Aqua, 2);
        for (int i = 0; i <= record.Moves.Count; i++)
        {
            float x = timeline.Left + timeline.Width * i / (float)Math.Max(1, record.Moves.Count);
            Disc(disc, new(x, 761), i == record.Cursor ? 6 : 2, i <= record.Cursor ? Gold : Mist * .4f);
        }
        Button(buttons[0], "|<  最初", record.Cursor > 0); Button(buttons[1], "<  前へ", record.Cursor > 0);
        Button(buttons[2], "次へ  >", record.Cursor < record.Moves.Count); Button(buttons[3], "最新へ  >|", record.Cursor < record.Moves.Count);
        Label("← →  一手ずつ     Home / End  最初・最新", 760, 782, 14, Mist);
        Label("OASIS RENJU   ·   WATER GARDEN / 01", 760, 810, 12, Aqua * .6f);
        FinishDraw();
        base.Draw(gameTime);
    }

    private void FinishDraw()
    {
        if (!firstFrameLogged) { firstFrameLogged = true; AppLog.Write("graphics.first.frame", new { roomSetup }); }
        batch.End();
        if (capture is not null && ++frames >= 3 && (!playSmoke || (match is not null && (match.Record.Moves.Count >= (selfPlay ? 12 : 2) || match.Result is not null))))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(capture)!);
            using var stream = File.Create(capture); canvas.SaveAsPng(stream, Width, Height);
            Exit();
        }
        GraphicsDevice.SetRenderTarget(null); GraphicsDevice.Clear(new Color(5, 13, 23));
        batch.Begin(samplerState: SamplerState.LinearClamp); batch.Draw(canvas, Viewport(), Color.White); batch.End();
    }

    protected override void UnloadContent()
    {
        AppLog.Write("graphics.content.unload");
        StopSeries();
        match?.Dispose();
        foreach (var texture in text.Values) texture.Dispose();
        canvas?.Dispose(); pixel?.Dispose(); disc?.Dispose(); blackStone?.Dispose(); whiteStone?.Dispose(); batch?.Dispose();
        base.UnloadContent();
    }
}
