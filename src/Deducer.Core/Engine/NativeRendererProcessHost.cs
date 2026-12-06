using System.Diagnostics;
using System.Text;

namespace Deducer.Core.Engine;

public sealed record ProcessRunResult(
    int ExitCode,
    double DurationSeconds,
    long PeakWorkingSetBytes,
    string Stdout,
    string Stderr,
    bool TimedOut);

/// <summary>
/// Supervises isolated out-of-process native renderer execution (e.g. Blender 5.3, UE 5.4, Unity)
/// so renderer crashes, GPU context resets, or memory spikes never destabilize the main DEDUCER host.
/// </summary>
public sealed class NativeRendererProcessHost(string backendId) : IDisposable
{
    private readonly object _gate = new();
    private Process? _active;
    private int _completedRenders;
    private int _crashedRenders;
    private double _lastDuration;
    private long _lastWorkingSet;
    private string? _lastError;

    public RenderProcessMetrics GetMetrics()
    {
        lock (_gate)
        {
            var running = _active is { HasExited: false };
            int? pid = null;
            long? ws = _lastWorkingSet > 0 ? _lastWorkingSet : null;
            if (running && _active != null)
            {
                try
                {
                    pid = _active.Id;
                    _active.Refresh();
                    ws = _active.WorkingSet64;
                }
                catch { /* process exited concurrently */ }
            }
            return new RenderProcessMetrics(backendId, running, pid, ws, _lastDuration, _completedRenders, _crashedRenders, _lastError);
        }
    }

    public async Task<ProcessRunResult> RunAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan timeout,
        CancellationToken ct = default)
    {
        if (!File.Exists(executablePath))
            throw new FileNotFoundException($"Native renderer executable not found: {executablePath}");

        var psi = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Directory.Exists(workingDirectory) ? workingDirectory : Path.GetDirectoryName(executablePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);

        var sw = Stopwatch.StartNew();
        using var proc = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        long peakWs = 0;
        var timedOut = false;

        proc.OutputDataReceived += (_, e) => { if (e.Data != null) lock (stdout) stdout.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data); };

        lock (_gate)
        {
            _active = proc;
            _lastError = null;
        }

        try
        {
            if (!proc.Start())
                throw new InvalidOperationException($"Failed to start {executablePath}");

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeout);

            while (!proc.HasExited)
            {
                try
                {
                    proc.Refresh();
                    peakWs = Math.Max(peakWs, proc.WorkingSet64);
                }
                catch { }
                try
                {
                    await Task.Delay(150, linked.Token);
                }
                catch (OperationCanceledException)
                {
                    if (!ct.IsCancellationRequested) timedOut = true;
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    break;
                }
            }

            await proc.WaitForExitAsync(CancellationToken.None);
            sw.Stop();

            var exitCode = proc.ExitCode;
            var outText = stdout.ToString();
            var errText = stderr.ToString();

            lock (_gate)
            {
                _lastDuration = sw.Elapsed.TotalSeconds;
                _lastWorkingSet = peakWs;
                if (exitCode == 0 && !timedOut)
                    _completedRenders++;
                else
                {
                    _crashedRenders++;
                    _lastError = timedOut
                        ? $"Renderer timed out after {timeout.TotalSeconds:F0}s"
                        : $"ExitCode {exitCode}: {errText.Trim().Split('\n').LastOrDefault()}";
                }
            }

            return new ProcessRunResult(exitCode, sw.Elapsed.TotalSeconds, peakWs, outText, errText, timedOut);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_active, proc))
                    _active = null;
            }
        }
    }

    public Task ShutdownAsync()
    {
        lock (_gate)
        {
            if (_active is { HasExited: false })
            {
                try { _active.Kill(entireProcessTree: true); } catch { }
            }
        }
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _ = ShutdownAsync();
    }
}
