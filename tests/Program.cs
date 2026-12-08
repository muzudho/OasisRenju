using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameOasis.Shared.LocalApplications;
using OasisRenju.Rules;
using RMove = OasisRenju.Rules.Move;

if (args.Length > 1 && args[0] == "--records")
{
    foreach (string path in args.Skip(1))
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(path, "record.json")));
        var moves = document.RootElement.GetProperty("moves").Deserialize<RMove[]>(LocalApplicationRequest.Json)!;
        var position = Position.FromMoves(moves);
        if (position.Result != document.RootElement.GetProperty("result").GetString()) throw new Exception("Stored result differs from replay");
        Console.WriteLine($"RECORD OK {Path.GetFileName(path)}: {moves.Length} moves, {position.Result}");
    }
    return;
}

if (args is ["--fake-stall"]) { await Task.Delay(TimeSpan.FromMinutes(5)); return; }
if (args is ["--fake-illegal"] or ["--fake-exit"] or ["--fake-bad-protocol"])
{
    while (Console.ReadLine() is { } line)
    {
        if (line.Contains("hello")) Console.WriteLine(args[0] == "--fake-bad-protocol" ? "{}" : "{\"type\":\"ready\",\"protocol\":\"renju-json-v1\",\"name\":\"Fake\",\"version\":\"test\"}");
        else if (line.Contains("go"))
        {
            if (args[0] == "--fake-exit") return;
            Console.WriteLine("{\"type\":\"bestmove\",\"move\":{\"x\":0,\"y\":0}}");
        }
        else return;
        Console.Out.Flush();
    }
    return;
}

void Require(bool ok, string label) { if (!ok) throw new Exception(label); Console.WriteLine("PASS " + label); }
Position Fixture((int X,int Y)[] black, (int X,int Y)[]? white = null, bool whiteTurn = false)
{
    // Isolated tactical positions, deliberately independent of the legal replay constructor.
    var p = new Position();
    var cells = (byte[])typeof(Position).GetField("cells", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(p)!;
    foreach (var (x,y) in black) cells[y * 15 + x] = 1;
    foreach (var (x,y) in white ?? []) cells[y * 15 + x] = 2;
    for (int i = 0; i < (whiteTurn ? 3 : 2); i++) p.Moves.Add(new(-1,-1));
    return p;
}
var centre = new RMove(7,7);
var empty = new Position();
Require(!empty.Examine(new(0,0)).Legal && empty.Examine(centre).Legal, "centre first");
Require(!empty.Examine(RMove.Pass).Legal && !empty.Examine(new(-2,7)).Legal, "opening pass and bounds");
empty.Play(centre); Require(!empty.Examine(centre).Legal, "occupied");
var cross = Fixture([(6,7),(8,7),(7,6),(7,8)]);
Require(!cross.Examine(centre).Legal && cross.Examine(centre).Reason.Contains("三々"), "double three");
Require(cross.At(7,7) == 0, "analysis restores board");
Require(!Fixture([(5,7),(8,7),(7,5),(7,8)]).Examine(centre).Legal, "broken double three");
Require(Fixture([(6,7),(8,7),(7,6),(7,8)], [(7,5)]).Examine(centre).Legal, "blocked pseudo three");
Require(Fixture([(6,7),(8,7),(7,6),(7,8),(5,4),(5,5),(5,6),(5,8),(5,9),(9,4),(9,5),(9,6),(9,8),(9,9)]).Examine(centre).Legal, "pseudo three whose extensions are forbidden overlines");
Require(Fixture([(0,1),(2,1),(1,0),(1,2)]).Examine(new(1,1)).Legal, "edge pseudo threes");
Require(!Fixture([(5,7),(6,7),(8,7),(7,5),(7,6),(7,8)]).Examine(centre).Legal, "cross double four");
Require(!Fixture([(3,7),(5,7),(6,7),(9,7)]).Examine(centre).Legal, "two fours in one direction");
Require(Fixture([(5,7),(6,7),(8,7)]).Examine(centre).Legal, "one open four counts once");
Require(!Fixture([(4,7),(5,7),(6,7),(8,7),(9,7)]).Examine(centre).Legal, "black overline");
Require(Fixture([(3,7),(4,7),(5,7),(6,7)]).Examine(centre).Wins, "black exact five");
Require(Fixture([(3,7),(4,7),(5,7),(6,7),(7,4),(7,5),(7,6),(7,8),(7,9)]).Examine(centre).Wins, "exact five precedence over overline");
Require(Fixture([], [(4,7),(5,7),(6,7),(8,7),(9,7)], true).Examine(centre).Wins, "white overline wins");
var draw = Position.FromMoves([centre, new(0,0), new(8,8)]);
draw.Play(RMove.Pass); draw.Play(RMove.Pass);
Require(draw.Result == "draw" && !draw.Examine(new(1,1)).Legal, "two passes and terminal guard");
BoardRecord.Check();

var root = Path.GetFullPath(Path.Combine("artifacts", "checks-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
var logDirectory = Path.Combine(root, "rotation");
using (var diagnostic = new DiagnosticLog(logDirectory, segmentBytes: 256, retainedFiles: 4))
{
    diagnostic.Write("test.live", new { value = "日本語の操作" });
    using (var live = new StreamReader(new FileStream(diagnostic.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
        Require(live.ReadLine()!.Contains("test.live"), "diagnostic flushed before close");
    for (int i = 0; i < 30; i++) diagnostic.Write("test.rotate", new { i, detail = new string('x', 200) });
}
var segments = Directory.GetFiles(logDirectory, "session-*.jsonl");
Require(segments.Length <= 4, "diagnostic rotation limits retention");
foreach (string segment in segments)
    foreach (string line in File.ReadLines(segment)) using (JsonDocument.Parse(line)) { }
Require(true, "rotated logs remain valid JSON lines");
AppLog.Start(["--local-match", "PRIVATE_ARGUMENT_NOT_TO_LOG", "--example=PRIVATE_INLINE_ARGUMENT"], Path.Combine(root, "app"));
AppLog.Error("test.nested.error", new InvalidOperationException("outer", new IOException("inner")));
var appPath = AppLog.CurrentPath!;
AppLog.Stop(0);
string appContents = File.ReadAllText(appPath);
Require(appContents.Contains("inner") && appContents.Contains("app.exit") && !appContents.Contains("PRIVATE_ARGUMENT_NOT_TO_LOG") && !appContents.Contains("PRIVATE_INLINE_ARGUMENT"), "exception details, clean exit and argument filtering");
AppLog.Start([], Path.Combine(root, "match-app"));
var enginePath = Path.GetFullPath(args.Length > 0 ? args[0] : "../KifuwarabeRenjuSilicone/bin/Release/net8.0/KifuwarabeRenjuSilicone.dll");
var engine = new EngineSpec("Silicone test", enginePath);
var watch = System.Diagnostics.Stopwatch.StartNew();
await using (var client = new EngineClient(engine, _ => { }))
{
    await client.Initialize(CancellationToken.None);
    Require(client.Name.Contains("Silicone"), "real child process handshake");
    var p = new Position();
    while (p.Result is null && p.Moves.Count < 225)
    {
        var move = await client.Choose(p.Moves, CancellationToken.None);
        if (!p.Play(move).Legal) throw new Exception($"Engine illegal move {p.Moves.Count + 1}");
    }
    Require(p.Result is not null, "real engine game reaches terminal state");
}
Console.WriteLine($"ENGINE GAME {watch.ElapsedMilliseconds} ms");

async Task WaitReady(LocalMatch m, Func<bool> condition)
{
    // Match the product's 120-second startup allowance (e.g. antivirus scanning a new EXE).
    var deadline = DateTime.UtcNow.AddSeconds(130);
    while (!condition())
    {
        m.Tick();
        if (m.Result == "error") throw new Exception(m.Notice);
        if (DateTime.UtcNow > deadline) throw new TimeoutException(m.Notice);
        await Task.Delay(10);
    }
}
using (var match = new LocalMatch(engine, 1, Path.Combine(root, "human-black")))
{
    await WaitReady(match, () => match.HumanTurn);
    Require(!match.HumanMove(new(0,0)) && match.HumanMove(centre), "human black validates centre");
    var liveRecord = JsonNode.Parse(File.ReadAllText(Path.Combine(match.RecordDirectory, "record.json")))!;
    Require(liveRecord["result"]!.GetValue<string>() == "running" && liveRecord["moves"]!.AsArray().Count == 1, "running game checkpoint saved immediately");
    match.Tick(); match.Record.Seek(0);
    await WaitReady(match, () => match.Record.Moves.Count == 2);
    Require(match.Record.Cursor == 0 && !match.HumanMove(new(1,1)), "engine reply preserves review cursor");
    Require(File.ReadAllText(Path.Combine(match.RecordDirectory, "engine.log")).Contains("bestmove"), "engine communication persisted before game ends");
    match.Record.Seek(2); match.Resign();
    Require(File.Exists(Path.Combine(match.RecordDirectory, "record.json")), "resignation saves record");
}
using (var match = new LocalMatch(engine, 2, Path.Combine(root, "human-white")))
{
    await WaitReady(match, () => match.Record.Moves.Count == 1 && match.HumanTurn);
    Require(match.Record.Moves[0] == new Move(7,7) && match.HumanMove(new(8,7)), "engine black opens and human white responds");
}
var aborted = JsonNode.Parse(File.ReadAllText(Path.Combine(root,"human-white","record.json")))!;
Require(aborted["result"]!.GetValue<string>() == "aborted", "close saves aborted match");

var fakePath = Path.GetFullPath(typeof(EngineSpec).Assembly.Location);
foreach (string mode in new[] { "--fake-illegal", "--fake-exit", "--fake-bad-protocol" })
{
    using var m = new LocalMatch(new("Fake", fakePath, mode), 2, Path.Combine(root, mode));
    var deadline = DateTime.UtcNow.AddSeconds(10);
    while (m.Result is null && DateTime.UtcNow < deadline) { m.Tick(); await Task.Delay(10); }
    Require(mode == "--fake-illegal" ? m.Result == "white-win (engine-illegal)" : m.Result == "error", "engine fault " + mode);
    Require(m.Record.Moves.Count == 0, "fault cannot append invalid move");
}
var stopWatch = System.Diagnostics.Stopwatch.StartNew();
await using (var stalled = new EngineClient(new("Stall", fakePath, "--fake-stall"), _ => { }))
{
    using var deadline = new CancellationTokenSource(100);
    bool cancelled = false;
    try { await stalled.Initialize(deadline.Token); } catch (OperationCanceledException) { cancelled = true; }
    Require(cancelled, "cancelling a stalled engine");
}
Require(stopWatch.Elapsed < TimeSpan.FromSeconds(5), "stalled child cleaned up promptly");

var launch = new LocalApplicationRequest(1, "test", [new("good","Good",enginePath,"--test",root,[]),new("go","Go",enginePath,"",root,["GTP"])], [new("entry","Entry","good",new Dictionary<string,string>{{"Unsupported","1"}})]);
var projected = EngineSpec.FromRequest(launch);
Require(projected.Count == 2 && projected[0].Arguments == "--test" && projected[0].Options?.Count == 1 && projected[1].WorkingDirectory == root, "lobby projection preserves launch data and filters Go");
var catalogPath = Path.Combine(root,"GtpEngines","gtp-engine-list.json");
Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
string original = "{\"engines\":[{\"id\":\"existing\",\"displayName\":\"Existing\",\"executablePath\":\"other.exe\"}],\"gtpParticipationDefaults\":{\"existing\":{\"custom\":42}},\"unknown\":true}";
File.WriteAllText(catalogPath, original);
GameOasisRegistration.RegisterEngine(root, enginePath); GameOasisRegistration.RegisterEngine(root, enginePath);
var catalog = JsonNode.Parse(File.ReadAllText(catalogPath))!;
Require(catalog["engines"]!.AsArray().Count == 2 && catalog["unknown"]!.GetValue<bool>() && catalog["gtpParticipationDefaults"]!["existing"]!["custom"]!.GetValue<int>() == 42, "registration idempotent and preserves existing settings");
Require(File.ReadAllText(catalogPath + ".before-renju.bak") == original, "registration backup");
var sessionPath = AppLog.CurrentPath!;
AppLog.Stop(0);
string session = File.ReadAllText(sessionPath);
Require(session.Contains("match.human.illegal") && session.Contains("match.engine.error") && session.Contains("match.aborted"), "session traces rejected moves, engine errors and close");
Console.WriteLine("ALL CHECKS PASSED " + root);
