using System.Text.Json;
using System.Text.Json.Nodes;

internal sealed record PromotionPolicy(bool Enabled = true, int MinimumGames = 40, int MinimumGamesPerColour = 20, double MinimumScore = .65);
internal static class AutoPromotion
{
    private sealed class Evidence(int slot)
    {
        public int Slot = slot;
        public List<double> Black = [], White = [];
        public List<string> BlackFiles = [], WhiteFiles = [];
    }
    public static void Evaluate(string shelf, string archive, string instanceRoot)
    {
        string policyPath = Path.Combine(shelf, "promotion-policy.json");
        if (!File.Exists(policyPath)) SwitchingSlots.Atomic(policyPath, new PromotionPolicy());
        var policy = JsonSerializer.Deserialize<PromotionPolicy>(File.ReadAllText(policyPath), SwitchingSlots.Json)!;
        if (policy.MinimumGames < 1 || policy.MinimumGamesPerColour < 1 || policy.MinimumScore <= .5 || policy.MinimumScore > 1) throw new FormatException("Invalid promotion policy.");
        if (!policy.Enabled || File.Exists(Path.Combine(instanceRoot, "request-primary.json"))) return;
        var control = SwitchingSlots.ReadControl(instanceRoot);
        int primary = control["primary"]!.GetValue<int>();
        string baseline = SwitchingSlots.BinaryHash(instanceRoot, control, primary);
        var evidence = new Dictionary<string, Evidence>();
        foreach (string file in Directory.EnumerateFiles(archive, "record.json", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file)); var root = doc.RootElement;
            if (!root.TryGetProperty("rule", out var rule) || rule.GetString() != "renju-centre-first-v1") continue;
            string? result = root.GetProperty("result").GetString();
            if (result is not ("black-win" or "white-win" or "draw") || !root.TryGetProperty("players", out var players)) continue;
            var b = players.GetProperty("black"); var w = players.GetProperty("white");
            if (!b.TryGetProperty("engineSwitch", out var bs) || bs.ValueKind != JsonValueKind.Object || !w.TryGetProperty("engineSwitch", out var ws) || ws.ValueKind != JsonValueKind.Object) continue;
            string bh = bs.GetProperty("binarySha256").GetString()!, wh = ws.GetProperty("binarySha256").GetString()!;
            if (bh == wh || (bh != baseline && wh != baseline)) continue;
            bool candidateBlack = wh == baseline;
            var candidate = candidateBlack ? bs : ws;
            string hash = candidate.GetProperty("binarySha256").GetString()!;
            int slot = candidate.GetProperty("slot").GetInt32();
            if (slot == primary || slot > control["engines"]!.AsArray().Count || SwitchingSlots.BinaryHash(instanceRoot, control, slot) != hash) continue;
            if (!evidence.TryGetValue(hash, out var row)) evidence[hash] = row = new(slot);
            double score = result == "draw" ? .5 : result == (candidateBlack ? "black-win" : "white-win") ? 1 : 0;
            (candidateBlack ? row.Black : row.White).Add(score);
            (candidateBlack ? row.BlackFiles : row.WhiteFiles).Add(file);
        }
        var qualified = evidence.Select(p =>
        {
            int perColour = Math.Min(p.Value.Black.Count, p.Value.White.Count);
            double score = perColour == 0 ? 0 : (p.Value.Black.Take(perColour).Sum() + p.Value.White.Take(perColour).Sum()) / (2 * perColour);
            return new { hash = p.Key, slot = p.Value.Slot, games = perColour * 2, perColour, score, records = p.Value.BlackFiles.Take(perColour).Concat(p.Value.WhiteFiles.Take(perColour)).ToArray() };
        }).Where(e => e.games >= policy.MinimumGames && e.perColour >= policy.MinimumGamesPerColour && e.score >= policy.MinimumScore).OrderByDescending(e => e.score).ThenByDescending(e => e.games).FirstOrDefault();
        if (qualified is null) return;
        string request = Guid.NewGuid().ToString("N");
        if (!SwitchingSlots.TryQueuePromotion(shelf, instanceRoot, primary, baseline, qualified.slot, qualified.hash, request)) return;
        SwitchingSlots.Atomic(Path.Combine(instanceRoot, "promotion-decisions", request + ".json"), new { status = "queued", baselineSlot = primary, baselineHash = baseline, candidate = qualified, policy, createdAt = DateTimeOffset.Now, instanceRoot });
        File.WriteAllText(Path.Combine(instanceRoot, "promotion-decisions", request + ".md"), $"# 自己対局分析：主系の昇格候補\n\n{Path.GetFileName(instanceRoot)} インスタンス：{primary}系から{qualified.slot}系へ切替要求を登録しました。\n\n比較は{qualified.games}局、候補の黒番{qualified.perColour}局・白番{qualified.perColour}局、得点率{qualified.score:P1}（引き分け0.5点）です。次局境界での採用結果は同じIDの JSON を確認してください。\n\nこれは設定した比較基準の達成であり、一般的な棋力向上を証明するものではありません。参照棋譜と本体 SHA-256 は JSON に保存しています。\n");
        AppLog.Write("promotion.queued", new { instanceRoot, primary, candidate = qualified });
    }
}
