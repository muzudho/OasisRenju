#if RENJU_CONNECTOR
extern alias PrivateSwitch;
#endif
using System.Text.Json;
#if RENJU_CONNECTOR
using PrivateSwitch::GameOasis.Shared.LocalApplications;
#else
using GameOasis.Shared.LocalApplications;
#endif
using OasisRenju.Rules;
using RMove = OasisRenju.Rules.Move;

internal sealed class LocalMatch : IDisposable
{
    private sealed class Side(int colour, EngineSpec? engine)
    {
        public int Colour { get; } = colour;
        public string Label => Colour == 1 ? "black" : "white";
        public EngineSpec? Engine { get; } = engine;
        public EngineClient? Client;
        public string Name = engine?.Name ?? "あなた";
        public string Version = "";
        public int LogCount;
    }
    private readonly Side[] sides;
    public Position Position { get; } = new();
    public BoardRecord Record { get; } = new();
    public int HumanColour => sides[0].Engine is null ? 1 : sides[1].Engine is null ? 2 : 0;
    public bool IsSelfPlay => HumanColour == 0;
    public string PlayerName(int colour) => sides[colour - 1].Name;
    public int? ProcessId(int colour) => sides[colour - 1].Client?.ProcessId;
    public string? Result { get; private set; }
    public string? RecordStorageError { get; private set; }
    public string Notice { get; private set; } = "エンジンの起動待ちです（最大5分・停止できます）";
    public bool IsInitializing => !initialized && Result is null;
    public bool Busy => pending is not null;
    public bool Paused { get; private set; }
    public bool HumanTurn => Result is null && initialized && !Busy && sides[Position.Turn - 1].Engine is null;
    internal static string DefaultRecordRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OasisRenju", "LocalMatch", "Records");
    public string RecordDirectory { get; }
    public bool EnginesStopped => shutdown?.IsCompleted == true;
    private readonly CancellationTokenSource cancel = new();
    private readonly object logLock = new();
    private readonly int moveDelayMilliseconds;
    private readonly DateTimeOffset startedAt = DateTimeOffset.Now;
    private Task<RMove?>? pending;
    private Task? shutdown;
    private int pendingColour;
    private long nextMoveAt;
    private bool saved, initialized, disposed;

    public LocalMatch(EngineSpec engine, int humanColour, string? directory = null)
        : this(HumanSide(engine, humanColour, 1), HumanSide(engine, humanColour, 2), directory) { }
    private static EngineSpec? HumanSide(EngineSpec engine, int humanColour, int colour)
    {
        if (humanColour is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(humanColour));
        return humanColour == colour ? null : engine;
    }
    public LocalMatch(EngineSpec? blackEngine, EngineSpec? whiteEngine, string? directory = null, int moveDelayMilliseconds = 0)
    {
        if (blackEngine is null && whiteEngine is null) throw new ArgumentException("少なくとも一方のエンジンが必要です。");
        ArgumentOutOfRangeException.ThrowIfNegative(moveDelayMilliseconds);
        this.moveDelayMilliseconds = moveDelayMilliseconds;
        sides = [new(1, blackEngine), new(2, whiteEngine)];
        RecordDirectory = directory ?? Path.Combine(DefaultRecordRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        AppLog.Write("match.created", new { HumanColour, mode = IsSelfPlay ? "engine-engine" : "human-engine", black = sides[0].Name, white = sides[1].Name, recordDirectory = RecordDirectory });
        Save(final: false);
        pending = Task.Run(async () =>
        {
            // Always create one client/process per seat, even when both executable paths are equal.
            foreach (var side in sides.Where(s => s.Engine is not null))
            {
                cancel.Token.ThrowIfCancellationRequested();
                side.Client = new(side.Engine!, line => AppendEngineLog(side, line), side.Label);
            }
            await Task.WhenAll(sides.Where(s => s.Client is not null).Select(async side =>
            {
                try { await side.Client!.Initialize(cancel.Token); }
                catch { cancel.Cancel(); throw; }
            }));
            return (RMove?)null;
        });
    }
    private void AppendEngineLog(Side side, string line)
    {
        lock (logLock)
        {
            if (side.LogCount++ >= 10000) return;
            string stamped = $"{DateTimeOffset.Now:O} [{side.Label} pid={side.Client?.ProcessId}] {line}";
            try
            {
                Directory.CreateDirectory(RecordDirectory);
                File.AppendAllText(Path.Combine(RecordDirectory, "engine.log"), stamped + Environment.NewLine);
                File.AppendAllText(Path.Combine(RecordDirectory, side.Label + "-engine.log"), stamped + Environment.NewLine);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Error("match.protocol.log.failed", e); }
        }
    }
    public bool Tick()
    {
        if (Result is not null || Paused) return false;
        bool moved = false;
        if (pending is { IsCompleted: true })
        {
            var task = pending; pending = null;
            try
            {
                var move = task.GetAwaiter().GetResult();
                if (!initialized)
                {
                    initialized = true;
                    foreach (var side in sides.Where(s => s.Client is not null)) { side.Name = side.Engine?.Name ?? side.Client!.Name; side.Version = side.Client!.Version; }
                    Notice = HumanTurn ? "あなたの手番です" : "エンジン同士の対局を開始します";
                    Save(final: false);
                }
                else if (move is { } m)
                {
                    var verdict = Position.Play(m);
                    if (!verdict.Legal)
                    {
                        AppLog.Write("match.engine.illegal", new { colour = pendingColour, move = m, verdict.Reason });
                        Finish(pendingColour == 1 ? "white-win (engine-illegal)" : "black-win (engine-illegal)", $"{ColourName(pendingColour)}のエンジン反則: {verdict.Reason}");
                    }
                    else { Append(m, pendingColour, "engine"); moved = true; }
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                AppLog.Error("match.engine.error", e);
                Finish("error", e is OperationCanceledException ? !initialized ? "エンジンの起動が5分以内に完了しませんでした。保護ソフトの通知と通信ログを確認してください。" : "エンジン応答が時間内に届きませんでした" : "エンジン通信エラー: " + e.Message);
            }
        }
        if (initialized && Result is null && pending is null && sides[Position.Turn - 1].Client is { } client && Environment.TickCount64 >= nextMoveAt)
        {
            var moves = Position.Moves.ToArray(); pendingColour = Position.Turn;
            Notice = $"{ColourName(pendingColour)}のエンジンが着手を選んでいます…";
            pending = Task.Run(async () => (RMove?)await client.Choose(moves, cancel.Token));
        }
        return moved;
    }
    public bool HumanMove(RMove move)
    {
        if (!HumanTurn || Record.Cursor != Record.Moves.Count) { AppLog.Write("match.human.ignored", new { move, HumanTurn, Record.Cursor, total = Record.Moves.Count }); return false; }
        int colour = Position.Turn;
        var verdict = Position.Play(move);
        if (!verdict.Legal) { Notice = verdict.Reason; AppLog.Write("match.human.illegal", new { move, verdict.Reason }); return false; }
        Append(move, colour, "human"); return true;
    }
    private void Append(RMove move, int colour, string source)
    {
        bool follow = Record.Cursor == Record.Moves.Count;
        int cursor = Record.Cursor;
        Record.Append(new(move.X, move.Y));
        AppLog.Write("match.move", new { ply = Position.Moves.Count, colour, move, source, pid = sides[colour - 1].Client?.ProcessId });
        if (!follow) Record.Seek(cursor);
        nextMoveAt = Environment.TickCount64 + moveDelayMilliseconds;
        Notice = move.IsPass ? $"{ColourName(colour)}がパス" : IsSelfPlay ? $"{Position.Moves.Count}手目 · {ColourName(colour)}が着手" : "あなたの手番です";
        if (Position.Result is { } result) Finish(result, result == "draw" ? "引き分け" : result == "black-win" ? "黒の勝ち · 五連" : "白の勝ち · 五連または長連");
        else Save(final: false);
    }
    public void TogglePause()
    {
        if (!IsSelfPlay || Result is not null) return;
        Paused = !Paused;
        Notice = Paused ? "対局を一時停止中" : "対局を再開します";
        AppLog.Write("match.pause", new { Paused, ply = Position.Moves.Count });
    }
    public void Resign()
    {
        if (Result is not null) return;
        if (IsSelfPlay) { Abort(); return; }
        Finish(HumanColour == 1 ? "white-win (resign)" : "black-win (resign)", "あなたの投了で終局しました");
    }
    public void Abort() { if (Result is null) Finish("aborted", "対局を中断しました"); }
    private void Finish(string result, string notice)
    {
        Result = result; Notice = notice; Paused = false;
        AppLog.Write(result == "aborted" ? "match.aborted" : "match.finished", new { result, notice, moves = Position.Moves.Count });
        cancel.Cancel(); Save(); BeginShutdown();
    }
    private void BeginShutdown()
    {
        if (shutdown is not null) return;
        var outstanding = pending;
        shutdown = Task.Run(async () =>
        {
            try { if (outstanding is not null) await outstanding; } catch (Exception e) when (e is not OutOfMemoryException) { AppLog.Error("match.pending.cancelled", e); }
            foreach (var side in sides.Where(s => s.Client is not null))
                try { await side.Client!.DisposeAsync(); } catch (Exception e) when (e is not OutOfMemoryException) { AppLog.Error("match.engine.cleanup.failed", e); }
        });
    }
    private void Save(bool final = true)
    {
        if (saved) return;
        try
        {
            Directory.CreateDirectory(RecordDirectory);
            string path = Path.Combine(RecordDirectory, "record.json"), temporary = path + ".tmp";
            object Player(Side side) => new { kind = side.Engine is null ? "human" : "engine", name = side.Name, version = side.Version, registrationName = side.Engine?.Name, processId = side.Client?.ProcessId, binary = side.Client?.BinaryPath, binarySha256 = side.Client?.BinarySha256, engineOptions=side.Engine?.Options,appliedOptions=side.Client?.AppliedOptions, engineSwitch = side.Client?.EngineSwitch };
            File.WriteAllText(temporary, JsonSerializer.Serialize(new
            {
                schemaVersion = 2, rule = "renju-centre-first-v1", mode = IsSelfPlay ? "engine-engine" : "human-engine", humanColour = HumanColour,
                players = new { black = Player(sides[0]), white = Player(sides[1]) },
                moves = Position.Moves, result = Result ?? "running", notice = Notice,
                startedAt, updatedAt = DateTimeOffset.Now, endedAt = final ? DateTimeOffset.Now : (DateTimeOffset?)null, sessionLog = AppLog.CurrentPath
            }, LocalApplicationRequest.Json));
            File.Move(temporary, path, true); saved = final;
            if (final) RecordStorageError = null;
            if (final) AppLog.Write("match.saved", new { path, Result });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (final) RecordStorageError = e.Message;
            AppLog.Error("match.save.failed", e);
            Notice += " / 保存失敗: " + e.Message;
        }
    }
    private static string ColourName(int colour) => colour == 1 ? "黒" : "白";
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (Result is null) Abort();
        cancel.Cancel(); BeginShutdown(); shutdown!.GetAwaiter().GetResult();
        Save(); cancel.Dispose();
    }
}
