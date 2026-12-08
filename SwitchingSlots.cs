#if RENJU_CONNECTOR
extern alias PrivateSwitch;
#endif
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class SwitchingSlots
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OasisRenju", "EngineSwitch");
    public static string? Wrapper => new[] { Path.Combine(AppContext.BaseDirectory, "tools", "RenjuEngineSwitch", "OasisRenju.Tools.RenjuEngineSwitch.exe"), Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../OasisRenju.Tools.RenjuEngineSwitch/bin/Release/net8.0/OasisRenju.Tools.RenjuEngineSwitch.exe")) }.FirstOrDefault(File.Exists);
    public static void Bootstrap(string root, EngineSpec engine)
    {
        Directory.CreateDirectory(root);
        using var gate = Gate(root);
        string file = Path.Combine(root, "slots.json");
        if (File.Exists(file)) return;
        string original = Path.GetFullPath(engine.Executable);
        string initial = Path.Combine(root, "versions", "initial-" + Guid.NewGuid().ToString("N"));
        CopyPayload(Path.GetDirectoryName(original)!, initial);
        string pinned = Path.Combine(initial, Path.GetFileName(original));
        // Initial slots intentionally reference the same known binary. A slot number is not a new version.
        Atomic(file, new { schemaVersion = 1, engines = Enumerable.Range(1, 3).Select(_ => new { path = pinned, arguments = Array.Empty<string>() }).ToArray() });
    }
    public static (EngineSpec Black, EngineSpec White) SnapshotPair(string root, string wrapper, int black, int white, string directory)
    {
        JsonObject config;
        using (Gate(root)) config = Read(root);
        var engines = config["engines"]!.AsArray();
        foreach (int slot in new[] { black, white }) Validate(root, config, slot);
        foreach (var node in engines.OfType<JsonObject>())
            if (node["path"] is { } path) node["path"] = Path.GetFullPath(path.GetValue<string>(), root);
        EngineSpec Spec(string side, int slot)
        {
            string controlRoot = Path.GetFullPath(Path.Combine(directory, side));
            var independent = config.DeepClone().AsObject(); independent["primary"] = slot;
            Atomic(Path.Combine(controlRoot, "engine-switch.json"), independent);
            return new($"Silicone / {slot}系", wrapper, $"--root \"{controlRoot}\" --slot auto");
        }
        return (Spec("black", black), Spec("white", white));
    }
    public static void QueuePrimary(string root, int slot)
    {
        using var gate = Gate(root);
        Validate(root, ReadControl(root), slot);
        Atomic(Path.Combine(root, "request-primary.json"), new Dictionary<string, object> { ["request-primary"] = slot, ["request-id"] = Guid.NewGuid().ToString("N") });
    }
    public static string Deploy(string root, int slot, string source)
    {
        if (slot is < 1 or > 9) throw new ArgumentOutOfRangeException(nameof(slot));
        source = Path.GetFullPath(source);
        const string exe = "KifuwarabeRenjuSilicone.exe";
        foreach (string suffix in new[] { ".exe", ".dll", ".deps.json", ".runtimeconfig.json" })
            if (!File.Exists(Path.Combine(source, "KifuwarabeRenjuSilicone" + suffix))) throw new FileNotFoundException("Publish output is incomplete: " + suffix);
        string target = Path.Combine(root, "versions", $"slot-{slot}-{DateTime.UtcNow:yyyyMMddTHHmmss}-{Guid.NewGuid():N}");
        CopyPayload(source, target);
        // Payloads are immutable. A running process/snapshot keeps the old path untouched.
        using var gate = Gate(root);
        var config = Read(root); var entries = config["engines"]!.AsArray();
        string profiles = Path.Combine(root, "instances");
        if (Directory.Exists(profiles) && (Directory.EnumerateFiles(profiles, "engine-switch.json", SearchOption.AllDirectories).Any(p => JsonNode.Parse(File.ReadAllText(p))?["primary"]?.GetValue<int>() == slot) || Directory.EnumerateFiles(profiles, "request-primary.json", SearchOption.AllDirectories).Any(p => JsonNode.Parse(File.ReadAllText(p))?["request-primary"]?.GetValue<int>() == slot)))
            throw new IOException("この系統はインスタンスの主系です。空いている別の系統へ配置してください。");
        while (entries.Count < slot) entries.Add(new JsonObject());
        var entry = entries[slot - 1]?.AsObject() ?? new JsonObject();
        entry["path"] = Path.GetRelativePath(root, Path.Combine(target, exe));
        entries[slot - 1] = entry.DeepClone();
        Atomic(Path.Combine(root, "slots.json"), config);
        return target;
    }
    private static void CopyPayload(string source, string target)
    {
        var files = Directory.EnumerateFiles(source, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).ToArray();
        if (files.Any(p => p.EndsWith(".local.json", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(p).ToLowerInvariant() is ".log" or ".bak")) throw new IOException("Private files in publish folder.");
        foreach (string file in files)
        {
            string copy = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!); File.Copy(file, copy, false);
            using var a = File.OpenRead(file); using var b = File.OpenRead(copy);
            if (!System.Security.Cryptography.SHA256.HashData(a).SequenceEqual(System.Security.Cryptography.SHA256.HashData(b))) throw new IOException("Publish output changed during deployment.");
        }
    }
    private static JsonObject Read(string root) => JsonNode.Parse(File.ReadAllText(Path.Combine(root, "slots.json")))?.AsObject() ?? throw new FormatException("Invalid slots.json");
    internal static JsonObject ReadControl(string root) => JsonNode.Parse(File.ReadAllText(Path.Combine(root, "engine-switch.json")))?.AsObject() ?? throw new FormatException("Invalid engine-switch.json");
    public static string SyncInstance(string shelf, string name, int initialPrimary)
    {
        if (name is not ("black" or "white")) throw new ArgumentException("Unknown instance.");
        JsonObject slots;
        using (Gate(shelf)) slots = Read(shelf);
        foreach (var node in slots["engines"]!.AsArray().OfType<JsonObject>()) if (node["path"] is { } p) node["path"] = Path.GetFullPath(p.GetValue<string>(), shelf);
        string root = Path.Combine(shelf, "instances", name);
        using var gate = Gate(root);
        string path = Path.Combine(root, "engine-switch.json");
        var control = File.Exists(path) ? ReadControl(root) : new JsonObject { ["primary"] = initialPrimary };
        control["engines"] = slots["engines"]!.DeepClone(); Atomic(path, control); return root;
    }
    public static int Primary(string instanceRoot) => ReadControl(instanceRoot)["primary"]!.GetValue<int>();
    public static bool TryQueuePromotion(string shelf, string instanceRoot, int baselineSlot, string baselineHash, int targetSlot, string targetHash, string request)
    {
        using var shelfGate = Gate(shelf);
        using var instanceGate = Gate(instanceRoot);
        var current = ReadControl(instanceRoot);
        if (File.Exists(Path.Combine(instanceRoot, "request-primary.json")) || Primary(instanceRoot) != baselineSlot || BinaryHash(instanceRoot, current, baselineSlot) != baselineHash || BinaryHash(instanceRoot, current, targetSlot) != targetHash || BinaryHash(shelf, Read(shelf), targetSlot) != targetHash) return false;
        Atomic(Path.Combine(instanceRoot, "request-primary.json"), new Dictionary<string, object> { ["request-primary"] = targetSlot, ["request-id"] = request });
        return true;
    }
    internal static string BinaryHash(string root, JsonObject config, int slot)
    {
        Validate(root, config, slot);
        string path = Path.GetFullPath(config["engines"]![slot - 1]!["path"]!.GetValue<string>(), root);
        string assembly = Path.ChangeExtension(path, ".dll"); if (File.Exists(assembly)) path = assembly;
        using var data = File.OpenRead(path); return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
    }
    // Apply approved requests at a game boundary through the existing shared controller.
    public static void ApplyPending(string instanceRoot)
    {
        if (!File.Exists(Path.Combine(instanceRoot, "request-primary.json"))) return;
#if RENJU_CONNECTOR
        var control = new PrivateSwitch::GameOasis.Shared.EngineSwitching.EngineSwitchController(instanceRoot, message => AppLog.Write("switch.control", new { message }));
#else
        var control = new GameOasis.Shared.EngineSwitching.EngineSwitchController(instanceRoot, message => AppLog.Write("switch.control", new { message }));
#endif
        var launch = control.Start();
        using var process = launch.Process;
        try
        {
            process.StandardInput.WriteLine("{\"type\":\"quit\"}"); process.StandardInput.Flush();
            if (!process.WaitForExit(2000)) { process.Kill(true); process.WaitForExit(); }
            launch.WriteStatus("stopped", process.ExitCode);
            string receipt = Path.Combine(instanceRoot, "request-primary-result.json");
            if (File.Exists(receipt))
            {
                var result = JsonNode.Parse(File.ReadAllText(receipt))!.AsObject();
                string? id = result["requestId"]?.GetValue<string>();
                if (id is not null && Guid.TryParseExact(id, "N", out _))
                {
                    string decision = Path.Combine(instanceRoot, "promotion-decisions", id + ".json");
                    if (File.Exists(decision))
                    {
                        var entry = JsonNode.Parse(File.ReadAllText(decision))!.AsObject();
                        entry["status"] = result["status"]?.GetValue<string>() == "accepted" ? "applied" : "rejected";
                        entry["processedAt"] = DateTimeOffset.Now.ToString("O"); entry["receipt"] = result.DeepClone(); Atomic(decision, entry);
                    }
                }
            }
        }
        finally { if (!process.HasExited) process.Kill(true); }
    }
    private static void Validate(string root, JsonObject config, int slot)
    {
        if (slot is < 1 or > 9 || config["engines"] is not JsonArray entries || entries.Count < slot) throw new FormatException("Slot is not configured.");
        string path = Path.GetFullPath(entries[slot - 1]?["path"]?.GetValue<string>() ?? throw new FormatException("Slot path missing"), root);
        foreach (string suffix in new[] { ".exe", ".dll", ".deps.json", ".runtimeconfig.json" })
            if (!File.Exists(Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + suffix))) throw new FileNotFoundException("Slot runtime file missing: " + suffix);
    }
    private static FileStream Gate(string root)
    {
        Directory.CreateDirectory(root);
        for (int i = 0; ; i++)
            try { return new(Path.Combine(root, "engine-switch.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (i < 100) { Thread.Sleep(50); }
    }
    internal static void Atomic(string path, object value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, JsonSerializer.Serialize(value, Json)); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
