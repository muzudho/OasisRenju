internal static class ContinuousCommand
{
    public static int Run(string[] args)
    {
        var options = new Dictionary<string, string>();
        for (int i = 2; i < args.Length; i += 2)
            if (i + 1 >= args.Length || args[i] is not ("--switch-root" or "--output" or "--slots" or "--max-games" or "--interval-seconds" or "--jitter-seconds") || !options.TryAdd(args[i], args[i + 1])) throw new ArgumentException("Invalid continuous-match options.");
        string root = Path.GetFullPath(options.GetValueOrDefault("--switch-root") ?? SwitchingSlots.DefaultRoot);
        string wrapper = SwitchingSlots.Wrapper ?? throw new FileNotFoundException("Publish the Renju switching wrapper first.");
        SwitchingSlots.Bootstrap(root, EngineSpec.Default() ?? throw new FileNotFoundException("Silicone is missing"));
        string output = options.GetValueOrDefault("--output") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OasisRenju", "LocalMatch", "Continuous");
        int[] slots = (options.GetValueOrDefault("--slots") ?? "2,3").Split(',').Select(int.Parse).ToArray();
        int maximum = options.TryGetValue("--max-games", out var max) ? int.Parse(max) : int.MaxValue;
        if (maximum < 1) throw new ArgumentOutOfRangeException("--max-games");
        double Seconds(string name, double fallback) => options.TryGetValue(name, out var value) ? double.Parse(value, System.Globalization.CultureInfo.InvariantCulture) : fallback;
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += handler;
        try
        {
            using var series = new ContinuousMatches(root, wrapper, output, slots, interval: TimeSpan.FromSeconds(Seconds("--interval-seconds", 1800)), jitter: TimeSpan.FromSeconds(Seconds("--jitter-seconds", 120)), moveDelay: 0);
            while (!stop.IsCancellationRequested && series.Error is null && series.CompletedRounds < maximum)
            { series.Tick(); Thread.Sleep(20); }
            if (series.Error is not null) throw new InvalidOperationException(series.Error);
            Console.WriteLine(Path.GetFullPath(output));
            return stop.IsCancellationRequested ? 130 : 0;
        }
        finally { Console.CancelKeyPress -= handler; }
    }
}
