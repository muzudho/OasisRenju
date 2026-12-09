namespace OasisRenju.Connectors.Local.Gui;
using System.Diagnostics;

/// <summary>Optional SDK build feed. Only validated snapshots enter the inbox; the league deploys while idle.</summary>
internal sealed class CandidateSourceFeed : IDisposable
{
    private readonly Process? process;
    private readonly CancellationTokenSource cancel=new();
    private readonly Task? stdout,stderr;
    private readonly DiagnosticLog? log;
    internal int? ProcessId=>process?.Id;
    public CandidateSourceFeed(LocalConnectorSettings settings,string package)
    {
        if(string.IsNullOrWhiteSpace(settings.SourceRepository))return;
        string script=Path.Combine(package,"scripts/Publish-LeagueCandidate.ps1");
        if(!File.Exists(script)||!File.Exists(Path.Combine(settings.SourceRepository,"KifuwarabeRenjuSilicone.csproj")))throw new FileNotFoundException("候補ビルド用のスクリプトまたはエンジンのソースがありません。");
        log=new DiagnosticLog(Path.Combine(settings.OutputDirectory,"CandidateBuildLogs"));
        try
        {
            string pwsh=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"PowerShell/7/pwsh.exe");
            var start=new ProcessStartInfo(File.Exists(pwsh)?pwsh:"pwsh"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=package};
            foreach(string value in new[]{"-NoProfile","-File",script,"-SourceRepository",settings.SourceRepository,"-DataDirectory",settings.GameOasisDataDirectory,"-LeagueDirectory",settings.OutputDirectory,"-Watch","-ParentProcessId",Environment.ProcessId.ToString()})start.ArgumentList.Add(value);
            process=Process.Start(start)??throw new IOException("候補ビルド監視を起動できません。");
            log.Write("feed.started",new{pid=process.Id});
            async Task Drain(StreamReader reader,string kind)
            {try{while(await reader.ReadLineAsync(cancel.Token) is { } line)log.Write(kind,new{line});}catch(Exception e)when(e is IOException or OperationCanceledException or ObjectDisposedException){}}
            stdout=Drain(process.StandardOutput,"build.stdout");stderr=Drain(process.StandardError,"build.stderr");
        }
        catch{cancel.Dispose();log.Dispose();throw;}
    }
    public void Dispose()
    {
        if(process is not null)
        {
            try{if(!process.HasExited){process.Kill(true);process.WaitForExit();}}finally{cancel.Cancel();try{Task.WhenAll(stdout??Task.CompletedTask,stderr??Task.CompletedTask).GetAwaiter().GetResult();}finally{process.Dispose();}}
        }
        cancel.Dispose();log?.Dispose();
    }
}
