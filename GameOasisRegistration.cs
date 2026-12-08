using System.Text.Json.Nodes;
using GameOasis.Shared.LocalApplications;

internal static class GameOasisRegistration
{
    public static string DefaultRoot => Environment.GetEnvironmentVariable("GAMEOASIS_DATA_DIRECTORY") is { Length: > 0 } root ? Path.GetFullPath(root) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KifuwarabeGo2026");
    public static void RegisterEngine(string dataDirectory, string executable)
    {
        executable = Path.GetFullPath(executable);
        if (!File.Exists(executable)) throw new FileNotFoundException("エンジン実行ファイルが見つかりません", executable);
        string path = Path.Combine(Path.GetFullPath(dataDirectory), "GtpEngines", "gtp-engine-list.json");
        string? original = File.Exists(path) ? File.ReadAllText(path) : null;
        var document = original is null ? new JsonObject { ["engines"] = new JsonArray() } : JsonNode.Parse(original) as JsonObject ?? throw new FormatException("Invalid engine catalog");
        // Keep the original format and all unrelated registrations/defaults intact.
        var rows = document["engines"] as JsonArray ?? document["gtpEngines"] as JsonArray ?? throw new FormatException("Unknown engine catalog format");
        const string id = "io.github.muzudho.kifuwarabe-renju-silicone";
        var entry = rows.OfType<JsonObject>().FirstOrDefault(row => row["id"]?.GetValue<string>() == id);
        if (entry is null) { entry = new JsonObject { ["id"] = id }; rows.Add(entry); }
        bool changedLaunch = entry["executablePath"]?.GetValue<string>() != executable || entry["arguments"]?.GetValue<string>() != "";
        entry["displayName"] = "Kifuwarabe Renju Silicone";
        entry["executablePath"] = executable;
        entry["workingDirectory"] = Path.GetDirectoryName(executable);
        entry["arguments"] = "";
        if (changedLaunch) entry.Remove("verifiedEngineProtocols");
        string updated = document.ToJsonString(LocalApplicationRequest.Json);
        if (updated == original) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (original is not null && !File.Exists(path + ".before-renju.bak")) File.WriteAllText(path + ".before-renju.bak", original);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, updated);
            if ((File.Exists(path) ? File.ReadAllText(path) : null) != original) throw new IOException("エンジン一覧が他の画面で変更されました。登録をやり直してください。");
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
