using System.Text.Json;

internal sealed class ContinuousMatches : IDisposable
{
    private sealed record State(int SchemaVersion, int[] Slots, int Round, DateTimeOffset NextDueUtc, string? ActiveRecord);
    private readonly string root, wrapper, archive, statePath;
    private readonly int[] slots;
    private readonly Func<DateTimeOffset> clock;
    private readonly Random random;
    private readonly TimeSpan interval, jitter;
    private readonly int moveDelay;
    private readonly FileStream lease;
    private readonly FileStream? shelfLease;
    private readonly string blackInstance, whiteInstance;
    private State state;
    private bool disposed;
    public LocalMatch? Match { get; private set; }
    public DateTimeOffset NextDue => state.NextDueUtc;
    public int CompletedRounds => state.Round;
    public string? LastCandidate { get; private set; }
    public string? Error { get; private set; }
    public int BlackPrimary { get; private set; }
    public int WhitePrimary { get; private set; }
    public ContinuousMatches(string root, string wrapper, string archive, int[] slots, Func<DateTimeOffset>? clock = null, Random? random = null, TimeSpan? interval = null, TimeSpan? jitter = null, int moveDelay = 350)
    {
        if (slots.Length < 2 || slots.Distinct().Count() != slots.Length || slots.Any(s => s is < 1 or > 9)) throw new ArgumentException("Select at least two different slots (1..9).");
        this.root = Path.GetFullPath(root); this.wrapper = wrapper; this.archive = Path.GetFullPath(archive); this.slots = slots;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow); this.random = random ?? new Random();
        this.interval = interval ?? TimeSpan.FromMinutes(30); this.jitter = jitter ?? TimeSpan.FromMinutes(2);
        this.moveDelay = moveDelay;
        if (this.interval <= this.jitter || this.jitter < TimeSpan.Zero) throw new ArgumentException("Interval must exceed jitter.");
        Directory.CreateDirectory(this.archive);
        lease = new(Path.Combine(this.archive, "continuous.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        statePath = Path.Combine(this.archive, "continuous-state.json");
        try
        {
            Directory.CreateDirectory(this.root);
            // One scheduler per shared black/white control pair, including other windows or lobbies.
            shelfLease = new(Path.Combine(this.root, "continuous-runner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            blackInstance = SwitchingSlots.SyncInstance(this.root, "black", slots[0]);
            whiteInstance = SwitchingSlots.SyncInstance(this.root, "white", slots[1]);
            BlackPrimary = SwitchingSlots.Primary(blackInstance); WhitePrimary = SwitchingSlots.Primary(whiteInstance);
            var prior = File.Exists(statePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(statePath), SwitchingSlots.Json) : null;
            state = prior is { SchemaVersion: 1 } && prior.Slots.SequenceEqual(slots) ? prior : new(1, slots, 0, this.clock(), null);
            if (state.ActiveRecord is not null)
            {
                string priorRecord = Path.Combine(state.ActiveRecord, "record.json");
                if (File.Exists(priorRecord))
                {
                    var interrupted = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(priorRecord))!.AsObject();
                    if (interrupted["result"]?.GetValue<string>() == "running")
                    { interrupted["result"] = "interrupted"; interrupted["notice"] = "前回の実行が対局途中で終了しました"; SwitchingSlots.Atomic(priorRecord, interrupted); }
                }
                state = state with { Round = state.Round + 1, ActiveRecord = null, NextDueUtc = Schedule() };
            }
            Save();
        }
        catch { shelfLease?.Dispose(); lease.Dispose(); throw; }
    }
    private DateTimeOffset Schedule() => clock() + interval + TimeSpan.FromTicks((long)((random.NextDouble() * 2 - 1) * jitter.Ticks));
    private void Save() => SwitchingSlots.Atomic(statePath, state);
    public bool Tick()
    {
        if (disposed || Error is not null) return false;
        try
        {
            bool moved = Match?.Tick() ?? false;
            if (Match is { Result: not null, EnginesStopped: true } ended && state.ActiveRecord is not null)
            {
                LastCandidate = ArticleCandidates.Pick(ended.RecordDirectory, archive);
                AutoPromotion.Evaluate(root, archive, blackInstance);
                AutoPromotion.Evaluate(root, archive, whiteInstance);
                if (ended.Result == "error" || ended.Result!.Contains("engine-illegal", StringComparison.Ordinal)) Error = ended.Notice;
                state = state with { Round = state.Round + 1, ActiveRecord = null, NextDueUtc = state.NextDueUtc <= clock() ? Schedule() : state.NextDueUtc }; Save();
            }
            if (Error is null && state.ActiveRecord is null && clock() >= state.NextDueUtc)
            {
                SwitchingSlots.SyncInstance(root, "black", slots[0]); SwitchingSlots.SyncInstance(root, "white", slots[1]);
                SwitchingSlots.ApplyPending(blackInstance); SwitchingSlots.ApplyPending(whiteInstance);
                BlackPrimary = SwitchingSlots.Primary(blackInstance); WhitePrimary = SwitchingSlots.Primary(whiteInstance);
                int[] chosenSlots = slots.Concat(new[] { BlackPrimary, WhitePrimary }).Distinct().ToArray();
                var pairs = (from i in Enumerable.Range(0, chosenSlots.Length) from j in Enumerable.Range(i + 1, chosenSlots.Length - i - 1) from reverse in new[] { false, true } select reverse ? (a: chosenSlots[j], b: chosenSlots[i]) : (a: chosenSlots[i], b: chosenSlots[j])).ToArray();
                var pair = pairs[state.Round % pairs.Length];
                string directory = Path.Combine(archive, $"game-{state.Round + 1:000000}-{Guid.NewGuid():N}");
                var engines = SwitchingSlots.SnapshotPair(root, wrapper, pair.a, pair.b, Path.Combine(directory, "switch-snapshot"));
                Match?.Dispose(); Match = new(engines.Black, engines.White, directory, moveDelayMilliseconds: moveDelay);
                state = state with { ActiveRecord = directory, NextDueUtc = Schedule() }; Save();
                AppLog.Write("continuous.started", new { round = state.Round + 1, blackSlot = pair.a, whiteSlot = pair.b, nextDue = state.NextDueUtc });
            }
            return moved;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Error = e.Message; AppLog.Error("continuous.error", e); Match?.Abort(); return false; }
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        try
        {
            if (Match is { Result: null }) Match.Abort();
            Match?.Dispose();
            if (Match is not null && state.ActiveRecord is not null)
            {
                LastCandidate = ArticleCandidates.Pick(Match.RecordDirectory, archive);
                state = state with { ActiveRecord = null, Round = state.Round + 1, NextDueUtc = state.NextDueUtc <= clock() ? Schedule() : state.NextDueUtc }; Save();
            }
        }
        finally { shelfLease?.Dispose(); lease.Dispose(); }
    }
}
