using System.Text.Json;
using GameOasis.Shared.LocalApplications;

internal sealed record SelfPlayGame(int Number, string Result, int Moves, string Record, string BlackName, string WhiteName, int? BlackProcessId, int? WhiteProcessId);
internal sealed record SelfPlayReport(string SummaryPath, IReadOnlyList<SelfPlayGame> Games, bool Cancelled)
{
    public bool HasErrors => Games.Any(g => g.Result == "error" || g.Result.Contains("engine-illegal", StringComparison.Ordinal));
}

/// <summary>A local, unscheduled batch runner. Scheduling and article publication are separate clients.</summary>
internal static class HeadlessSelfPlay
{
    public static async Task<SelfPlayReport> Run(EngineSpec black, EngineSpec white, int games, string output, CancellationToken cancellation = default)
    {
        if (games < 1 || games > 1000) throw new ArgumentOutOfRangeException(nameof(games), "Games must be between 1 and 1000.");
        string run = Path.Combine(Path.GetFullPath(output), "selfplay-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(run);
        string summary = Path.Combine(run, "summary.json");
        var startedAt = DateTimeOffset.Now;
        var rows = new List<SelfPlayGame>();
        void Save(bool complete)
        {
            File.WriteAllText(summary + ".tmp", JsonSerializer.Serialize(new
            {
                schemaVersion = 1, rule = "renju-centre-first-v1", requestedGames = games,
                status = cancellation.IsCancellationRequested ? "cancelled" : rows.Any(g => g.Result == "error" || g.Result.Contains("engine-illegal", StringComparison.Ordinal)) ? "failed" : complete ? "completed" : "running",
                startedAt, updatedAt = DateTimeOffset.Now, completedGames = rows.Count(g => g.Result != "aborted"),
                blackWins = rows.Count(g => g.Result.StartsWith("black-win", StringComparison.Ordinal)),
                whiteWins = rows.Count(g => g.Result.StartsWith("white-win", StringComparison.Ordinal)),
                draws = rows.Count(g => g.Result == "draw"), errors = rows.Count(g => g.Result == "error" || g.Result.Contains("engine-illegal", StringComparison.Ordinal)),
                games = rows
            }, LocalApplicationRequest.Json));
            File.Move(summary + ".tmp", summary, true);
        }
        Save(false);
        for (int i = 1; i <= games && !cancellation.IsCancellationRequested; i++)
        {
            string record = Path.Combine(run, $"game-{i:0000}");
            using (var match = new LocalMatch(black, white, record))
            {
                while (match.Result is null && !cancellation.IsCancellationRequested)
                {
                    match.Tick();
                    if (match.Result is null) await Task.Delay(1);
                }
                if (match.Result is null) match.Abort();
                rows.Add(new(i, match.Result!, match.Position.Moves.Count, Path.Combine(record, "record.json"), match.PlayerName(1), match.PlayerName(2), match.ProcessId(1), match.ProcessId(2)));
            }
            Save(false);
            if (rows[^1].Result == "error" || rows[^1].Result.Contains("engine-illegal", StringComparison.Ordinal)) break;
        }
        Save(true);
        AppLog.Write("selfplay.batch.saved", new { summary, games = rows.Count, cancelled = cancellation.IsCancellationRequested });
        return new(summary, rows, cancellation.IsCancellationRequested);
    }
    public static int Command(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 2; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || args[i] is not ("--games" or "--output" or "--engine" or "--black-engine" or "--white-engine") || !options.TryAdd(args[i], args[i + 1]))
                throw new ArgumentException("Expected --self-play --headless [--games N] [--output folder] [--engine path | --black-engine path --white-engine path].");
        }
        if (options.ContainsKey("--engine") && (options.ContainsKey("--black-engine") || options.ContainsKey("--white-engine"))) throw new ArgumentException("Use --engine or the separate black/white engine options.");
        var fallback = EngineSpec.Default();
        EngineSpec Engine(string colour)
        {
            string? path = options.GetValueOrDefault("--" + colour + "-engine") ?? options.GetValueOrDefault("--engine");
            return path is null ? fallback ?? throw new FileNotFoundException("Silicone エンジンを配置するか --engine を指定してください。") : new(Path.GetFileNameWithoutExtension(path), Path.GetFullPath(path));
        }
        int games = options.TryGetValue("--games", out var count) ? int.Parse(count, System.Globalization.CultureInfo.InvariantCulture) : 1;
        string output = options.GetValueOrDefault("--output") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OasisRenju", "LocalMatch", "SelfPlay");
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += handler;
        try
        {
            var report = Run(Engine("black"), Engine("white"), games, output, stop.Token).GetAwaiter().GetResult();
            Console.WriteLine(report.SummaryPath);
            return report.Cancelled ? 130 : report.HasErrors ? 1 : 0;
        }
        finally { Console.CancelKeyPress -= handler; }
    }
}
