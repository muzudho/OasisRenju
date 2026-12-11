using System.Text.Json.Nodes;

/// <summary>One engine family, multiple option entries. Catalog edits retain unrelated registrations.</summary>
internal static class CandidateInbox
{
    internal const string EngineId="io.github.muzudho.kifuwarabe-renju-silicone";
    public static string DefaultDataRoot=>Environment.GetEnvironmentVariable("GAMEOASIS_DATA_DIRECTORY") is {Length:>0} root?Path.GetFullPath(root):Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"KifuwarabeGo2026");
    public static LeagueRegistration[] Read(string dataRoot)
    {
        string engineFile=Path.Combine(dataRoot,"GtpEngines/gtp-engine-list.json"),entryFile=Path.Combine(dataRoot,"Players/player-list.json");
        if(!File.Exists(engineFile)||!File.Exists(entryFile))return [];
        var document=JsonNode.Parse(File.ReadAllText(engineFile))!;
        var engines=(document["engines"]??document["gtpEngines"])!.AsArray().OfType<JsonObject>().ToDictionary(e=>e["id"]!.GetValue<string>());
        var entries=JsonNode.Parse(File.ReadAllText(entryFile))!["players"]!.AsArray();var result=new List<LeagueRegistration>();
        foreach(var entry in entries.OfType<JsonObject>())
        {
            if(entry["kind"]?.ToString() is not("computer" or "1") || !engines.TryGetValue(entry["engineProfileId"]?.GetValue<string>()??"",out var engine))continue;
            string catalogDirectory=Path.GetDirectoryName(Path.GetFullPath(engineFile))!;
            string executable=Path.GetFullPath(engine["executablePath"]!.GetValue<string>(),catalogDirectory);
            string? workingDirectory=engine["workingDirectory"]?.GetValue<string>();
            workingDirectory=string.IsNullOrWhiteSpace(workingDirectory)?Path.GetDirectoryName(executable):Path.GetFullPath(workingDirectory,catalogDirectory);
            if(!Path.GetFileNameWithoutExtension(executable).Contains("Renju",StringComparison.OrdinalIgnoreCase) && engine["verifiedEngineProtocols"]?["renju-json-v1"] is null)continue;
            var options=(entry["engineOptionOverrides"] as JsonObject)?.ToDictionary(p=>p.Key,p=>p.Value?.GetValue<string>()??"");
            result.Add(new(entry["id"]!.GetValue<string>(),entry["displayName"]!.GetValue<string>(),executable,engine["arguments"]?.GetValue<string>()??"",workingDirectory,options));
        }
        return result.ToArray();
    }
    public static Dictionary<string,string> Preset(int index)
    {
        // Controlled ablations of one implementation; no fabricated engine versions.
        bool[][] flags=[[false,false,false,false],[true,false,false,false],[true,true,false,false],[true,true,true,false],[true,true,true,true],[true,true,false,true],[true,false,true,false],[false,true,false,false],[false,true,true,true]];
        string[] names=["ImmediateWin","ImmediateDefense","DoubleThreat","PreemptiveDefense"];
        return names.Select((name,i)=>(name,value:flags[index-1][i].ToString())).ToDictionary(p=>p.name,p=>p.value);
    }
    public static void Register(string dataRoot,string executable,string label)
    {
        string enginePath=Path.Combine(dataRoot,"GtpEngines/gtp-engine-list.json"),entryPath=Path.Combine(dataRoot,"Players/player-list.json");
        string? beforeEngine=File.Exists(enginePath)?File.ReadAllText(enginePath):null,beforeEntry=File.Exists(entryPath)?File.ReadAllText(entryPath):null;
        var engineDoc=beforeEngine is null?new JsonObject{["engines"]=new JsonArray()}:JsonNode.Parse(beforeEngine)!.AsObject();
        var entryDoc=beforeEntry is null?new JsonObject{["players"]=new JsonArray()}:JsonNode.Parse(beforeEntry)!.AsObject();
        var engines=(engineDoc["engines"]??engineDoc["gtpEngines"])!.AsArray();
        var engine=engines.OfType<JsonObject>().FirstOrDefault(e=>e["id"]?.GetValue<string>()==EngineId);
        if(engine is null){engine=new JsonObject{["id"]=EngineId};engines.Add(engine);}
        engine["displayName"]="Kifuwarabe Renju Silicone / "+label;engine["executablePath"]=Path.GetFullPath(executable);engine["workingDirectory"]=Path.GetDirectoryName(Path.GetFullPath(executable));engine["arguments"]="";engine.Remove("verifiedEngineProtocols");
        var entries=entryDoc["players"]!.AsArray();
        string initialized=Path.Combine(dataRoot,"RenjuLeague/presets-initialized.json");bool createPresets=!File.Exists(initialized);
        for(int i=1;i<=9;i++)
        {
            string id="io.github.muzudho.renju-league-"+i.ToString("00");
            var row=entries.OfType<JsonObject>().FirstOrDefault(e=>e["id"]?.GetValue<string>()==id);
            string[] labels=["合法手のみ","即勝ち","即勝ち＋受け","両狙いまで","全機能","先受けあり","受け無効","受けのみ","即勝ち無効"];
            if(row is null&&createPresets){row=new JsonObject{["id"]=id,["displayName"]=$"Silicone {i} / {labels[i-1]}",["identifier"]=$"Silicone-{i}",["kind"]="computer",["engineProfileId"]=EngineId,["engineOptionOverrides"]=System.Text.Json.JsonSerializer.SerializeToNode(Preset(i)),["targetProfileIds"]=new JsonArray()};entries.Add(row);}
            // Existing entry option edits and names belong to the user and are preserved on engine updates.
        }
        if((File.Exists(enginePath)?File.ReadAllText(enginePath):null)!=beforeEngine || (File.Exists(entryPath)?File.ReadAllText(entryPath):null)!=beforeEntry)throw new IOException("登録が同時に変更されました。次の待機時に再試行します。");
        foreach(var pair in new[]{(enginePath,beforeEngine),(entryPath,beforeEntry)})if(pair.Item2 is not null&&!File.Exists(pair.Item1+".before-renju-league.bak"))File.WriteAllText(pair.Item1+".before-renju-league.bak",pair.Item2);
        SwitchingSlots.Atomic(enginePath,engineDoc);SwitchingSlots.Atomic(entryPath,entryDoc);
        if(createPresets)SwitchingSlots.Atomic(initialized,new{createdAt=DateTimeOffset.Now});
    }
    public static void AcceptReady(string dataRoot,string inbox)
    {
        if(!Directory.Exists(inbox))return;
        foreach(string file in Directory.EnumerateFiles(inbox,"candidate.ready.json",SearchOption.AllDirectories).OrderBy(File.GetLastWriteTimeUtc))
        {
            string receipt=Path.Combine(Path.GetDirectoryName(file)!,"accepted.json");if(File.Exists(receipt))continue;
            string rejected=Path.Combine(Path.GetDirectoryName(file)!,"rejected.json");if(File.Exists(rejected))continue;
            try
            {
            var candidate=JsonNode.Parse(File.ReadAllText(file))!;
            if(candidate["validated"]?.GetValue<bool>()!=true)continue;
            string executable=Path.GetFullPath(candidate["executable"]!.GetValue<string>(),Path.GetDirectoryName(file)!);
            var identity=LeagueMatches.Identify(new("candidate","candidate",executable));
            if(identity.BinaryHash!=candidate["binaryHash"]!.GetValue<string>().ToUpperInvariant())throw new InvalidDataException("候補の本体が検証後に変わりました。");
            Register(dataRoot,executable,candidate["label"]!.GetValue<string>());
            SwitchingSlots.Atomic(receipt,new{acceptedAt=DateTimeOffset.Now,identity.BinaryHash,executable});
            break;
            }
            catch(Exception e)when(e is InvalidDataException or System.Text.Json.JsonException or FormatException){SwitchingSlots.Atomic(rejected,new{error=e.Message,at=DateTimeOffset.Now});}
            catch(IOException e){SwitchingSlots.Atomic(Path.Combine(Path.GetDirectoryName(file)!,"retry.json"),new{error=e.Message,at=DateTimeOffset.Now});return;}
        }
    }
}
