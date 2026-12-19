using GameOasis.Shared.LocalApplications;
using GameOasis.Shared.GameRecords;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        AppLog.Start(args);
        try { Run(args); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            AppLog.Error("app.fatal", error);
            var errorPath = AppLog.SaveLastError(error);
            if (args.Contains(EngineProtocolServiceRequest.Command) || args.Any(a => a.Contains("register") || a.Contains("capture") || a.Contains("smoke") || a is "--checks" or "--headless" or "--deploy-slot" or "--request-primary")) Console.Error.WriteLine(error);
            else System.Windows.Forms.MessageBox.Show($"{error.GetBaseException().Message}\n\n詳細ログ：\n{errorPath ?? AppLog.CurrentPath ?? "保存できませんでした"}", "OasisRenju", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
            Environment.ExitCode = 1;
        }
        finally { AppLog.Stop(Environment.ExitCode); }
    }
    private static bool ReportLocalFolders() => RecordFolderReportWriter.TryPublish("reports/oasisrenju-local/record-folders.json",
        [("default", "ローカル対局", LocalMatch.DefaultRecordRoot), ("continuous", "連続対局", WaterBoardGame.ContinuousRecordRoot)]);

    private static void Run(string[] args)
    {
        if (args is [EngineProtocolServiceRequest.Command, var protocolRequest])
        {
            Environment.ExitCode = LocalApplicationEngineProtocolService.RunAsync(protocolRequest, LeagueEngineProtocol.Id, LeagueEngineProtocol.CheckAsync).GetAwaiter().GetResult();
            return;
        }
        if (args is [LeagueGameRequest.Command, var leagueRequest])
        {
            Environment.ExitCode = LocalLeague.RunMatch(leagueRequest, LeagueMatchService.Play).GetAwaiter().GetResult();
            return;
        }
        if (args is ["--report-record-folders"]) { Environment.ExitCode = ReportLocalFolders() ? 0 : 1; return; }
        if (args is ["--checks"]) { BoardRecord.Check(); return; }
        if (args is ["--deploy-slot", var slot, "--source", var source, "--switch-root", var switchRoot])
        {
            SwitchingSlots.Bootstrap(switchRoot, EngineSpec.Default() ?? new("Silicone", Path.Combine(Path.GetFullPath(source), "KifuwarabeRenjuSilicone.exe")));
            Console.WriteLine(SwitchingSlots.Deploy(Path.GetFullPath(switchRoot), int.Parse(slot), source)); return;
        }
        if (args is ["--request-primary", var primary, "--switch-root", var primaryRoot]) { SwitchingSlots.QueuePrimary(Path.GetFullPath(primaryRoot), int.Parse(primary)); return; }
        if (args.Length >= 2 && args[0] == "--continuous" && args[1] == "--headless") { Environment.ExitCode = ContinuousCommand.Run(args); return; }
        if (args.Length >= 2 && args[0] == "--self-play" && args[1] == "--headless") { Environment.ExitCode = HeadlessSelfPlay.Command(args); return; }
        if (args.Length > 0 && args[0] == "--register-package")
        {
            string root = args is [_, "--data-directory", var directory] ? Path.GetFullPath(directory) : args.Length == 1 ? GameOasisRegistration.DefaultRoot : throw new ArgumentException("Expected --register-package [--data-directory <path>]");
            var engine = EngineSpec.Default() ?? throw new FileNotFoundException("同梱の Silicone エンジンが見つかりません。");
            GameOasisRegistration.RegisterEngine(root, engine.Executable);
            new LocalApplicationCatalog(Path.Combine(root, "local-applications.local.json")).Register(Path.Combine(AppContext.BaseDirectory, "local-app.json"));
            return;
        }
        if (args.Length > 0 && args[0] == "--register-with-game-oasis")
        {
            string root = args is [_, "--data-directory", var directory] ? Path.GetFullPath(directory) : args.Length == 1 ? GameOasisRegistration.DefaultRoot : throw new ArgumentException("Expected --register-with-game-oasis [--data-directory <path>]");
            new LocalApplicationCatalog(Path.Combine(root, "local-applications.local.json")).Register(Path.Combine(AppContext.BaseDirectory, "local-app.json"));
            return;
        }
        if (args is ["--register-engine", var executable, "--data-directory", var rootPath])
        { GameOasisRegistration.RegisterEngine(rootPath, executable); return; }
        bool selfPlay = args is ["--self-play"];
        bool continuousMode = args is ["--continuous"];
        bool room = args.Length == 0 || args is ["--local-match"] || selfPlay || continuousMode;
        IReadOnlyList<EngineSpec>? engines = null;
        bool launchedByLobby = args.Length is 2 or 4 && args[0] == "--game-oasis-launch";
        if (launchedByLobby)
        {
            if (args.Length == 4 && args[2] != "--capture") throw new ArgumentException("Expected --game-oasis-launch <request> [--capture <png>]");
            var requestPath = args[1];
            engines = EngineSpec.FromRequest(LocalApplicationRequest.Read(requestPath));
            AppLog.Write("lobby.request", new { candidates = engines.Count });
            File.Delete(requestPath); room = true;
            args = args.Length == 4 ? ["--capture-room", args[3]] : ["--local-match"];
        }
        string? capture = null; bool playSmoke = false;
        if (args is ["--capture", var path]) capture = Path.GetFullPath(path);
        else if (args is ["--capture-room", var setupPath]) { capture = Path.GetFullPath(setupPath); room = true; }
        else if (args is ["--play-smoke", var smokePath]) { capture = Path.GetFullPath(smokePath); room = true; playSmoke = true; }
        else if (args is ["--self-play-smoke", var selfPath]) { capture = Path.GetFullPath(selfPath); room = true; playSmoke = true; selfPlay = true; }
        else if (args is ["--capture-self-play-room", var selfSetup]) { capture = Path.GetFullPath(selfSetup); room = true; selfPlay = true; }
        else if (args is ["--capture-continuous-room", var continuousSetup]) { capture = Path.GetFullPath(continuousSetup); room = true; selfPlay = true; continuousMode = true; }
        else if (!room && engines is null && args is not ["--demo"] && args is not ["--board"])
            throw new ArgumentException("Usage: OasisRenju [--local-match | --self-play [--headless --games N --output folder] | --board | --demo | --capture <png> | --capture-room <png> | --play-smoke <png> | --checks]");
        if (room && capture is null) ReportLocalFolders();
        WaterBoardGame? game = null;
        bool failed = false;
        try
        {
            AppLog.Write("graphics.construct.begin");
            game = new(args.Contains("--demo") || (capture is not null && !room), capture, room, engines, playSmoke, selfPlay || continuousMode, continuousMode, launchedByLobby);
            AppLog.Write("graphics.run.begin");
            game.Run();
            AppLog.Write("graphics.run.end");
        }
        catch (Exception e) { failed = true; AppLog.Error("graphics.run.failed", e); throw; }
        finally
        {
            try { game?.Dispose(); }
            catch (Exception e) when (failed) { AppLog.Error("graphics.cleanup.failed", e); }
        }
    }
}
