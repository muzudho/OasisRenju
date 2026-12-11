using System.Text.Json;
using System.Text.Json.Nodes;
using OasisRenju.Rules;
using RMove=OasisRenju.Rules.Move;

void Check(bool ok,string message){if(!ok)throw new Exception(message);Console.WriteLine("PASS "+message);}
if(args is ["--catalog-paths"])
{
    string catalogRoot=Path.GetFullPath("artifacts/catalog-path-check-"+Guid.NewGuid().ToString("N"));
    string engine=Path.Combine(catalogRoot,"RenjuLeague","payload","KifuwarabeRenjuSilicone.exe");
    CandidateInbox.Register(catalogRoot,engine,"path fixture");
    string catalog=Path.Combine(catalogRoot,"GtpEngines","gtp-engine-list.json");
    var document=JsonNode.Parse(File.ReadAllText(catalog))!;
    var row=document["engines"]![0]!.AsObject();
    row["executablePath"]=Path.GetRelativePath(Path.GetDirectoryName(catalog)!,engine);
    row["workingDirectory"]=Path.GetRelativePath(Path.GetDirectoryName(catalog)!,Path.GetDirectoryName(engine)!);
    SwitchingSlots.Atomic(catalog,document);
    var entries=CandidateInbox.Read(catalogRoot);
    Check(entries.Length==9&&entries.All(e=>e.Executable==engine),"relative executable uses catalog directory instead of process directory");
    Check(entries.All(e=>e.WorkingDirectory==Path.GetDirectoryName(engine)),"relative working directory uses catalog directory");
    row.Remove("workingDirectory");SwitchingSlots.Atomic(catalog,document);
    Check(CandidateInbox.Read(catalogRoot).All(e=>e.WorkingDirectory==Path.GetDirectoryName(engine)),"missing working directory defaults to executable directory");
    row["executablePath"]=engine;SwitchingSlots.Atomic(catalog,document);
    Check(CandidateInbox.Read(catalogRoot).All(e=>e.Executable==engine),"absolute executable remains unchanged");
    return;
}
if(args is ["--legacy",var legacyEngine,var legacyRecord])
{
    await using(var plain=new EngineClient(new("legacy",Path.GetFullPath(legacyEngine)),_=>{}))
    {await plain.Initialize(CancellationToken.None);Check(await plain.Choose([],CancellationToken.None)==new RMove(7,7),"legacy engine still works without options");}
    bool refused=false;await using(var configured=new EngineClient(new("legacy configured",Path.GetFullPath(legacyEngine),Options:CandidateInbox.Preset(1)),_=>{}))
    {try{await configured.Initialize(CancellationToken.None);}catch(IOException){refused=true;}}
    Check(refused,"legacy engine cannot silently ignore requested options");
    string output=Path.GetFullPath("artifacts/legacy-article-check-"+Guid.NewGuid().ToString("N"));string record=Path.Combine(output,"game");Directory.CreateDirectory(record);
    File.Copy(legacyRecord,Path.Combine(record,"record.json"));File.WriteAllText(Path.Combine(output,"candidate-index.json"),"{\"games\":[],\"openings\":[],\"binaries\":[]}");
    Check(ArticleCandidates.Pick(record,output)is not null,"old three-field article index loads");Check(ArticleCandidates.Pick(record,output)is null,"duplicate article remains suppressed");return;
}
if(args is ["--feed",var feedPackage,var sourceRepo])
{
    string output=Path.GetFullPath("artifacts/feed-check-"+Guid.NewGuid().ToString("N"));
    var settings=new OasisRenju.Connectors.Local.Gui.LocalConnectorSettings{SourceRepository=Path.GetFullPath(sourceRepo),GameOasisDataDirectory=Path.Combine(output,"data"),OutputDirectory=Path.Combine(output,"records")};
    int pid;
    using(var feed=new OasisRenju.Connectors.Local.Gui.CandidateSourceFeed(settings,Path.GetFullPath(feedPackage)))
    {
        await Task.Delay(1500);
        pid=feed.ProcessId??throw new Exception("Watcher did not start");
    }
    bool running;try{using var process=System.Diagnostics.Process.GetProcessById(pid);running=!process.HasExited;}catch(ArgumentException){running=false;}
    Check(!running,"source watcher stops with connector");
    Check(!Directory.Exists(Path.Combine(settings.GameOasisDataDirectory,"RenjuLeague/Candidates")),"watcher does not publish uncommitted work");return;
}
if(args is ["--schedule",var scheduleEngine])
{
    string output=Path.GetFullPath("artifacts/schedule-check-"+Guid.NewGuid().ToString("N"));string scheduleData=Path.Combine(output,"data"),records=Path.Combine(output,"records");
    CandidateInbox.Register(scheduleData,Path.GetFullPath(scheduleEngine),"fixture");var players=CandidateInbox.Read(scheduleData).Select(LeagueMatches.Identify).ToArray();
    var method=typeof(LeagueMatches).GetMethod("Choose",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
    void Fixture(string directory,LeaguePlayer b,LeaguePlayer w,string result)
    {Directory.CreateDirectory(directory);SwitchingSlots.Atomic(Path.Combine(directory,"league-game.json"),new{black=new{id=b.Id,name=b.Name,version=b.Version},white=new{id=w.Id,name=w.Name,version=w.Version}});SwitchingSlots.Atomic(Path.Combine(directory,"record.json"),new{result});}
    using(var league=new LeagueMatches(records,scheduleData,()=>[],TimeSpan.FromMinutes(30),TimeSpan.FromMinutes(2)))
    {
        var pairs=new HashSet<(string,string)>();
        for(int i=0;i<72;i++)
        {
            var pair=((LeaguePlayer,LeaguePlayer))method.Invoke(league,[players])!;
            Check(pairs.Add((pair.Item1.Id,pair.Item2.Id)),"round-robin fixture "+(i+1)+" is unique");
            Fixture(Path.Combine(records,"fixture-"+i),pair.Item1,pair.Item2,"draw");
        }
        var next=((LeaguePlayer,LeaguePlayer))method.Invoke(league,[players])!;
        Check(league.Standings.All(s=>s.Games==16&&s.Draws==16&&s.Points==8),"nine players each play eight opponents in both colours");
        Fixture(Path.Combine(records,"aborted"),next.Item1,next.Item2,"aborted");
        var retried=((LeaguePlayer,LeaguePlayer))method.Invoke(league,[players])!;
        Check(retried.Item1.Id==next.Item1.Id&&retried.Item2.Id==next.Item2.Id,"aborted games do not consume a pairing");
    }
    string promotion=Path.Combine(output,"promotion");
    for(int i=0;i<40;i++)
    {
        if(i==39)
        {
            using var before=new LeagueMatches(promotion,scheduleData,()=>[],TimeSpan.FromMinutes(30),TimeSpan.FromMinutes(2));method.Invoke(before,[players.Take(2).ToArray()]);
            Check(JsonNode.Parse(File.ReadAllText(Path.Combine(promotion,"league-champion.json")))!["id"]!.GetValue<string>()==players[0].Id,"39 games do not promote");
        }
        bool candidateBlack=i%2==0;string result=i<26?(candidateBlack?"black-win":"white-win"):(candidateBlack?"white-win":"black-win");
        Fixture(Path.Combine(promotion,"fixture-"+i),candidateBlack?players[1]:players[0],candidateBlack?players[0]:players[1],result);
    }
    using(var after=new LeagueMatches(promotion,scheduleData,()=>[],TimeSpan.FromMinutes(30),TimeSpan.FromMinutes(2)))
    {method.Invoke(after,[players.Take(2).ToArray()]);Check(JsonNode.Parse(File.ReadAllText(Path.Combine(promotion,"league-champion.json")))!["id"]!.GetValue<string>()==players[1].Id,"40 games, 20 each colour, 65 percent promotes the configuration");}
    Console.WriteLine("SCHEDULE_CHECKS_OK "+output);return;
}
if(args is ["--probe",var path,var report])
{
    string engine=Path.GetFullPath(path);
    var win=new RMove[]{new(7,7),new(5,5),new(8,7),new(5,6),new(9,7),new(5,8),new(10,7),new(2,2)};
    var defend=new RMove[]{new(7,7),new(0,0),new(12,13),new(1,0),new(10,10),new(2,0),new(12,9),new(3,0)};
    var threat=new RMove[]{new(7,7),new(0,0),new(8,7),new(0,1),new(9,7),new(2,2)};
    var prevent=new RMove[]{new(7,7),new(6,6),new(0,0),new(7,6),new(12,13),new(8,6),new(12,9),new(1,1)};
    Position.FromMoves(win);Position.FromMoves(defend);Position.FromMoves(threat);Position.FromMoves(prevent);
    for(int i=1;i<=9;i++)
    {
        var options=CandidateInbox.Preset(i);
        await using var client=new EngineClient(new("preset "+i,engine,Options:options),_=>{});
        await client.Initialize(CancellationToken.None);
        Check(client.AppliedOptions is not null,"preset "+i+" acknowledged");
        var move=await client.Choose(win,CancellationToken.None);var verdict=Position.FromMoves(win).Examine(move);
        Check(verdict.Legal,"preset "+i+" returns legal move");
        if(options["ImmediateWin"]=="True")Check(verdict.Wins,"immediate win enabled for "+i);
        if(options["ImmediateDefense"]=="True")Check(await client.Choose(defend,CancellationToken.None)==new RMove(4,0),"immediate defense enabled for "+i);
        if(options["DoubleThreat"]=="True"){var chosen=await client.Choose(threat,CancellationToken.None);Check(chosen==new RMove(6,7)||chosen==new RMove(10,7),"double threat enabled for "+i);}
        if(options["PreemptiveDefense"]=="True"){var chosen=await client.Choose(prevent,CancellationToken.None);Check(chosen==new RMove(5,6)||chosen==new RMove(9,6),"preemptive defense enabled for "+i);}
    }
    bool rejected=false;
    await using(var bad=new EngineClient(new("invalid",engine,Options:new Dictionary<string,string>{{"NotAnOption","true"}}),_=>{}))
    {try{await bad.Initialize(CancellationToken.None);}catch(IOException){rejected=true;}}
    Check(rejected,"unknown options are rejected");
    var identity=LeagueMatches.Identify(new("probe","probe",engine));
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report))!);
    File.WriteAllText(report,JsonSerializer.Serialize(new{validated=true,binaryHash=identity.BinaryHash,checks="9 presets, legal moves, forced win, forced defense, double threat, preemptive defense, invalid option",at=DateTimeOffset.Now},SwitchingSlots.Json));
    return;
}
if(args.Length!=1)throw new ArgumentException("Expected engine .dll");
string enginePath=Path.GetFullPath(args[0]);string root=Path.GetFullPath("artifacts/league-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
string data=Path.Combine(root,"data"),archive=Path.Combine(root,"records");
CandidateInbox.Register(data,enginePath,"check");
var registrations=CandidateInbox.Read(data);
Check(registrations.Length==9 && registrations.Select(p=>p.Executable).Distinct().Count()==1,"nine entries share one engine");
Check(registrations.Select(LeagueMatches.Identify).Select(p=>p.Id).Distinct().Count()==9,"option sets have different identities");
var alias=registrations[4] with{Id="alias",Name="alias",Options=null};
Check(LeagueMatches.Identify(alias).Id==LeagueMatches.Identify(registrations[4]).Id,"implicit defaults deduplicate with explicit defaults");
CandidateInbox.Register(data,enginePath,"updated");Check(CandidateInbox.Read(data).Length==9,"registration is idempotent");
var now=DateTimeOffset.UtcNow;
using(var league=new LeagueMatches(archive,data,()=>CandidateInbox.Read(data).Take(3).ToArray(),TimeSpan.FromSeconds(1),TimeSpan.Zero,()=>now))
{
    for(int game=0;game<2;game++)
    {
        league.Tick();var deadline=DateTime.UtcNow.AddMinutes(6);
        while(league.CompletedRounds<game+1 && league.Error is null && DateTime.UtcNow<deadline){league.Tick();await Task.Delay(10);}
        Check(league.Error is null&&league.CompletedRounds==game+1,"direct league game "+(game+1)+" completed");
        now=league.NextDue.AddSeconds(1);
    }
    league.Tick();
    Check(league.Standings.Count(s=>s.Games>0)==2,"scoreboard credits the two versions, not all entries");
}
var files=Directory.GetFiles(archive,"league-game.json",SearchOption.AllDirectories).OrderBy(p=>p).Take(2).ToArray();
var first=JsonNode.Parse(File.ReadAllText(files[0]))!;var second=JsonNode.Parse(File.ReadAllText(files[1]))!;
Check(first["black"]!["id"]!.GetValue<string>()==second["white"]!["id"]!.GetValue<string>()&&first["white"]!["id"]!.GetValue<string>()==second["black"]!["id"]!.GetValue<string>(),"pair swaps colours");
foreach(var file in files)
{
    var record=JsonNode.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(file)!,"record.json")))!;
    Check(record["players"]!["black"]!["engineSwitch"] is null&&record["players"]!["white"]!["engineSwitch"] is null,"no switching wrapper used");
    Check(record["players"]!["black"]!["processId"]!.GetValue<int>()!=record["players"]!["white"]!["processId"]!.GetValue<int>(),"separate seat processes");
    var moves=record["moves"]!.Deserialize<RMove[]>(SwitchingSlots.Json)!;
    Check(Position.FromMoves(moves).Result==record["result"]!.GetValue<string>(),"legal record replay");
    Check(record["players"]!["black"]!["appliedOptions"] is not null,"effective options persisted");
}
Console.WriteLine("LEAGUE_CHECKS_OK "+root);
