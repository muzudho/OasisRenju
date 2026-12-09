using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal static class ArticleCandidates
{
    private sealed record Index(List<string> Games, List<string> Openings, List<string> Binaries,List<string>? Configurations=null);
    public static string? Pick(string recordDirectory, string archiveRoot)
    {
        Directory.CreateDirectory(archiveRoot);
        string indexPath = Path.Combine(archiveRoot, "candidate-index.json");
        var index = File.Exists(indexPath) ? JsonSerializer.Deserialize<Index>(File.ReadAllText(indexPath), SwitchingSlots.Json)! : new([], [], []);
        using var record = JsonDocument.Parse(File.ReadAllText(Path.Combine(recordDirectory, "record.json")));
        var root = record.RootElement;
        string result = root.GetProperty("result").GetString()!;
        if (result is not ("black-win" or "white-win" or "draw")) return null;
        var moves = root.GetProperty("moves").EnumerateArray().Select(m => (X: m.GetProperty("x").GetInt32(), Y: m.GetProperty("y").GetInt32())).ToArray();
        string Canonical(int count)
        {
            return Enumerable.Range(0, 8).Select(symmetry => string.Join(";", moves.Take(count).Select(m =>
            {
                if (m.X < 0) return "pass";
                int x = symmetry >= 4 ? 14 - m.X : m.X, y = m.Y;
                for (int r = 0; r < symmetry % 4; r++) (x, y) = (14 - y, x);
                return $"{x:00},{y:00}";
            }))).Order(StringComparer.Ordinal).First();
        }
        string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        string game = Hash(Canonical(moves.Length)), opening = Hash(Canonical(Math.Min(8, moves.Length)));
        string? blackConfiguration=null,whiteConfiguration=null;
        string leagueFile=Path.Combine(recordDirectory,"league-game.json");
        if(File.Exists(leagueFile))
        {
            using var league=JsonDocument.Parse(File.ReadAllText(leagueFile));
            blackConfiguration=league.RootElement.GetProperty("black").GetProperty("id").GetString();whiteConfiguration=league.RootElement.GetProperty("white").GetProperty("id").GetString();
            game=Hash(Canonical(moves.Length)+"|"+blackConfiguration+"|"+whiteConfiguration);
        }
        if (index.Games.Contains(game)) return null;
        var reasons = new List<string>();
        var configurations=index.Configurations??[];
        if(blackConfiguration is not null && whiteConfiguration is not null)
        {
            string comparison=string.Join("|",new[]{blackConfiguration,whiteConfiguration}.Order(StringComparer.Ordinal));
            if(!configurations.Contains(comparison)){configurations.Add(comparison);reasons.Add("この本体・設定の組合せは、この記録群で初対戦");}
            index=index with{Configurations=configurations};
        }
        if (!index.Openings.Contains(opening)) reasons.Add("対称形をまとめた序盤8手が、この記録群で初登場");
        string Identity(JsonElement player) => player.TryGetProperty("engineSwitch", out var sw) && sw.ValueKind == JsonValueKind.Object ? sw.GetProperty("binarySha256").GetString()! : player.GetProperty("binarySha256").GetString() ?? "unknown";
        var players = root.GetProperty("players");
        string black = Identity(players.GetProperty("black")), white = Identity(players.GetProperty("white"));
        bool newBinary = new[] { black, white }.Any(b => b != "unknown" && !index.Binaries.Contains(b));
        if (newBinary) reasons.Add("この記録群で初めて使われたエンジン本体がある");
        bool sameBinary = black == white;
        index.Games.Add(game); if (!index.Openings.Contains(opening)) index.Openings.Add(opening);
        foreach (string binary in new[] { black, white }) if (!index.Binaries.Contains(binary)) index.Binaries.Add(binary);
        SwitchingSlots.Atomic(indexPath, index);
        if (reasons.Count == 0) return null;
        string path = Path.Combine(recordDirectory, "article-candidate.json");
        SwitchingSlots.Atomic(path, new { schemaVersion = 1, status = "candidate", record = Path.Combine(recordDirectory, "record.json"), result, moves = moves.Length, reasons, sameBinary,blackConfiguration,whiteConfiguration, growthAssessment = "未判定。新しい棋譜や版は、棋力向上の証明ではない。", blackBinary = black, whiteBinary = white });
        File.WriteAllText(Path.Combine(recordDirectory, "article-candidate.md"), $"# 自己対局分析の記事候補\n\n結果: {result} / {moves.Length}手\n\n" + string.Join("\n", reasons.Select(r => "- " + r)) + $"\n\n黒白の本体: {(sameBinary ? "同一" : "異なる")}。成長は未判定。色交換した複数局と旧主系との比較が必要です。\n\n棋譜: record.json\n");
        return path;
    }
}
