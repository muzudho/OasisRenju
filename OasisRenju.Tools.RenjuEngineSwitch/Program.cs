using System.Text;
using System.Text.Json.Nodes;
using GameOasis.Shared.EngineSwitching;

Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);
EngineLaunch? launch = null;
Task? relay = null;
try
{
    string root = AppContext.BaseDirectory;
    int? slot = null;
    for (int i = 0; i < args.Length; i += 2)
    {
        if (i + 1 >= args.Length) throw new ArgumentException("Expected --root <folder> --slot <auto|1..9>.");
        if (args[i] == "--root") root = Path.GetFullPath(args[i + 1]);
        else if (args[i] == "--slot") slot = args[i + 1] == "auto" ? null : int.Parse(args[i + 1]);
        else throw new ArgumentException("Unknown switch option.");
    }
    var control = new EngineSwitchController(root, Console.Error.WriteLine);
    while (await Console.In.ReadLineAsync() is { } line)
    {
        if (line == "quit") break;
        var request = JsonNode.Parse(line)?.AsObject() ?? throw new FormatException("Expected JSON object.");
        string? type = request["type"]?.GetValue<string>();
        if (type == "quit") break;
        if (launch is null)
        {
            if (type != "hello" || request["protocol"]?.GetValue<string>() != "renju-json-v1") throw new FormatException("Send hello before go.");
            // hello is the match's initialization boundary. Pin this child until quit/EOF.
            launch = control.Start(slot);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(110));
            await launch.Process.StandardInput.WriteLineAsync(line.AsMemory(), timeout.Token);
            await launch.Process.StandardInput.FlushAsync(timeout.Token);
            var response = await launch.Process.StandardOutput.ReadLineAsync(timeout.Token) ?? throw new IOException("Engine closed before ready.");
            var ready = JsonNode.Parse(response)?.AsObject() ?? throw new FormatException("Invalid ready.");
            if (ready["type"]?.GetValue<string>() != "ready" || ready["protocol"]?.GetValue<string>() != "renju-json-v1") throw new FormatException("Selected engine does not speak renju-json-v1.");
            string binary = Path.ChangeExtension(launch.Executable, ".dll");
            if (!File.Exists(binary)) binary = launch.Executable;
            using var data = File.OpenRead(binary);
            ready["name"] = (ready["name"]?.GetValue<string>() ?? "Engine") + $" / {launch.Primary}系";
            ready["engineSwitch"] = new JsonObject { ["slot"] = launch.Primary, ["wrapperPid"] = Environment.ProcessId, ["enginePid"] = launch.Process.Id, ["executable"] = launch.Executable, ["binarySha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)) };
            Console.WriteLine(ready.ToJsonString()); await Console.Out.FlushAsync();
            relay = Task.Run(async () =>
            {
                while (await launch.Process.StandardOutput.ReadLineAsync() is { } reply) { Console.WriteLine(reply); await Console.Out.FlushAsync(); }
            });
        }
        else
        {
            if (type != "go") throw new FormatException("Slot is fixed for this match; expected go or quit.");
            await launch.Process.StandardInput.WriteLineAsync(line); await launch.Process.StandardInput.FlushAsync();
        }
    }
    return 0;
}
catch (Exception e) when (e is not OutOfMemoryException)
{
    Console.Error.WriteLine(e);
    Console.WriteLine(new JsonObject { ["type"] = "error", ["message"] = e.Message }.ToJsonString()); await Console.Out.FlushAsync();
    return 1;
}
finally
{
    if (launch is not null)
    {
        var child = launch.Process;
        try
        {
            if (!child.HasExited)
            {
                try { await child.StandardInput.WriteLineAsync("{\"type\":\"quit\"}"); await child.StandardInput.FlushAsync(); } catch (IOException) { }
                using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try { await child.WaitForExitAsync(grace.Token); } catch (OperationCanceledException) { child.Kill(true); await child.WaitForExitAsync(); }
            }
            if (relay is not null) await relay;
            launch.WriteStatus("stopped", child.ExitCode);
        }
        finally { child.Dispose(); }
    }
}
