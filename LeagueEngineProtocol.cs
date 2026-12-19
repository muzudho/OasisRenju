using GameOasis.Shared.EngineSelector;

internal static class LeagueEngineProtocol
{
    internal const string Id = "renju-json-v1";

    internal static Task<EngineProtocolCheckResult> CheckAsync(EngineLaunchConfiguration launch, TimeSpan? maximumWait, CancellationToken cancellation)
    {
        return EngineProtocolCheck.RunAsync(launch, """{"type":"hello","protocol":"renju-json-v1"}""", IsReady,
            Limit(TimeSpan.FromMinutes(5), maximumWait), cancellation, """{"type":"quit"}""");
    }

    private static TimeSpan Limit(TimeSpan timeout, TimeSpan? maximumWait) =>
        maximumWait is { } wait && wait < timeout ? wait : timeout;
    private static bool IsReady(string line)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(line);
            var value = document.RootElement;
            return value.ValueKind == System.Text.Json.JsonValueKind.Object &&
                value.TryGetProperty("type", out var type) && type.ValueKind == System.Text.Json.JsonValueKind.String && type.GetString() == "ready" &&
                value.TryGetProperty("protocol", out var protocol) && protocol.ValueKind == System.Text.Json.JsonValueKind.String && protocol.GetString() == Id;
        }
        catch (System.Text.Json.JsonException) { return false; }
    }
}