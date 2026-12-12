using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameOasis.Shared.Gui.Connectors;
using Microsoft.Xna.Framework;
using StationeryUI.Platform;

bool fallback=args is ["--league-fallback",_];
bool leagueMode=fallback || args is ["--league",_];
if (args.Length != 1 && !leagueMode) throw new ArgumentException("Expected [--league|--league-fallback] connector package directory");
string package = Path.GetFullPath(args[^1]);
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
string primary = fallback ? Path.Combine(output, "unavailable-primary") : records;
if (fallback) File.WriteAllText(primary, "A file cannot be used as a directory.");
string config = Path.Combine(output, "settings.local.json");
File.WriteAllText(config, JsonSerializer.Serialize(new { schemaVersion = 1, leagueEnabled=leagueMode,gameOasisDataDirectory=Path.Combine(output,"lobby"),slots = new[] {2,3}, intervalSeconds = 2, jitterSeconds = 0, switchRoot = shelf, outputDirectory = primary, secondaryOutputDirectory = fallback ? records : null }, json));
string loadedConfig=Path.Combine(output,"lobby/RenjuConnector/settings.local.json");Directory.CreateDirectory(Path.GetDirectoryName(loadedConfig)!);File.Copy(config,loadedConfig);
if(leagueMode)
{
    string data=Path.Combine(output,"lobby");Directory.CreateDirectory(Path.Combine(data,"GtpEngines"));Directory.CreateDirectory(Path.Combine(data,"Players"));
    File.WriteAllText(Path.Combine(data,"GtpEngines/gtp-engine-list.json"),JsonSerializer.Serialize(new{engines=new[]{new{id="silicone",displayName="Silicone",executablePath=Path.Combine(package,"engines/Silicone/KifuwarabeRenjuSilicone.exe"),arguments=""}}},json));
    File.WriteAllText(Path.Combine(data,"Players/player-list.json"),JsonSerializer.Serialize(new{players=Enumerable.Range(1,2).Select(i=>new{id="entry-"+i,displayName="Silicone entry "+i,kind="computer",engineProfileId="silicone",engineOptionOverrides=new Dictionary<string,string>{{"ImmediateWin",(i==2).ToString()},{"ImmediateDefense","False"},{"DoubleThreat","False"},{"PreemptiveDefense","False"}}}).ToArray()},json));
}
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
    module.Open(); module.Click(new Point(200,leagueMode?880:750)); module.Hide();
    var watch = Stopwatch.StartNew();
    int count = 0;
    while (watch.Elapsed < TimeSpan.FromMinutes(9))
    {
        var state = activity!();
        if (state.Phase == "Error") throw new Exception(state.Status);
        string stateFile=Path.Combine(records,leagueMode?"league-state.json":"continuous-state.json");
        if (File.Exists(stateFile))
        {
            try { count = JsonNode.Parse(File.ReadAllText(stateFile))!["round"]!.GetValue<int>(); }
            catch (IOException) { }
        }
        if (count >= 2) break;
        if (!module.IsRunning) throw new Exception("Worker unexpectedly stopped: " + state.Status);
        await Task.Delay(40);
    }
    if (count < 2) throw new TimeoutException("Two hidden games did not finish");
    await stop!();
    if (module.IsRunning) throw new Exception("Worker still running after stop");
    if(leagueMode)
    {
        foreach(string record in Directory.EnumerateFiles(records,"record.json",SearchOption.AllDirectories))
        {var r=JsonNode.Parse(File.ReadAllText(record))!;if(r["players"]!["black"]!["engineSwitch"] is not null||r["players"]!["white"]!["engineSwitch"] is not null)throw new Exception("Unexpected switching wrapper");}
        if (fallback)
        {
            var report = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "lobby/reports/oasisrenju-connector/record-folders.json")))!;
            var folders = report["folders"]!.AsArray();
            if (folders.Count != 2 || folders[0]!["directory"]!.GetValue<string>() != primary ||
                folders[1]!["directory"]!.GetValue<string>() != records ||
                !Directory.EnumerateFiles(records, "record.json", SearchOption.AllDirectories).Any())
                throw new Exception("Fallback did not save records or report both folders.");
        }
        Console.WriteLine("PASS real host contracts: direct-entry league; two hidden games; no wrappers; stop completed");
        Console.WriteLine("HOST_LEAGUE_ABI_OK "+output);return;
    }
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
