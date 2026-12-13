using GameOasis.Shared.LocalApplications;

internal static class LeagueMatchService
{
    public static async Task<LeagueGameResult> Play(LeagueGameRequest request, CancellationToken stop)
    {
        static EngineSpec Engine(GameOasis.Shared.LocalApplications.LeaguePlayer player) =>
            new(player.Name, player.Executable, player.Arguments, player.WorkingDirectory, player.Options);

        var match = new LocalMatch(Engine(request.First), Engine(request.Second), request.RecordDirectory);
        using (match)
        {
            while (match.Result is null)
            {
                stop.ThrowIfCancellationRequested();
                match.Tick();
                await Task.Delay(20, stop);
            }
        }

        if (match.RecordStorageError is { } error)
            return new(null, null, error, FileOperationFailed: true);

        var record = Path.Combine(match.RecordDirectory, "record.json");
        var result = match.Result?.Split(' ')[0] switch
        {
            "black-win" => LeagueOutcome.FirstWin,
            "white-win" => LeagueOutcome.SecondWin,
            "draw" => LeagueOutcome.Draw,
            _ => (LeagueOutcome?)null,
        };
        return new(result, record, result is null ? match.Notice : null);
    }
}
