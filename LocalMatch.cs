using System.Diagnostics;
using System.Text.Json;
using GameOasis.Shared.LocalApplications;
using OasisRenju.Rules;
using RMove = OasisRenju.Rules.Move;

internal sealed record EngineSpec(string Name, string Executable, string Arguments = "", string? WorkingDirectory = null, IReadOnlyDictionary<string,string>? Options = null)
{
    public static List<EngineSpec> FromRequest(LocalApplicationRequest request)
    {
        var result = new List<EngineSpec>();
        foreach (var entry in request.Entries)
        {
            var engine = request.Engines.FirstOrDefault(e => e.Id == entry.EngineId);
            if (engine is not null && Compatible(engine)) result.Add(new(entry.Name + " / " + engine.Name, engine.Executable, engine.Arguments, engine.WorkingDirectory, entry.Options));
        }
        result.AddRange(request.Engines.Where(Compatible).Select(e => new EngineSpec(e.Name, e.Executable, e.Arguments, e.WorkingDirectory)));
        return result;
    }
    private static bool Compatible(LocalApplicationEngine engine) => engine.ConfirmedProtocols.Count == 0 || engine.ConfirmedProtocols.Contains("renju-json-v1", StringComparer.OrdinalIgnoreCase);
    public static EngineSpec? Default()
    {
        var paths = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "engines", "Silicone", "KifuwarabeRenjuSilicone.exe"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "KifuwarabeRenjuSilicone", "artifacts", "engine", "KifuwarabeRenjuSilicone.exe"))
        };
        var path = paths.FirstOrDefault(File.Exists);
        return path is null ? null : new("Kifuwarabe Silicone", path);
    }
}

internal sealed class EngineClient : IAsyncDisposable
{
    private readonly Process process;
    private readonly Action<string> log;
    private readonly Task stderr;
    private readonly CancellationTokenSource stop = new();
    public string Name { get; private set; } = "";
    public string Version { get; private set; } = "";
    public EngineClient(EngineSpec engine, Action<string> log)
    {
        this.log = log;
        if (engine.Options is { Count: > 0 }) throw new FormatException("この初版はエントリーのエンジンオプションに未対応です。エンジン本体を選択してください。");
        string path = Path.GetFullPath(engine.Executable);
        if (!File.Exists(path)) throw new FileNotFoundException("エンジンが見つかりません", path);
        var start = new ProcessStartInfo
        {
            FileName = path, Arguments = engine.Arguments,
            WorkingDirectory = string.IsNullOrWhiteSpace(engine.WorkingDirectory) ? Path.GetDirectoryName(path) : engine.WorkingDirectory,
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase))
        { start.FileName = "dotnet"; start.Arguments = $"\"{path}\" {engine.Arguments}"; }
        process = Process.Start(start) ?? throw new IOException("エンジンを起動できません");
        AppLog.Write("engine.process.start", new { pid = process.Id, executable = path, directory = start.WorkingDirectory, hasArguments = engine.Arguments.Length > 0 });
        stderr = DrainErrors();
    }
    private async Task DrainErrors()
    {
        try
        {
            var buffer = new char[1024];
            int read;
            while ((read = await process.StandardError.ReadAsync(buffer.AsMemory(), stop.Token)) > 0)
                log("stderr: " + new string(buffer, 0, read));
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
    }
    private async Task<JsonDocument> Exchange(object request, TimeSpan timeout, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation, stop.Token);
        deadline.CancelAfter(timeout);
        var token = deadline.Token;
        string line = JsonSerializer.Serialize(request, LocalApplicationRequest.Json).Replace("\r", "").Replace("\n", "");
        log("> " + line);
        await process.StandardInput.WriteLineAsync(line.AsMemory(), token).WaitAsync(token);
        await process.StandardInput.FlushAsync(token).WaitAsync(token);
        // Bound a response rather than allocating an unbounded line from a broken engine.
        var response = new System.Text.StringBuilder();
        var one = new char[1];
        while (true)
        {
            if (await process.StandardOutput.ReadAsync(one.AsMemory(), token).AsTask().WaitAsync(token) == 0) throw new IOException("エンジンが応答前に終了しました");
            if (one[0] == '\n') break;
            if (response.Length >= 65536) throw new IOException("エンジン応答が長すぎます");
            response.Append(one[0]);
        }
        line = response.ToString(); log("< " + line);
        var document = JsonDocument.Parse(line);
        if (document.RootElement.GetProperty("type").GetString() == "error")
        {
            string message = document.RootElement.GetProperty("message").GetString() ?? "Engine error";
            document.Dispose(); throw new IOException(message);
        }
        return document;
    }
    public async Task Initialize(CancellationToken cancellation)
    {
        AppLog.Write("engine.initialize.begin");
        using var reply = await Exchange(new { type = "hello", protocol = "renju-json-v1" }, TimeSpan.FromSeconds(120), cancellation);
        var root = reply.RootElement;
        if (root.GetProperty("type").GetString() != "ready" || root.GetProperty("protocol").GetString() != "renju-json-v1") throw new IOException("連珠用の通信仕様に対応していません");
        Name = root.GetProperty("name").GetString() ?? "Unknown";
        Version = root.GetProperty("version").GetString() ?? "Unknown";
        AppLog.Write("engine.initialize.ready", new { Name, Version });
    }
    public async Task<RMove> Choose(IReadOnlyList<RMove> moves, CancellationToken cancellation)
    {
        var started = Stopwatch.StartNew();
        AppLog.Write("engine.choose.begin", new { ply = moves.Count });
        using var reply = await Exchange(new { type = "go", moves }, TimeSpan.FromSeconds(15), cancellation);
        if (reply.RootElement.GetProperty("type").GetString() != "bestmove") throw new IOException("bestmove 応答ではありません");
        var move = reply.RootElement.GetProperty("move").Deserialize<RMove>(LocalApplicationRequest.Json);
        AppLog.Write("engine.choose.end", new { move, elapsedMs = started.ElapsedMilliseconds });
        return move;
    }
    public async ValueTask DisposeAsync()
    {
        try
        {
            using var grace = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            if (!process.HasExited)
            {
                await process.StandardInput.WriteLineAsync("{\"type\":\"quit\"}".AsMemory(), grace.Token).WaitAsync(grace.Token);
                await process.StandardInput.FlushAsync(grace.Token).WaitAsync(grace.Token);
                await process.WaitForExitAsync(grace.Token);
            }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or OperationCanceledException) { }
        finally
        {
            try { if (!process.HasExited) { AppLog.Write("engine.process.kill", new { pid = process.Id }); process.Kill(entireProcessTree: true); } } catch (InvalidOperationException) { }
            AppLog.Write("engine.process.dispose", new { pid = process.Id });
            stop.Cancel(); await stderr; process.Dispose(); stop.Dispose();
        }
    }
}

internal sealed class LocalMatch : IDisposable
{
    public Position Position { get; } = new();
    public BoardRecord Record { get; } = new();
    public EngineSpec Engine { get; }
    public int HumanColour { get; }
    public string EngineName { get; private set; }
    public string EngineVersion { get; private set; } = "";
    public string? Result { get; private set; }
    public string Notice { get; private set; } = "エンジンを準備しています…";
    public bool Busy => pending is not null;
    public bool HumanTurn => Result is null && !Busy && Position.Turn == HumanColour;
    public string RecordDirectory { get; }
    private readonly CancellationTokenSource cancel = new();
    private readonly object logLock = new();
    private readonly List<string> log = [];
    private EngineClient? client;
    private Task<OasisRenju.Rules.Move?>? pending;
    private bool saved;
    private bool initialized;
    public LocalMatch(EngineSpec engine, int humanColour, string? directory = null)
    {
        Engine = engine; HumanColour = humanColour; EngineName = engine.Name;
        RecordDirectory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OasisRenju", "LocalMatch", "Records", DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        AppLog.Write("match.created", new { HumanColour, engine = engine.Name, recordDirectory = RecordDirectory });
        Save(final: false);
        pending = Task.Run(async () =>
        {
            client = new(engine, AppendEngineLog);
            await client.Initialize(cancel.Token);
            return (RMove?)null;
        });
    }
    private void AppendEngineLog(string line)
    {
        lock (logLock)
        {
            if (log.Count >= 10000) return;
            string stamped = $"{DateTimeOffset.Now:O} {line}";
            log.Add(stamped);
            try { Directory.CreateDirectory(RecordDirectory); File.AppendAllText(Path.Combine(RecordDirectory, "engine.log"), stamped + Environment.NewLine); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Error("match.protocol.log.failed", e); }
        }
    }
    public bool Tick()
    {
        if (Result is not null) return false;
        bool moved = false;
        if (pending is { IsCompleted: true })
        {
            var task = pending; pending = null;
            try
            {
                var move = task.GetAwaiter().GetResult();
                if (!initialized)
                { initialized = true; EngineName = client!.Name; EngineVersion = client.Version; Notice = "あなたの手番です"; Save(final: false); }
                else if (move is { } m)
                {
                    var verdict = Position.Play(m);
                    if (!verdict.Legal) { AppLog.Write("match.engine.illegal", new { move = m, verdict.Reason }); Finish(HumanColour == 1 ? "black-win (engine-illegal)" : "white-win (engine-illegal)", "エンジンの反則手: " + verdict.Reason); }
                    else { Append(m); moved = true; }
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            { AppLog.Error("match.engine.error", e); Finish("error", e is OperationCanceledException ? "エンジン応答が時間内に届きませんでした" : "エンジン通信エラー: " + e.Message); }
        }
        if (initialized && Result is null && pending is null && Position.Turn != HumanColour)
        {
            var moves = Position.Moves.ToArray(); Notice = "エンジンが着手を選んでいます…";
            pending = Task.Run(async () => (RMove?)await client!.Choose(moves, cancel.Token));
        }
        return moved;
    }
    public bool HumanMove(RMove move)
    {
        if (!HumanTurn || Record.Cursor != Record.Moves.Count) { AppLog.Write("match.human.ignored", new { move, HumanTurn, Record.Cursor, total = Record.Moves.Count }); return false; }
        var verdict = Position.Play(move);
        if (!verdict.Legal) { Notice = verdict.Reason; AppLog.Write("match.human.illegal", new { move, verdict.Reason }); return false; }
        Append(move); return true;
    }
    private void Append(RMove move)
    {
        bool follow = Record.Cursor == Record.Moves.Count;
        int cursor = Record.Cursor;
        Record.Seek(Record.Moves.Count);
        // The presentation record includes passes; rule validation is owned by Position.
        Record.Append(new(move.X, move.Y));
        AppLog.Write("match.move", new { ply = Position.Moves.Count, colour = Position.Turn == 1 ? 2 : 1, move, source = Position.Turn == HumanColour ? "engine" : "human" });
        if (!follow) Record.Seek(cursor);
        Notice = move.IsPass ? "パス" : "あなたの手番です";
        if (Position.Result is { } result) Finish(result, result == "draw" ? "引き分け" : result == "black-win" ? "黒の勝ち · 五連" : "白の勝ち · 五連または長連");
        else Save(final: false);
    }
    public void Resign()
    { if (Result is null) Finish(HumanColour == 1 ? "white-win (resign)" : "black-win (resign)", "あなたの投了で終局しました"); }
    private void Finish(string result, string notice)
    { Result = result; Notice = notice; AppLog.Write("match.finished", new { result, notice, moves = Position.Moves.Count }); cancel.Cancel(); Save(); }
    private void Save(bool final = true)
    {
        if (saved) return;
        try
        {
            Directory.CreateDirectory(RecordDirectory);
            string path = Path.Combine(RecordDirectory, "record.json");
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new
            {
                schemaVersion = 1, rule = "renju-centre-first-v1", humanColour = HumanColour,
                engine = new { name = EngineName, version = EngineVersion, registrationName = Engine.Name },
                moves = Position.Moves, result = Result ?? "running", notice = Notice,
                updatedAt = DateTimeOffset.Now, endedAt = final ? DateTimeOffset.Now : (DateTimeOffset?)null,
                sessionLog = AppLog.CurrentPath
            }, LocalApplicationRequest.Json));
            File.Move(temporary, path, true);
            saved = final;
            if (final) AppLog.Write("match.saved", new { path, Result });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Error("match.save.failed", e); Notice += " / 保存失敗: " + e.Message; }
    }
    public void Dispose()
    {
        cancel.Cancel();
        try { pending?.GetAwaiter().GetResult(); } catch (Exception e) when (e is not OutOfMemoryException) { }
        if (client is not null) client.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (Result is null) { Result = "aborted"; Notice = "対局を中断しました"; AppLog.Write("match.aborted", new { moves = Position.Moves.Count }); }
        Save(); cancel.Dispose();
    }
}
