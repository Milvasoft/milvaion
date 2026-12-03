using System.Collections.Concurrent;
using System.Diagnostics;

namespace Milvaion.ChaosTests.Infrastructure;

/// <summary>
/// A .NET process the suite starts, watches and kills. Its output is kept in memory and in a log file, so a failing test
/// can be read afterwards.
/// </summary>
public sealed class ManagedProcess : IDisposable
{
    private readonly Process _process;
    private readonly ConcurrentQueue<string> _lines = new();
    private readonly StreamWriter _log;
    private readonly Lock _logLock = new();

    public string Name { get; }

    public int Id => _process.Id;

    public bool HasExited
    {
        get
        {
            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }

    public IReadOnlyCollection<string> Lines => _lines;

    public string LogPath { get; }

    private ManagedProcess(string name, Process process, string logPath)
    {
        Name = name;
        _process = process;
        LogPath = logPath;
        _log = new StreamWriter(new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
    }

    /// <summary>
    /// Starts <c>dotnet &lt;dll&gt;</c> in the dll's folder with the given environment.
    /// </summary>
    public static ManagedProcess Start(string name, string dllPath, IReadOnlyDictionary<string, string> environment, string logDirectory)
    {
        var info = new ProcessStartInfo("dotnet", $"\"{dllPath}\"")
        {
            WorkingDirectory = Path.GetDirectoryName(dllPath)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        // A clean slate: nothing of the test runner's own settings leaks into the process.
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("MilvaionConfig__", StringComparison.OrdinalIgnoreCase)
                                                          || k.StartsWith("Worker__", StringComparison.OrdinalIgnoreCase)
                                                          || k.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase)).ToList())
            info.Environment.Remove(key);

        info.Environment["DOTNET_NOLOGO"] = "1";

        foreach (var (key, value) in environment)
            info.Environment[key] = value;

        Directory.CreateDirectory(logDirectory);

        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        var managed = new ManagedProcess(name, process, Path.Combine(logDirectory, $"{name}-{DateTime.UtcNow:HHmmss}-{Guid.NewGuid().ToString("N")[..8]}.log"));

        process.OutputDataReceived += (_, e) => managed.Append(e.Data);
        process.ErrorDataReceived += (_, e) => managed.Append(e.Data);

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        return managed;
    }

    private void Append(string line)
    {
        if (line == null)
            return;

        _lines.Enqueue(line);

        lock (_logLock)
            _log.WriteLine(line);
    }

    /// <summary>
    /// Waits for an output line that matches. Fails early when the process exits.
    /// </summary>
    public async Task<string> WaitForLineAsync(Func<string, bool> match, TimeSpan timeout, string what)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            var found = _lines.FirstOrDefault(match);

            if (found != null)
                return found;

            if (HasExited)
                throw new InvalidOperationException($"{Name} exited before {what}. Last output:{Environment.NewLine}{Tail(40)}");

            await Task.Delay(100);
        }

        throw new TimeoutException($"{Name}: timed out after {timeout.TotalSeconds:F0}s waiting for {what}. Last output:{Environment.NewLine}{Tail(40)}");
    }

    public string Tail(int count) => string.Join(Environment.NewLine, _lines.TakeLast(count));

    /// <summary>
    /// Hard kill, like SIGKILL or a pulled plug: no shutdown hooks, no acks, nothing flushed.
    /// </summary>
    public void Kill()
    {
        if (HasExited)
            return;

        try
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(10_000);
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
    }

    /// <summary>
    /// Freezes the process, like a machine that stops answering: nothing it holds is released and it reaches nobody.
    /// </summary>
    public void Suspend() => Signal(suspend: true);

    /// <summary>
    /// Lets a frozen process run on.
    /// </summary>
    public void Resume() => Signal(suspend: false);

    private void Signal(bool suspend)
    {
        if (OperatingSystem.IsWindows())
        {
            var status = suspend ? NtSuspendProcess(_process.Handle) : NtResumeProcess(_process.Handle);

            if (status != 0)
                throw new InvalidOperationException($"Could not {(suspend ? "suspend" : "resume")} process {Id}: NTSTATUS 0x{status:X8}.");

            return;
        }

        using var kill = Process.Start("kill", [suspend ? "-STOP" : "-CONT", Id.ToString(System.Globalization.CultureInfo.InvariantCulture)]);

        kill.WaitForExit(10_000);

        if (kill.ExitCode != 0)
            throw new InvalidOperationException($"Could not {(suspend ? "stop" : "continue")} process {Id}.");
    }

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr processHandle);

    public void Dispose()
    {
        Kill();
        _process.Dispose();

        lock (_logLock)
            _log.Dispose();
    }
}
