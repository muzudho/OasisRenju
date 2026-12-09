using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;

public sealed record LeagueRegistration(string Id,string Name,string Executable,string Arguments="",string? WorkingDirectory=null,IReadOnlyDictionary<string,string>? Options=null);
public sealed record LeagueScore(string Id,string Name,string Version,int Games,int Wins,int Draws,int Losses,double Points,bool Active);
internal sealed record LeaguePlayer(string Id,string EntryId,string Name,string Version,string BinaryHash,EngineSpec Engine);

/// <summary>Direct-entry round robin. The worker owns match state; records preserve each immutable version.</summary>
internal sealed class LeagueMatches : IDisposable
{
    private sealed record State(int Round,DateTimeOffset NextDue,string? ActiveRecord);
    private readonly string archive,dataRoot;
    private readonly Func<DateTimeOffset> clock;
    private readonly Func<LeagueRegistration[]> registrations;
    private readonly TimeSpan interval,jitter;
    private readonly Random random=new();
    private readonly FileStream lease;
    private readonly FileStream? registrationLease;
    private State state;
    private DateTimeOffset nextRefresh;
    private int evaluatedRound=-1;
    private bool waitingForParticipants;
    private string? lastRoster;
    private int scoredRound=-1;
    public LocalMatch? Match {get;private set;}
    public string? Error {get;private set;}
    public string Status {get;private set;}="参加エントリーを確認しています";
    public LeagueScore[] Standings {get;private set;}=[];
    public int CompletedRounds=>state.Round;
    public DateTimeOffset NextDue=>state.NextDue;
    public LeagueMatches(string archive,string dataRoot,Func<LeagueRegistration[]> registrations,TimeSpan interval,TimeSpan jitter,Func<DateTimeOffset>? clock=null)
    {
        this.archive=Path.GetFullPath(archive);this.dataRoot=Path.GetFullPath(dataRoot);this.registrations=registrations;
        this.interval=interval;this.jitter=jitter;this.clock=clock??(()=>DateTimeOffset.UtcNow);
        if(interval<=jitter || jitter<TimeSpan.Zero)throw new ArgumentException("Interval must exceed jitter");
        Directory.CreateDirectory(this.archive);
        lease=new(Path.Combine(this.archive,"continuous.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        try
        {
            string control=Path.Combine(this.dataRoot,"RenjuLeague");Directory.CreateDirectory(control);
            registrationLease=new(Path.Combine(control,"league-running.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            string path=Path.Combine(this.archive,"league-state.json");
            state=File.Exists(path)?JsonSerializer.Deserialize<State>(File.ReadAllText(path),SwitchingSlots.Json)!:new(0,this.clock(),null);
            if(state.ActiveRecord is { } prior)
            {
                string file=Path.Combine(prior,"record.json");
                if(File.Exists(file)){var record=JsonNode.Parse(File.ReadAllText(file))!;if(record["result"]?.GetValue<string>()=="running"){record["result"]="interrupted";SwitchingSlots.Atomic(file,record);}}
                state=state with{Round=state.Round+1,ActiveRecord=null,NextDue=state.NextDue>this.clock()?state.NextDue:Schedule()};
            }
            Save();
        }
        catch{registrationLease?.Dispose();lease.Dispose();throw;}
    }
    private DateTimeOffset Schedule()=>clock()+interval+TimeSpan.FromTicks((long)((random.NextDouble()*2-1)*jitter.Ticks));
    private void Save()=>SwitchingSlots.Atomic(Path.Combine(archive,"league-state.json"),state);
    internal static LeaguePlayer Identify(LeagueRegistration entry)
    {
        string path=Path.GetFullPath(entry.Executable),binary=Path.ChangeExtension(path,".dll");if(!File.Exists(binary))binary=path;
        using var file=File.OpenRead(binary);string hash=Convert.ToHexString(SHA256.HashData(file));
        var effective=Path.GetFileNameWithoutExtension(path).Equals("KifuwarabeRenjuSilicone",StringComparison.OrdinalIgnoreCase)?CandidateInbox.Preset(5):new Dictionary<string,string>();
        foreach(var p in entry.Options??new Dictionary<string,string>())effective[p.Key]=p.Value is "1"?"True":p.Value is "0"?"False":bool.TryParse(p.Value,out var b)?b.ToString():p.Value;
        string settings=JsonSerializer.Serialize(new{hash,entry.Arguments,options=effective.OrderBy(p=>p.Key).ToArray()},SwitchingSlots.Json);
        string id=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(settings)));
        string version=System.Diagnostics.FileVersionInfo.GetVersionInfo(binary).ProductVersion??hash[..12];
        return new(id,entry.Id,entry.Name,version,hash,new(entry.Name,path,entry.Arguments,entry.WorkingDirectory,entry.Options));
    }
    private (LeaguePlayer,LeaguePlayer)? Choose(LeaguePlayer[] players)
    {
        var rows=new Dictionary<string,(string Name,string Version,int Games,int Wins,int Draws,int Losses,double Points)>();
        var meetings=new Dictionary<(string,string),int>();
        foreach(var p in players)rows[p.Id]=(p.Name,p.Version,0,0,0,0,0);
        foreach(string file in Directory.EnumerateFiles(archive,"league-game.json",SearchOption.AllDirectories))
        {
            string recordPath=Path.Combine(Path.GetDirectoryName(file)!,"record.json");if(!File.Exists(recordPath))continue;
            var record=JsonNode.Parse(File.ReadAllText(recordPath))!;string? result=record["result"]?.GetValue<string>();
            if(result is not("black-win" or "white-win" or "draw"))continue;
            var meta=JsonNode.Parse(File.ReadAllText(file))!;
            string black=meta["black"]!["id"]!.GetValue<string>(),white=meta["white"]!["id"]!.GetValue<string>();
            if(black==white)continue;
            meetings[(black,white)]=meetings.GetValueOrDefault((black,white))+1;
            void Add(string side,string id,bool isBlack)
            {
                var p=meta[side]!;(string Name,string Version,int Games,int Wins,int Draws,int Losses,double Points) s=rows.GetValueOrDefault(id,(p["name"]!.GetValue<string>(),p["version"]!.GetValue<string>(),0,0,0,0,0d));
                s.Games++;if(result=="draw"){s.Draws++;s.Points+=.5;}else if(result==(isBlack?"black-win":"white-win")){s.Wins++;s.Points++;}else s.Losses++;
                rows[id]=s;
            }
            Add("black",black,true);Add("white",white,false);
        }
        Standings=rows.Select(p=>new LeagueScore(p.Key,p.Value.Name,p.Value.Version,p.Value.Games,p.Value.Wins,p.Value.Draws,p.Value.Losses,p.Value.Points,players.Any(e=>e.Id==p.Key)))
            .OrderByDescending(s=>s.Games==0?0:s.Points/s.Games).ThenByDescending(s=>s.Points).ThenBy(s=>s.Name).ToArray();
        SwitchingSlots.Atomic(Path.Combine(archive,"league-table.json"),new{schemaVersion=1,updatedAt=clock(),standings=Standings});
        EvaluateChampion(players,evaluatedRound!=state.Round);evaluatedRound=state.Round;
        if(players.Length<2)return null;
        // Least-played directed pair first: black/white balance, and new versions catch up automatically.
        return (from i in Enumerable.Range(0,players.Length) from j in Enumerable.Range(i+1,players.Length-i-1)
            from reverse in new[]{false,true} select reverse?(b:players[j],w:players[i]):(b:players[i],w:players[j]))
            .OrderBy(p=>meetings.GetValueOrDefault((p.b.Id,p.w.Id))).Select(p=>((LeaguePlayer,LeaguePlayer)?)(p.b,p.w)).First();
    }
    private void EvaluateChampion(LeaguePlayer[] players,bool evaluateEvidence)
    {
        if(players.Length==0)return;
        string path=Path.Combine(archive,"league-champion.json");
        var prior=File.Exists(path)?JsonNode.Parse(File.ReadAllText(path)):null;
        var baseline=players.FirstOrDefault(p=>p.Id==prior?["id"]?.GetValue<string>())
            ??players.FirstOrDefault(p=>p.EntryId==prior?["entryId"]?.GetValue<string>())??players[0];
        if(prior?["id"]?.GetValue<string>()!=baseline.Id)SwitchingSlots.Atomic(path,new{id=baseline.Id,entryId=baseline.EntryId,name=baseline.Name,version=baseline.Version,updatedAt=clock()});
        if(!evaluateEvidence)return;
        string policyPath=Path.Combine(archive,"league-promotion-policy.json");if(!File.Exists(policyPath))SwitchingSlots.Atomic(policyPath,new PromotionPolicy());
        var policy=JsonSerializer.Deserialize<PromotionPolicy>(File.ReadAllText(policyPath),SwitchingSlots.Json)!;
        if(policy.MinimumGames<1||policy.MinimumGamesPerColour<1||policy.MinimumScore<=.5||policy.MinimumScore>1)throw new FormatException("Invalid league promotion policy");
        if(!policy.Enabled)return;
        var scores=new Dictionary<string,(List<double> Black,List<double> White,List<string> Records)>();
        foreach(string file in Directory.EnumerateFiles(archive,"league-game.json",SearchOption.AllDirectories))
        {
            var meta=JsonNode.Parse(File.ReadAllText(file))!;string b=meta["black"]!["id"]!.GetValue<string>(),w=meta["white"]!["id"]!.GetValue<string>();
            if(b!=baseline.Id&&w!=baseline.Id)continue;
            string candidate=b==baseline.Id?w:b;if(candidate==baseline.Id||!players.Any(p=>p.Id==candidate))continue;
            string record=Path.Combine(Path.GetDirectoryName(file)!,"record.json");if(!File.Exists(record))continue;
            string? result=JsonNode.Parse(File.ReadAllText(record))!["result"]?.GetValue<string>();if(result is not("black-win" or "white-win" or "draw"))continue;
            if(!scores.TryGetValue(candidate,out var row))row=([],[],[]);
            bool black=b==candidate;double point=result=="draw"?.5:result==(black?"black-win":"white-win")?1:0;
            (black?row.Black:row.White).Add(point);row.Records.Add(record);scores[candidate]=row;
        }
        var qualified=scores.Select(p=>new{Id=p.Key,Games=Math.Min(p.Value.Black.Count,p.Value.White.Count)*2,
            Score=(p.Value.Black.Take(Math.Min(p.Value.Black.Count,p.Value.White.Count)).Sum()+p.Value.White.Take(Math.Min(p.Value.Black.Count,p.Value.White.Count)).Sum())/Math.Max(1,Math.Min(p.Value.Black.Count,p.Value.White.Count)*2),p.Value.Records})
            .Where(p=>p.Games>=policy.MinimumGames&&p.Games/2>=policy.MinimumGamesPerColour&&p.Score>=policy.MinimumScore).OrderByDescending(p=>p.Score).FirstOrDefault();
        if(qualified is null)return;
        var winner=players.First(p=>p.Id==qualified.Id);
        SwitchingSlots.Atomic(path,new{id=winner.Id,entryId=winner.EntryId,name=winner.Name,version=winner.Version,updatedAt=clock(),previous=baseline.Id,evidence=qualified,policy});
    }
    public void Tick()
    {
        if(Error is not null)return;
        try
        {
            Match?.Tick();
            if(Match is {Result:not null,EnginesStopped:true} ended && state.ActiveRecord is not null)
            {
                ArticleCandidates.Pick(ended.RecordDirectory,archive);
                if(ended.Result=="error" || ended.Result!.Contains("engine-illegal"))Error=ended.Notice;
                state=state with{Round=state.Round+1,ActiveRecord=null,NextDue=state.NextDue<=clock()?Schedule():state.NextDue};Save();nextRefresh=default;
            }
            if(Error is not null || state.ActiveRecord is not null || (clock()<nextRefresh&&(waitingForParticipants||clock()<state.NextDue)))return;
            CandidateInbox.AcceptReady(dataRoot,Path.Combine(dataRoot,"RenjuLeague","Candidates"));
            var players=registrations().Select(Identify).DistinctBy(p=>p.Id).ToArray();
            string roster=string.Join("|",players.Select(p=>p.Id+":"+p.Name));
            if(roster==lastRoster&&scoredRound==state.Round&&(clock()<state.NextDue||players.Length<2))
            {nextRefresh=clock()+TimeSpan.FromSeconds(5);return;}
            var pair=Choose(players);waitingForParticipants=pair is null;nextRefresh=clock()+TimeSpan.FromSeconds(5);
            lastRoster=roster;scoredRound=state.Round;
            Status=players.Length<2?$"参加設定 {players.Length} 種類：異なる設定のエントリーを待っています":$"リーグ {players.Length} 設定 / 次局 {state.NextDue.ToLocalTime():MM/dd HH:mm:ss}";
            if(pair is null || clock()<state.NextDue)return;
            var (black,white)=pair.Value;string directory=Path.Combine(archive,$"league-{state.Round+1:000000}-{Guid.NewGuid():N}");
            SwitchingSlots.Atomic(Path.Combine(directory,"league-game.json"),new{schemaVersion=1,black=new{black.Id,black.EntryId,black.Name,black.Version,black.BinaryHash},white=new{white.Id,white.EntryId,white.Name,white.Version,white.BinaryHash}});
            Match?.Dispose();Match=new(black.Engine,white.Engine,directory,moveDelayMilliseconds:100);
            state=state with{ActiveRecord=directory,NextDue=Schedule()};Save();
        }
        catch(Exception e)when(e is not OutOfMemoryException){Error=e.Message;Match?.Abort();}
    }
    public void Dispose()
    {
        try{if(Match is {Result:null})Match.Abort();Match?.Dispose();if(state.ActiveRecord is not null){state=state with{Round=state.Round+1,ActiveRecord=null};Save();}}finally{registrationLease?.Dispose();lease.Dispose();}
    }
}
