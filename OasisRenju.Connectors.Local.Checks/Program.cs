using GameOasis.Shared.Gui.Connectors;
using Microsoft.Xna.Framework;
using OasisRenju.Connectors.Local.Gui;
using OasisRenju.Rules;
using StationeryUI.Platform;
using System.Diagnostics;
using System.Text.Json;

if (args is ["--capture", var content, var captureOutput]) { ConnectorCapture.Run(content, captureOutput); return; }
if (args is ["--capture-league",var leagueContent,var leagueOutput,var leagueData]) { ConnectorCapture.Run(leagueContent,leagueOutput,leagueData);return; }
if (args is ["--failure", var failurePackage])
{
    string file = Path.GetFullPath("artifacts/unusable-output-" + Guid.NewGuid().ToString("N"));
    File.WriteAllText(file, "This fixture is a file, not an output directory.");
    using var failing = new LocalConnector();
    failing.Start(new LocalConnectorSettings { OutputDirectory = file, SwitchRoot = file + "-shelf" }, failurePackage);
    await Until(() => !failing.IsRunning, "unusable storage reported");
    await failing.StopAsync();
    Check(failing.Snapshot.Phase == "Error" && failing.Snapshot.BlackPid is null && failing.Snapshot.WhitePid is null, "unusable output reports Error without leaking engines or faulting stop");
    File.Delete(file); return;
}
if (args.Length != 1) throw new ArgumentException("Expected published connector directory");
string package = Path.GetFullPath(args[0]);
string output = Path.GetFullPath("artifacts/connector-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(output);
void Check(bool condition, string label) { if (!condition) throw new Exception(label); Console.WriteLine("PASS " + label); }
async Task Until(Func<bool> condition, string label)
{
    var deadline = Stopwatch.StartNew();
    while (!condition()) { if (deadline.Elapsed > TimeSpan.FromMinutes(8)) throw new TimeoutException(label); await Task.Delay(25); }
}
var settings = new LocalConnectorSettings { LeagueEnabled=false, SwitchRoot = Path.Combine(output, "shelf"), OutputDirectory = Path.Combine(output, "records"), IntervalSeconds = 2, JitterSeconds = 0 };
string config = Path.Combine(output, "settings.local.json"); settings.Save(config);
try { (settings with { Slots = [2, 2] }).Validate(); throw new Exception("invalid config accepted"); } catch (InvalidDataException) { }
Check(LocalConnectorSettings.Load(config).Slots.SequenceEqual([2,3]), "settings validate and round-trip");

using var loaded = ConnectorGuiModuleLoader.LoadOwned(Path.Combine(package, "connector.json"))!;
Check(loaded.Module.Id == LocalConnectorGuiModule.ConnectorId, "published package loads using the real shared module loader");
Check(!loaded.Module.GetType().Assembly.GetReferencedAssemblies().Any(a => a.Name == "KifuwarabeGo2026.GameOasis.Gui"), "no host GUI implementation dependency");
using var module = new LocalConnectorGuiModule(config);
Func<ConnectorActivity>? activity = null; Func<Task>? stop = null; Action? dispose = null;
bool started = false;
module.Initialize(new ConnectorGuiContext
{
    Drawing = () => throw new Exception("hidden test must never request a graphics device"), DrawBackground = () => throw new Exception("unexpected draw"),
    Clipboard = new Clipboard(), OpenFile = (_, _) => null,
    Engines = () => [], Entries = () => [], Identities = () => [],
    FindConnector = protocol => protocol == "RENJU" ? new(module.Id, module.Title, "RENJU", "game-oasis.renju-stdio.v1", "0.1.0", Path.Combine(package, "OasisRenju.Connectors.Local.Host.exe"), Path.Combine(package, "connector.json")) : null,
    OpenServerSelector = (_, _, _, _) => throw new Exception("no remote server needed"), ReturnToLobby = () => { },
    ShowMessage = (_, _) => { }, Log = (a, b) => Console.WriteLine("LOG " + a + " " + b),
    RegisterConnection = (id, a, s, d) => { Check(id == LocalConnectorGuiModule.ConnectionId, "connection has its own stop target"); activity = a; stop = s; dispose = d; },
    CanStart = _ => true, Started = (_, _) => started = true
});
module.Open(); module.Hide();
Check(!module.IsRunning, "opening and hiding does not start games");
module.Open(); module.Click(new Point(200, 750)); module.Hide();
Check(started && module.IsRunning && !module.IsOpen, "run is registered and stays alive after hiding");
await Until(() => activity!().CanWatch || !module.IsRunning, "first game started");
Check(module.IsRunning && activity!().CanWatch, "connection status can watch without any draw or update calls");
Check(module.OpenConnection(LocalConnectorGuiModule.ConnectionId, true), "status opens the observer"); module.Hide();
Check(module.IsRunning, "closing observer does not stop worker");
using (var duplicate = new LocalConnector())
{
    duplicate.Start(settings with { OutputDirectory = Path.Combine(output, "other-records") }, package);
    await Until(() => !duplicate.IsRunning, "duplicate runner rejected");
    Check(duplicate.Snapshot.Phase == "Error", "same shelf cannot run in a second window or lobby");
}
int Finished() => Directory.GetFiles(settings.OutputDirectory, "record.json", SearchOption.AllDirectories)
    .Count(path =>
    {
        // A checkpoint is atomically replaced while the match runs; readers must permit rename/delete.
        try { using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var d = JsonDocument.Parse(file); return d.RootElement.GetProperty("result").GetString() is not ("running" or "aborted"); }
        catch (IOException) { return false; }
    });
await Until(() => Finished() >= 2 || !module.IsRunning, "two background games completed");
Check(module.IsRunning && Finished() >= 2, "two full games finish while only the status callback is available");
await stop!();
Check(!module.IsRunning && !activity!().IsRunning && activity().Phase == "Disconnected", "status stop waits for both engine cleanups");
var processIds = new HashSet<int>();
var pairs = new List<(int Black, int White)>();
foreach (string path in Directory.GetFiles(settings.OutputDirectory, "record.json", SearchOption.AllDirectories))
{
    using var d = JsonDocument.Parse(File.ReadAllText(path)); var record = d.RootElement;
    string result = record.GetProperty("result").GetString()!;
    var players = record.GetProperty("players");
    int? Pid(string colour) => players.GetProperty(colour).GetProperty("processId").ValueKind == JsonValueKind.Number ? players.GetProperty(colour).GetProperty("processId").GetInt32() : null;
    if (Pid("black") is { } b && Pid("white") is { } w) { Check(b != w, "black and white use different processes"); processIds.Add(b); processIds.Add(w); }
    foreach (string colour in new[] { "black", "white" })
        if (players.GetProperty(colour).GetProperty("engineSwitch").ValueKind == JsonValueKind.Object)
            processIds.Add(players.GetProperty(colour).GetProperty("engineSwitch").GetProperty("enginePid").GetInt32());
    if (result == "aborted") continue;
    Check(result != "running" && result != "error", "saved game is terminal");
    var moves = record.GetProperty("moves").Deserialize<OasisRenju.Rules.Move[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    Check(Position.FromMoves(moves).Result == result, "connector record replays legally");
    pairs.Add((players.GetProperty("black").GetProperty("engineSwitch").GetProperty("slot").GetInt32(), players.GetProperty("white").GetProperty("engineSwitch").GetProperty("slot").GetInt32()));
}
Check(pairs.Contains((2,3)) && pairs.Contains((3,2)), "successive games swap 2 vs 3 colours");
foreach (int pid in processIds)
{
    try { using var p = Process.GetProcessById(pid); Check(p.HasExited, "child exited"); } catch (ArgumentException) { }
}
Check(File.Exists(Path.Combine(settings.OutputDirectory, "continuous-state.json")), "next due time persisted");
Check(Directory.GetFiles(Path.Combine(settings.OutputDirectory, "ConnectorLogs"), "*.jsonl").Any(), "connector diagnostics saved");
dispose!();
Console.WriteLine("ALL CONNECTOR CHECKS PASSED " + output);

sealed class Clipboard : IClipboardService
{
    public bool TrySetText(string text) => false;
    public bool TryGetText(out string text) { text = ""; return false; }
}
