using GameOasis.Shared.LocalApplications;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        try { Run(args); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OasisRenju");
            Directory.CreateDirectory(directory); File.WriteAllText(Path.Combine(directory, "last-error.log"), error.ToString());
            if (args.Any(a => a.Contains("register") || a.Contains("capture") || a.Contains("smoke") || a == "--checks")) Console.Error.WriteLine(error);
            else System.Windows.Forms.MessageBox.Show(error.Message, "OasisRenju", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
            Environment.ExitCode = 1;
        }
    }
    private static void Run(string[] args)
    {
        if (args is ["--checks"]) { BoardRecord.Check(); return; }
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
        bool room = args.Length == 0 || args is ["--local-match"];
        IReadOnlyList<EngineSpec>? engines = null;
        if (args.Length is 2 or 4 && args[0] == "--game-oasis-launch")
        {
            if (args.Length == 4 && args[2] != "--capture") throw new ArgumentException("Expected --game-oasis-launch <request> [--capture <png>]");
            var requestPath = args[1];
            engines = EngineSpec.FromRequest(LocalApplicationRequest.Read(requestPath));
            File.Delete(requestPath); room = true;
            args = args.Length == 4 ? ["--capture-room", args[3]] : ["--local-match"];
        }
        string? capture = null; bool playSmoke = false;
        if (args is ["--capture", var path]) capture = Path.GetFullPath(path);
        else if (args is ["--capture-room", var setupPath]) { capture = Path.GetFullPath(setupPath); room = true; }
        else if (args is ["--play-smoke", var smokePath]) { capture = Path.GetFullPath(smokePath); room = true; playSmoke = true; }
        else if (!room && engines is null && args is not ["--demo"] && args is not ["--board"])
            throw new ArgumentException("Usage: OasisRenju [--local-match | --board | --demo | --capture <png> | --capture-room <png> | --play-smoke <png> | --checks]");
        using var game = new WaterBoardGame(args.Contains("--demo") || (capture is not null && !room), capture, room, engines, playSmoke);
        game.Run();
    }
}
