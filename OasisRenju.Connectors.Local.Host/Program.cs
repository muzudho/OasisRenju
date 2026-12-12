using System.Text.Json;
using OasisRenju.Connectors.Local.Gui;

// Optional standalone stdio host. The lobby GUI module owns its own worker without a playroom window.
if (args is ["--connector-info"])
{
    using var info = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "connector.json")));
    Console.WriteLine(JsonSerializer.Serialize(info.RootElement)); return 0;
}
if (args is ["--report-record-folders", "--config", var config])
{
    try
    {
        var settings = LocalConnectorSettings.Load(Path.GetFullPath(config));
        settings.Validate();
        return settings.PublishRecordFolders() ? 0 : 1;
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidDataException)
    {
        Console.Error.WriteLine(error.Message);
        return 1;
    }
}
if (args is not ["--config", _])
{
    Console.Error.WriteLine("Usage: OasisRenju.Connectors.Local.Host --config <settings.local.json>\nstdout: JSON status; stdin: stop or EOF stops both engines.");
    return 2;
}
using var connector = new LocalConnector();
try
{
    connector.Start(LocalConnectorSettings.Load(Path.GetFullPath(args[1])), AppContext.BaseDirectory);
    using var cancel = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
    var input = Console.In.ReadLineAsync();
    while (!cancel.IsCancellationRequested && connector.IsRunning)
    {
        Console.WriteLine(JsonSerializer.Serialize(connector.Snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        if (input.IsCompleted)
        {
            string? line = await input;
            if (line is null || line.Trim().Equals("stop", StringComparison.OrdinalIgnoreCase)) break;
            input = Console.In.ReadLineAsync();
        }
        await Task.Delay(250);
    }
    await connector.StopAsync();
    Console.WriteLine(JsonSerializer.Serialize(connector.Snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    return connector.Snapshot.Phase == "Error" ? 1 : 0;
}
catch (Exception e) when (e is not OutOfMemoryException) { Console.Error.WriteLine(e); return 1; }
