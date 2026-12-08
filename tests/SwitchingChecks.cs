using System.Text.Json;
using System.Text.Json.Nodes;

internal static class SwitchingChecks
{
    public static async Task Run(string output, string engineDll)
    {
        void Check(bool ok, string label) { if (!ok) throw new Exception(label); Console.WriteLine("PASS " + label); }
        string wrapper = Path.GetFullPath("OasisRenju.Tools.RenjuEngineSwitch/bin/Release/net8.0/OasisRenju.Tools.RenjuEngineSwitch.dll");
        string exe = Path.ChangeExtension(engineDll, ".exe");
        string baseline = Path.Combine(output, "baseline"); Directory.CreateDirectory(baseline);
        foreach (string name in new[] { "KifuwarabeRenjuSilicone.exe", "KifuwarabeRenjuSilicone.dll", "KifuwarabeRenjuSilicone.deps.json", "KifuwarabeRenjuSilicone.runtimeconfig.json", "OasisRenju.Rules.dll" })
            File.Copy(Path.Combine(Path.GetDirectoryName(exe)!, name), Path.Combine(baseline, name));
        exe = Path.Combine(baseline, "KifuwarabeRenjuSilicone.exe");
        // The small fixture uses the test machine's .NET runtime, including when its source is a self-contained release.
        string runtimeFile = Path.Combine(baseline, "KifuwarabeRenjuSilicone.runtimeconfig.json");
        var runtime = JsonNode.Parse(File.ReadAllText(runtimeFile))!.AsObject();
        runtime["runtimeOptions"]!.AsObject().Remove("includedFrameworks");
        runtime["runtimeOptions"]!["framework"] = new JsonObject { ["name"] = "Microsoft.NETCore.App", ["version"] = "8.0.0" };
        SwitchingSlots.Atomic(runtimeFile, runtime);
        string shelf = Path.Combine(output, "slots");
        SwitchingSlots.Bootstrap(shelf, new("Silicone", exe));
        Check(!File.Exists(Path.Combine(shelf, "engine-switch.json")), "shared slot shelf has no global primary");
        var pair = SwitchingSlots.SnapshotPair(shelf, wrapper, 2, 3, Path.Combine(output, "instance-test"));
        string blackRoot = Path.Combine(output, "instance-test", "black"), whiteRoot = Path.Combine(output, "instance-test", "white");
        int oldBlackPid;
        await using (var black = new EngineClient(pair.Black, _ => { }, "black"))
        await using (var white = new EngineClient(pair.White, _ => { }, "white"))
        {
            await Task.WhenAll(black.Initialize(CancellationToken.None), white.Initialize(CancellationToken.None));
            var b = black.EngineSwitch!.Value; var w = white.EngineSwitch!.Value;
            oldBlackPid = b.GetProperty("enginePid").GetInt32();
            Check(b.GetProperty("slot").GetInt32() == 2 && w.GetProperty("slot").GetInt32() == 3, "independent primaries select 2 vs 3 from shared payloads");
            Check(oldBlackPid != w.GetProperty("enginePid").GetInt32(), "wrappers launch independent thinking processes");
            SwitchingSlots.QueuePrimary(blackRoot, 1);
            var first = await black.Choose([], CancellationToken.None);
            var reply = await white.Choose([first], CancellationToken.None);
            await black.Choose([first, reply], CancellationToken.None);
            Check(File.Exists(Path.Combine(blackRoot, "request-primary.json")) && SwitchingSlots.Primary(blackRoot) == 2 && SwitchingSlots.Primary(whiteRoot) == 3, "black switch request waits during game and cannot change white");
        }
        await using (var next = new EngineClient(pair.Black, _ => { }))
        {
            await next.Initialize(CancellationToken.None);
            Check(next.EngineSwitch!.Value.GetProperty("slot").GetInt32() == 1 && SwitchingSlots.Primary(whiteRoot) == 3, "next black instance adopts 1 while white primary stays 3");
        }
        var now = DateTimeOffset.UtcNow;
        string archive = Path.Combine(output, "continuous");
        DateTimeOffset nextDue;
        using (var series = new ContinuousMatches(shelf, wrapper, archive, [2,3], () => now, new Random(4), moveDelay: 0))
        {
            series.Tick(); var first = series.Match!;
            Check(series.NextDue >= now.AddMinutes(28) && series.NextDue <= now.AddMinutes(32), "30-minute jitter remains within plus/minus two minutes");
            var deadline = DateTime.UtcNow.AddSeconds(130);
            while (series.CompletedRounds < 1 && series.Error is null && DateTime.UtcNow < deadline) { series.Tick(); await Task.Delay(2); }
            Check(series.Error is null && series.CompletedRounds == 1, "continuous runner completes its first game");
            Check(series.LastCandidate is not null && File.Exists(series.LastCandidate), "novel game produces a local article candidate");
            series.Tick(); Check(ReferenceEquals(series.Match, first), "continuous runner waits rather than starting overlapping games");
            now = series.NextDue.AddSeconds(1); series.Tick();
            Check(!ReferenceEquals(series.Match, first), "due time starts exactly the next game");
            deadline = DateTime.UtcNow.AddSeconds(130);
            while (series.Match!.ProcessId(1) is null || series.Match.ProcessId(2) is null || series.Match.Position.Moves.Count == 0)
            { if (series.Error is not null || DateTime.UtcNow > deadline) throw new Exception(series.Error ?? "Initialization timeout"); series.Tick(); await Task.Delay(2); }
            var running = JsonNode.Parse(File.ReadAllText(Path.Combine(series.Match.RecordDirectory, "record.json")))!;
            Check(running["players"]!["black"]!["engineSwitch"]!["slot"]!.GetValue<int>() == 3 && running["players"]!["white"]!["engineSwitch"]!["slot"]!.GetValue<int>() == 2, "following game swaps slot colours");
            nextDue = series.NextDue;
        }
        using (var resumed = new ContinuousMatches(shelf, wrapper, archive, [2,3], () => now, new Random(5), moveDelay: 0))
        {
            Check(resumed.NextDue == nextDue, "next due time survives stopping and reopening");
            resumed.Tick(); Check(resumed.Match is null, "reopening does not replay a missed backlog");
        }
        var terminal = Directory.EnumerateFiles(archive, "record.json", SearchOption.AllDirectories).First(p => JsonNode.Parse(File.ReadAllText(p))!["result"]!.GetValue<string>() is "black-win" or "white-win" or "draw");
        Check(ArticleCandidates.Pick(Path.GetDirectoryName(terminal)!, archive) is null, "duplicate trajectory does not generate another article candidate");
        string variant = Path.Combine(output, "variant"); Directory.CreateDirectory(variant);
        foreach (string name in new[] { "KifuwarabeRenjuSilicone.exe", "KifuwarabeRenjuSilicone.dll", "KifuwarabeRenjuSilicone.deps.json", "KifuwarabeRenjuSilicone.runtimeconfig.json", "OasisRenju.Rules.dll" })
            File.Copy(Path.Combine(Path.GetDirectoryName(exe)!, name), Path.Combine(variant, name));
        // Benign PE overlay changes identity solely for isolated promotion-policy tests.
        File.AppendAllText(Path.Combine(variant, "KifuwarabeRenjuSilicone.dll"), "policy-test-identity");
        string target = SwitchingSlots.Deploy(shelf, 1, variant);
        Check(Directory.Exists(target), "new build is copied to an immutable deployment directory");
        bool protectedMain = false;
        try { SwitchingSlots.Deploy(shelf, 2, variant); } catch (IOException) { protectedMain = true; }
        Check(protectedMain, "deployment cannot overwrite an instance's main slot");
        string profile = SwitchingSlots.SyncInstance(shelf, "black", 2);
        var config = SwitchingSlots.ReadControl(profile);
        string baselineHash = SwitchingSlots.BinaryHash(profile, config, 2), newHash = SwitchingSlots.BinaryHash(profile, config, 1);
        string evidence = Path.Combine(output, "promotion-evidence"); Directory.CreateDirectory(evidence);
        for (int i = 0; i < 40; i++)
        {
            bool candidateBlack = i % 2 == 0, win = i < 26;
            object Player(bool candidate) => new { engineSwitch = new { slot = candidate ? 1 : 2, binarySha256 = candidate ? newHash : baselineHash } };
            var game = new { rule = "renju-centre-first-v1", result = win == candidateBlack ? "black-win" : "white-win", players = new { black = Player(candidateBlack), white = Player(!candidateBlack) } };
            SwitchingSlots.Atomic(Path.Combine(evidence, i.ToString(), "record.json"), game);
            if (i == 38) { AutoPromotion.Evaluate(shelf, evidence, profile); Check(!File.Exists(Path.Combine(profile, "request-primary.json")), "39 games cannot trigger automatic promotion"); }
        }
        AutoPromotion.Evaluate(shelf, evidence, profile);
        Check(File.Exists(Path.Combine(profile, "request-primary.json")), "40 games, 20 per colour, 65 percent queues promotion");
        string whiteProfile = Path.Combine(shelf, "instances", "white");
        Check(!File.Exists(Path.Combine(whiteProfile, "request-primary.json")) && SwitchingSlots.Primary(whiteProfile) == 3, "promotion request belongs only to the evaluated instance");
        SwitchingSlots.ApplyPending(profile);
        Check(SwitchingSlots.Primary(profile) == 1 && SwitchingSlots.Primary(whiteProfile) == 3, "promotion applies at a boundary without changing the other primary");
    }
}
