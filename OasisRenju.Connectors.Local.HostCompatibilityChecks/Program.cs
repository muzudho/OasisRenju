using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameOasis.Shared.Gui.Connectors;
using Microsoft.Xna.Framework;
using StationeryUI.Platform;

if (args.Length != 1) throw new ArgumentException("Expected connector package directory");
string package = Path.GetFullPath(args[0]);
string output = Path.GetFullPath("artifacts/host-abi-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(output);
Environment.SetEnvironmentVariable("GAMEOASIS_DATA_DIRECTORY", Path.Combine(output, "lobby"));
string shelf = Path.Combine(output, "shelf"), records = Path.Combine(output, "records");
Directory.CreateDirectory(shelf);
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
var engines = Enumerable.Range(1,3).Select(_ => new { path = Path.Combine(package, "engines/Silicone/KifuwarabeRenjuSilicone.exe"), arguments = Array.Empty<string>() }).ToArray();
File.WriteAllText(Path.Combine(shelf, "slots.json"), JsonSerializer.Serialize(new { schemaVersion = 1, engines }, json));
string black = Path.Combine(shelf, "instances/black"); Directory.CreateDirectory(black);
File.WriteAllText(Path.Combine(black, "engine-switch.json"), JsonSerializer.Serialize(new { schemaVersion = 1, primary = 2, engines }, json));
File.WriteAllText(Path.Combine(black, "request-primary.json"), JsonSerializer.Serialize(new Dictionary<string,object> { ["request-primary"] = 1, ["request-id"] = Guid.NewGuid().ToString("N") }));
string config = Path.Combine(output, "settings.local.json");
File.WriteAllText(config, JsonSerializer.Serialize(new { schemaVersion = 1, slots = new[] {2,3}, intervalSeconds = 2, jitterSeconds = 0, switchRoot = shelf, outputDirectory = records }, json));
Console.WriteLine("HOST_CONTRACT " + typeof(ConnectorGuiContext).Assembly.Location);
using var loaded = ConnectorGuiModuleLoader.LoadOwned(Path.Combine(package, "connector.json"))!;
var module = loaded.Module;
Func<ConnectorActivity>? activity = null; Func<Task>? stop = null;
module.Initialize(new ConnectorGuiContext
{
    Drawing = () => throw new Exception("Background test must not draw"), DrawBackground = () => throw new Exception("Background test must not draw"), Clipboard = new Clipboard(),
    OpenFile = (_,_) => config, Engines = () => [], Entries = () => [], Identities = () => [],
    FindConnector = _ => new(module.Id,module.Title,"RENJU","game-oasis.renju-stdio.v1","test",Path.Combine(package,"OasisRenju.Connectors.Local.Host.exe"),Path.Combine(package,"connector.json")),
    OpenServerSelector = (_,_,_,_) => { }, ReturnToLobby = () => { }, ShowMessage = (_,_) => { }, Log = (a,b) => Console.WriteLine(a+" "+b),
    RegisterConnection = (_,a,s,_) => {activity=a; stop=s;}, CanStart = _ => true, Started = (_,_) => { }
});
try
{
    module.Open(); module.Click(new Point(200,640)); module.Click(new Point(200,750)); module.Hide();
    var watch = Stopwatch.StartNew();
    int count = 0;
    while (watch.Elapsed < TimeSpan.FromMinutes(9))
    {
        var state = activity!();
        if (state.Phase == "Error") throw new Exception(state.Status);
        if (File.Exists(Path.Combine(records,"continuous-state.json")))
        {
            try { count = JsonNode.Parse(File.ReadAllText(Path.Combine(records,"continuous-state.json")))!["round"]!.GetValue<int>(); }
            catch (IOException) { }
        }
        if (count >= 2) break;
        if (!module.IsRunning) throw new Exception("Worker unexpectedly stopped: " + state.Status);
        await Task.Delay(40);
    }
    if (count < 2) throw new TimeoutException("Two hidden games did not finish");
    await stop!();
    if (module.IsRunning) throw new Exception("Worker still running after stop");
    var receipt = JsonNode.Parse(File.ReadAllText(Path.Combine(black,"request-primary-result.json")))!;
    if (receipt["status"]!.GetValue<string>() != "accepted") throw new Exception("Switch was not accepted");
    var control = JsonNode.Parse(File.ReadAllText(Path.Combine(black,"engine-switch.json")))!;
    if (control["primary"]!.GetValue<int>() != 1) throw new Exception("Black primary did not change");
    if (JsonNode.Parse(File.ReadAllText(Path.Combine(shelf,"instances/white/engine-switch.json")))!["primary"]!.GetValue<int>() != 3) throw new Exception("Black switch changed white");
    Console.WriteLine("PASS real host contracts: pending switch applied; two games completed while hidden; black/white independent; stop completed");
    Console.WriteLine("HOST_ABI_OK " + output);
}
finally { if (stop is not null) await stop(); }

sealed class Clipboard : IClipboardService
{
    public bool TrySetText(string text) => false;
    public bool TryGetText(out string text) { text = ""; return false; }
}
