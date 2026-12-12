namespace OasisRenju.Connectors.Local.Gui;

using System.Text.Json;
using GameOasis.Shared.GameRecords;

public sealed record LocalConnectorSettings
{
    public int SchemaVersion { get; init; } = 1;
    public int[] Slots { get; init; } = [2, 3];
    public bool LeagueEnabled {get;init;}=true;
    public bool SelectAllEntries {get;init;}=true;
    public string[] EntryIds {get;init;}=[];
    public string GameOasisDataDirectory {get;init;}=CandidateInbox.DefaultDataRoot;
    public string SourceRepository {get;init;}="";
    public double IntervalSeconds { get; init; } = 1800;
    public double JitterSeconds { get; init; } = 120;
    public string SwitchRoot { get; init; } = SwitchingSlots.DefaultRoot;
    public string OutputDirectory { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OasisRenju", "LocalMatch", "Continuous");
    public string? SecondaryOutputDirectory { get; init; }
    public static string DefaultPath => Environment.GetEnvironmentVariable("GAMEOASIS_DATA_DIRECTORY") is { Length: > 0 } root
        ? Path.Combine(Path.GetFullPath(root), "RenjuConnector", "settings.local.json")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OasisRenju", "Connector", "settings.local.json");
    public static LocalConnectorSettings Load(string path) => File.Exists(path)
        ? JsonSerializer.Deserialize<LocalConnectorSettings>(File.ReadAllText(path), SwitchingSlots.Json) ?? throw new InvalidDataException("設定が空です。") : new();
    public void Validate()
    {
        if (SchemaVersion != 1 || Slots is null || Slots.Length < 2 || Slots.Any(s => s is < 1 or > 9) || Slots.Distinct().Count() != Slots.Length)
            throw new InvalidDataException("対象は1〜9系から重複なしで2系以上指定してください。");
        if (!double.IsFinite(IntervalSeconds) || !double.IsFinite(JitterSeconds) || JitterSeconds < 0 || IntervalSeconds <= JitterSeconds || IntervalSeconds > 31536000)
            throw new InvalidDataException("対局間隔はジッターより長く、1年以内にしてください。");
        if (!Path.IsPathFullyQualified(SwitchRoot) || !Path.IsPathFullyQualified(OutputDirectory) ||
            (!string.IsNullOrWhiteSpace(SecondaryOutputDirectory) && !Path.IsPathFullyQualified(SecondaryOutputDirectory)))
            throw new InvalidDataException("保存先は絶対パスで指定してください。");
        if(EntryIds is null || EntryIds.Distinct().Count()!=EntryIds.Length || EntryIds.Length>9 || !Path.IsPathFullyQualified(GameOasisDataDirectory))throw new InvalidDataException("リーグ参加者は重複なしで最大9名です。");
    }
    public bool PublishRecordFolders()
    {
        var label = LeagueEnabled ? "自己対局リーグ" : "連続対局";
        var folders = new List<(string Id, string Label, string Directory)> { ("default", label, OutputDirectory) };
        if (!string.IsNullOrWhiteSpace(SecondaryOutputDirectory))
            folders.Add(("secondary", label + "（予備）", SecondaryOutputDirectory));
        return RecordFolderReportWriter.TryPublish("reports/oasisrenju-connector/record-folders.json", folders);
    }

    internal string ResolveOutputDirectory()
    {
        if (string.IsNullOrWhiteSpace(SecondaryOutputDirectory)) return OutputDirectory;
        try
        {
            Directory.CreateDirectory(OutputDirectory);
            var probe = Path.Combine(OutputDirectory, ".oasis-renju-" + Guid.NewGuid().ToString("N") + ".tmp");
            using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            stream.WriteByte(0);
            stream.Flush();
            return OutputDirectory;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return SecondaryOutputDirectory;
        }
    }
    public void Save(string path) { Validate(); SwitchingSlots.Atomic(path, this); }
}

public sealed record ConnectorStone(int X, int Y, int Colour);
public sealed record LocalConnectorSnapshot(bool IsRunning, string Phase, string Status, int CompletedGames = 0,
    DateTimeOffset? NextDue = null, ConnectorStone[]? Stones = null, string? RecordDirectory = null,
    string? Black = null, string? White = null, int? BlackPid = null, int? WhitePid = null,LeagueScore[]? Standings=null);

/// <summary>The worker owns all match state. Views read immutable snapshots and never advance a game.</summary>
public sealed class LocalConnector : IDisposable
{
    private readonly object gate = new();
    private CancellationTokenSource? stop;
    private Task? worker;
    private bool disposed;
    private LocalConnectorSnapshot snapshot = new(false, "Disconnected", "停止中");
    public LocalConnectorSnapshot Snapshot => Volatile.Read(ref snapshot);
    public bool IsRunning { get { lock (gate) return worker is { IsCompleted: false }; } }
    public void Start(LocalConnectorSettings settings, string packageDirectory)
    {
        settings.Validate();
        // Freeze caller-owned arrays before leaving the UI thread.
        settings = settings with { Slots = settings.Slots.ToArray(),EntryIds=settings.EntryIds.ToArray() };
        string engine = Path.Combine(Path.GetFullPath(packageDirectory), "engines", "Silicone", "KifuwarabeRenjuSilicone.exe");
        string wrapper = Path.Combine(Path.GetFullPath(packageDirectory), "tools", "RenjuEngineSwitch", "OasisRenju.Tools.RenjuEngineSwitch.exe");
        if (!settings.LeagueEnabled && (!File.Exists(engine) || !File.Exists(wrapper))) throw new FileNotFoundException("同梱エンジンまたは切替ラッパーがありません。コネクター一式を展開してください。");
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (worker is { IsCompleted: false }) throw new InvalidOperationException("すでに連続対局中です。");
            stop?.Dispose(); stop = new();
            var token = stop.Token;
            Volatile.Write(ref snapshot, new(true, "Waiting", "連続対局を準備しています…"));
            worker = Task.Run(async () =>
            {
                Exception? failure = null;
                DiagnosticLog? log = null;
                void FinalLog(string kind, object details)
                {
                    try { log?.Write(kind, details); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Preserve the original failure if the disk/NAS itself became unavailable. */ }
                }
                try
                {
                    settings.PublishRecordFolders();
                    settings = settings with { OutputDirectory = settings.ResolveOutputDirectory() };
                    log = new DiagnosticLog(Path.Combine(settings.OutputDirectory, "ConnectorLogs"));
                    log.Write("connector.started", new { settings.Slots, settings.IntervalSeconds, settings.JitterSeconds, settings.OutputDirectory, settings.SwitchRoot });
                    if(settings.LeagueEnabled)
                    {
                        LeagueRegistration[] Entries()=>CandidateInbox.Read(settings.GameOasisDataDirectory)
                            .Where(e=>settings.SelectAllEntries || settings.EntryIds.Contains(e.Id,StringComparer.Ordinal))
                            .OrderBy(e=>e.Id.StartsWith("io.github.muzudho.renju-league-")?0:1).Take(9).ToArray();
                        using var league=new LeagueMatches(settings.OutputDirectory,settings.GameOasisDataDirectory,Entries,TimeSpan.FromSeconds(settings.IntervalSeconds),TimeSpan.FromSeconds(settings.JitterSeconds));
                        string initialized=Path.Combine(settings.GameOasisDataDirectory,"RenjuLeague/presets-initialized.json");
                        string validation=Path.Combine(Path.GetFullPath(packageDirectory),"engine-validation.json");
                        if(!File.Exists(initialized)&&File.Exists(validation))
                        {
                            var verified=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(validation))!;
                            var seed=LeagueMatches.Identify(new("seed","Silicone",engine));
                            if(verified["validated"]?.GetValue<bool>()!=true||verified["binaryHash"]?.GetValue<string>()!=seed.BinaryHash)throw new IOException("同梱エンジンが検証時から変わっています。");
                            CandidateInbox.Register(settings.GameOasisDataDirectory,engine,seed.Version);
                        }
                        using var feed=new CandidateSourceFeed(settings,Path.GetFullPath(packageDirectory));
                        string? last=null;
                        while(!token.IsCancellationRequested)
                        {
                            league.Tick();var match=league.Match;bool playing=match is {Result:null};
                            Volatile.Write(ref snapshot,new(true,league.Error is not null?"Error":playing&&!match!.IsInitializing?"Playing":"Waiting",
                                league.Error??(playing?match!.Notice:league.Status),league.Standings.Sum(s=>s.Games)/2,league.NextDue,
                                match?.Position.Moves.Select((m,i)=>new ConnectorStone(m.X,m.Y,i%2+1)).ToArray(),match?.RecordDirectory,
                                match?.PlayerName(1),match?.PlayerName(2),match?.ProcessId(1),match?.ProcessId(2),league.Standings));
                            string state=Snapshot.Phase+Snapshot.RecordDirectory;
                            if(state!=last){log.Write("league.state",Snapshot);last=state;}
                            if(league.Error is not null)throw new InvalidOperationException(league.Error);
                            await Task.Delay(20,token).ConfigureAwait(false);
                        }
                        return;
                    }
                    SwitchingSlots.Bootstrap(settings.SwitchRoot, new("Silicone", engine));
                    using var series = new ContinuousMatches(settings.SwitchRoot, wrapper, settings.OutputDirectory, settings.Slots,
                        interval: TimeSpan.FromSeconds(settings.IntervalSeconds), jitter: TimeSpan.FromSeconds(settings.JitterSeconds), moveDelay: 100);
                    string? lastPhase = null, lastRecord = null;
                    while (!token.IsCancellationRequested)
                    {
                        series.Tick();
                        var match = series.Match;
                        var stones = match?.Position.Moves.Select((m, i) => new ConnectorStone(m.X, m.Y, i % 2 + 1)).ToArray();
                        bool playing = match is { Result: null };
                        Volatile.Write(ref snapshot, new(true, series.Error is not null ? "Error" : playing && !match!.IsInitializing ? "Playing" : "Waiting",
                            series.Error ?? (playing ? match!.Notice : "次局 " + series.NextDue.ToLocalTime().ToString("MM/dd HH:mm:ss")),
                            series.CompletedRounds, series.NextDue, stones, match?.RecordDirectory,
                            match?.PlayerName(1), match?.PlayerName(2), match?.ProcessId(1), match?.ProcessId(2)));
                        if (Snapshot.Phase != lastPhase || Snapshot.RecordDirectory != lastRecord)
                        { log.Write("connector.state", Snapshot); lastPhase = Snapshot.Phase; lastRecord = Snapshot.RecordDirectory; }
                        if (series.Error is not null) throw new InvalidOperationException(series.Error);
                        await Task.Delay(20, token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception e) when (e is not OutOfMemoryException) { failure = e; FinalLog("connector.error", new { exception = e.ToString() }); }
                finally
                {
                    // ContinuousMatches.Dispose has saved the interrupted game and reaped both children before this point.
                    var previous = Snapshot;
                    Volatile.Write(ref snapshot, previous with { IsRunning = false, Phase = failure is null ? "Disconnected" : "Error",
                        Status = failure is null ? "停止しました（対局と次局予定は保存済み）" : failure.Message });
                    FinalLog("connector.stopped", Snapshot);
                    try { log?.Dispose(); } catch (IOException) { }
                }
            });
        }
    }
    public async Task StopAsync()
    {
        Task? pending;
        lock (gate)
        {
            pending = worker;
            if (pending is { IsCompleted: false })
            {
                stop!.Cancel();
                Volatile.Write(ref snapshot, Snapshot with { Phase = "Stopping", Status = "エンジンを停止・棋譜を保存しています…" });
            }
        }
        if (pending is not null) await pending.ConfigureAwait(false);
    }
    public void Dispose()
    {
        lock (gate) { if (disposed) return; disposed = true; }
        StopAsync().GetAwaiter().GetResult();
        stop?.Dispose();
    }
}
