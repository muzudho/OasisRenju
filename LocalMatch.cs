#if RENJU_CONNECTOR
extern alias PrivateSwitch;
#endif
using System.Diagnostics;
using System.Text.Json;
#if RENJU_CONNECTOR
using PrivateSwitch::GameOasis.Shared.LocalApplications;
#else
using GameOasis.Shared.LocalApplications;
#endif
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
    private readonly string side;
    private readonly IReadOnlyDictionary<string,string>? requestedOptions;
    public JsonElement? AppliedOptions {get;private set;}
    private bool disposed;
    public int ProcessId { get; }
    public string BinaryPath { get; }
    public string? BinarySha256 { get; }
    public string Name { get; private set; } = "";
    public string Version { get; private set; } = "";
    public JsonElement? EngineSwitch { get; private set; }
    public EngineClient(EngineSpec engine, Action<string> log, string side = "engine")
    {
        this.log = log;
        this.side = side;
        requestedOptions=engine.Options is null?null:new Dictionary<string,string>(engine.Options);
        string path = Path.GetFullPath(engine.Executable);
        if (!File.Exists(path)) throw new FileNotFoundException("エンジンが見つかりません", path);
        string assembly = Path.ChangeExtension(path, ".dll");
        BinaryPath = File.Exists(assembly) ? assembly : path;
        try { using var file = File.OpenRead(BinaryPath); BinarySha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Error("engine.identity.failed", e); }
        var start = new ProcessStartInfo
        {
            FileName = path, Arguments = engine.Arguments,
            WorkingDirectory = string.IsNullOrWhiteSpace(engine.WorkingDirectory) ? Path.GetDirectoryName(path) : engine.WorkingDirectory,
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase))
        { start.FileName = "dotnet"; start.Arguments = $"\"{path}\" {engine.Arguments}"; }
        process = Process.Start(start) ?? throw new IOException("エンジンを起動できません");
        ProcessId = process.Id;
        AppLog.Write("engine.process.start", new { side, pid = ProcessId, executable = path, directory = start.WorkingDirectory, hasArguments = engine.Arguments.Length > 0 });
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
        AppLog.Write("engine.initialize.begin", new { side, pid = ProcessId });
        // A switching wrapper and its child can each be held at process startup by antivirus scanning.
        // Only initialization gets this budget; move responses retain their shorter deadline.
        using var reply = await Exchange(new { type = "hello", protocol = "renju-json-v1", options=requestedOptions }, TimeSpan.FromMinutes(5), cancellation);
        var root = reply.RootElement;
        if (root.GetProperty("type").GetString() != "ready" || root.GetProperty("protocol").GetString() != "renju-json-v1") throw new IOException("連珠用の通信仕様に対応していません");
        Name = root.GetProperty("name").GetString() ?? "Unknown";
        Version = root.GetProperty("version").GetString() ?? "Unknown";
        if(root.TryGetProperty("acceptedOptions",out var applied))AppliedOptions=applied.Clone();
        if(requestedOptions is {Count:>0})
        {
            string Normalize(string value)=>value switch{"1"=>"true","0"=>"false",_=>value.ToLowerInvariant()};
            if(AppliedOptions is not {ValueKind:JsonValueKind.Object} accepted || requestedOptions.Any(p=>!accepted.TryGetProperty(p.Key,out var value)||Normalize(value.GetString()??"")!=Normalize(p.Value)))
                throw new IOException("エンジンが指定オプションの適用を確認できませんでした。オプション対応版を登録してください。");
        }
        if (root.TryGetProperty("engineSwitch", out var switching)) EngineSwitch = switching.Clone();
        AppLog.Write("engine.initialize.ready", new { side, pid = ProcessId, Name, Version });
    }
    public async Task<RMove> Choose(IReadOnlyList<RMove> moves, CancellationToken cancellation)
    {
        var started = Stopwatch.StartNew();
        AppLog.Write("engine.choose.begin", new { side, pid = ProcessId, ply = moves.Count });
        using var reply = await Exchange(new { type = "go", moves }, TimeSpan.FromSeconds(15), cancellation);
        if (reply.RootElement.GetProperty("type").GetString() != "bestmove") throw new IOException("bestmove 応答ではありません");
        var move = reply.RootElement.GetProperty("move").Deserialize<RMove>(LocalApplicationRequest.Json);
        AppLog.Write("engine.choose.end", new { side, pid = ProcessId, move, elapsedMs = started.ElapsedMilliseconds });
        return move;
    }
    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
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
            try { if (!process.HasExited) { AppLog.Write("engine.process.kill", new { side, pid = ProcessId }); process.Kill(entireProcessTree: true); } } catch (InvalidOperationException) { }
            AppLog.Write("engine.process.dispose", new { side, pid = ProcessId });
            stop.Cancel(); await stderr; process.Dispose(); stop.Dispose();
        }
    }
}
