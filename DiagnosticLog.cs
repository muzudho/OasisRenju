using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

/// <summary>Flushed JSON lines, bounded segments, and retention limited to this app's log files.</summary>
internal sealed class DiagnosticLog : IDisposable
{
    private readonly object sync = new();
    private readonly string directory, stem;
    private readonly long segmentBytes;
    private readonly int retainedFiles;
    private StreamWriter writer;
    private int segment;
    private bool disposed;
    public string Path { get; private set; } = "";
    public DiagnosticLog(string directory, long segmentBytes = 2 * 1024 * 1024, int retainedFiles = 40)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(segmentBytes, 256);
        ArgumentOutOfRangeException.ThrowIfLessThan(retainedFiles, 2);
        this.directory = System.IO.Path.GetFullPath(directory);
        this.segmentBytes = segmentBytes;
        this.retainedFiles = retainedFiles;
        stem = $"session-{DateTime.UtcNow:yyyyMMddTHHmmssfffZ}-{Environment.ProcessId}-{Guid.NewGuid():N}";
        Directory.CreateDirectory(this.directory);
        writer = OpenSegment();
    }
    private StreamWriter OpenSegment()
    {
        Path = System.IO.Path.Combine(directory, $"{stem}-{segment++:000}.jsonl");
        var result = new StreamWriter(new FileStream(Path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
        // Never delete other types of files; open logs from another running instance remain locked.
        foreach (string old in Directory.EnumerateFiles(directory, "session-*.jsonl").Where(p => p != Path).OrderByDescending(File.GetLastWriteTimeUtc).Skip(retainedFiles - 1))
            try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return result;
    }
    public void Write(string kind, object? details = null)
    {
        lock (sync)
        {
            if (disposed) return;
            if (writer.BaseStream.Length >= segmentBytes) { writer.Dispose(); writer = OpenSegment(); }
            writer.WriteLine(JsonSerializer.Serialize(new { time = DateTimeOffset.Now, monotonicMs = Environment.TickCount64, thread = Environment.CurrentManagedThreadId, kind, details }));
        }
    }
    public void Dispose() { lock (sync) { if (disposed) return; disposed = true; writer.Dispose(); } }
}

internal static class AppLog
{
    private static DiagnosticLog? sink;
    private static string? root;
    public static string? CurrentPath => sink?.Path;
    public static string? Root => root;
    public static void Start(string[] args, string? rootOverride = null)
    {
        foreach (string candidate in rootOverride is not null ? new[] { rootOverride } : new[]
        {
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OasisRenju"),
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "OasisRenju")
        })
        {
            try { sink = new(System.IO.Path.Combine(candidate, "Logs")); root = candidate; break; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Debug.WriteLine(e); }
        }
        Write("app.start", new
        {
            version = typeof(AppLog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            executable = Environment.ProcessPath, assembly = typeof(AppLog).Assembly.Location,
            assemblySha256 = AssemblyHash(),
            baseDirectory = AppContext.BaseDirectory, workingDirectory = Environment.CurrentDirectory,
            runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(), pid = Environment.ProcessId,
            // Record mode switches, never arbitrary argument values or private launch-request JSON.
            modes = args.Where(a => a.StartsWith("--", StringComparison.Ordinal)).Select(a => a.Split('=', 2)[0]).ToArray(),
            logPath = CurrentPath,
            graphicsEnvironment = new[] { "SDL_VIDEODRIVER", "SDL_VIDEO_GL_DRIVER", "SDL_OPENGL_LIBRARY", "MONOGAME_FORCE_GL_VERSION" }
                .ToDictionary(key => key, Environment.GetEnvironmentVariable)
        });
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Error("app.unhandled", e.ExceptionObject as Exception ?? new Exception("Non-Exception termination"));
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            // Capture before the framework or cleanup can replace the original initialization error.
            if (e.Exception.GetType().FullName == "Microsoft.Xna.Framework.Graphics.NoSuitableGraphicsDeviceException") Error("graphics.device.exception", e.Exception);
        };
    }
    private static string? AssemblyHash()
    {
        try { using var file = File.OpenRead(typeof(AppLog).Assembly.Location); return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
    public static void Write(string kind, object? details = null)
    {
        try { sink?.Write(kind, details); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException) { Debug.WriteLine(e); }
    }
    public static void Error(string kind, Exception error) => Write(kind, new { exception = error.ToString() });
    public static string? SaveLastError(Exception error)
    {
        if (root is null) return null;
        try
        {
            string path = System.IO.Path.Combine(root, "last-error.log");
            File.WriteAllText(path, $"{DateTimeOffset.Now:O}\nSession log: {CurrentPath}\n{error}"); return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
    public static void Stop(int exitCode)
    {
        Write("app.exit", new { exitCode });
        try { sink?.Dispose(); } catch (IOException) { }
        sink = null;
    }
}
