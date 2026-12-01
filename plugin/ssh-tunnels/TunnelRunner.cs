using System.Diagnostics;

namespace Berpiztu.SshTunnels;

/// <summary>
/// One tunnel kept up: its <c>ssh</c> started, and started again a few seconds
/// after it ends, whatever ended it (a new IP, a line that dropped, the VPS
/// restarted, the port still held by a dead session), as <c>autossh</c> does.
/// It is up once the VPS has taken the forward (<c>remote forward success</c>,
/// in ssh's <c>-v</c> output); each end is said with what ssh wrote last. A
/// tunnel that keeps failing waits longer each time, up to a minute.
/// </summary>
internal sealed partial class TunnelRunner : IAsyncDisposable
{
    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);

    /// <summary>Up this long, a tunnel's end is a drop, and the next start waits the least again.</summary>
    private static readonly TimeSpan Steady = TimeSpan.FromMinutes(1);

    private readonly TunnelEvents _events;
    private readonly OwnProcesses _own;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private Process? _ssh;

    public TunnelRunner(Tunnel tunnel, TunnelEvents events, OwnProcesses own)
    {
        Tunnel = tunnel;
        _events = events;
        _own = own;
        _loop = Task.Run(LoopAsync);
    }

    public Tunnel Tunnel { get; }

    /// <summary><c>connecting</c>, <c>up</c> or <c>waiting</c> (before the next start).</summary>
    public string State { get; private set; } = "connecting";

    public DateTimeOffset StateSince { get; private set; } = DateTimeOffset.Now;

    public int? ProcessId => _ssh is { HasExited: false } running ? running.Id : null;

    /// <summary>When the next start is, while it waits.</summary>
    public DateTimeOffset? NextStart { get; private set; }

    private async Task LoopAsync()
    {
        var wait = FirstWait;
        while (!_stop.IsCancellationRequested)
        {
            var (wasUp, ran) = await RunOnceAsync();
            if (_stop.IsCancellationRequested)
            {
                break;
            }

            wait = wasUp && ran >= Steady ? FirstWait : TimeSpan.FromTicks(Math.Min(wait.Ticks * 2, LongestWait.Ticks));
            Set("waiting");
            NextStart = DateTimeOffset.Now + wait;
            try
            {
                await Task.Delay(wait, _stop.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            NextStart = null;
        }
    }

    /// <summary>One ssh, from its start to its end: whether it was up, and how long it ran.</summary>
    private async Task<(bool WasUp, TimeSpan Ran)> RunOnceAsync()
    {
        Set("connecting");
        var started = Stopwatch.StartNew();
        var said = new Queue<string>();
        var wasUp = false;
        try
        {
            _ssh = Process.Start(Start(Tunnel)) ?? throw new InvalidOperationException("ssh did not start.");
            _own.Add(_ssh);
            _events.Add(new TunnelEvent(DateTimeOffset.Now, Tunnel.Name, TunnelEvent.Start));
            string? line;
            while ((line = await _ssh.StandardError.ReadLineAsync(_stop.Token)) is not null)
            {
                if (!wasUp && line.Contains("remote forward success", StringComparison.Ordinal))
                {
                    wasUp = true;
                    Set("up");
                    _events.Add(new TunnelEvent(DateTimeOffset.Now, Tunnel.Name, TunnelEvent.Up));
                }

                if (!line.StartsWith("debug", StringComparison.Ordinal))
                {
                    said.Enqueue(line.Trim());
                    while (said.Count > 5)
                    {
                        said.Dequeue();
                    }
                }
            }

            await _ssh.WaitForExitAsync(_stop.Token);
            _events.Add(new TunnelEvent(DateTimeOffset.Now, Tunnel.Name, wasUp ? TunnelEvent.Dropped : TunnelEvent.Failed,
                Reason(said), _ssh.ExitCode, Math.Round(started.Elapsed.TotalSeconds, 1)));
        }
        catch (OperationCanceledException)
        {
            // Stopped: its ssh is ended here, before it is let go, so none is left running.
            End(_ssh);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _events.Add(new TunnelEvent(DateTimeOffset.Now, Tunnel.Name, TunnelEvent.Failed, $"ssh could not be started: {error.Message}", null, 0));
        }
        finally
        {
            if (_ssh is not null)
            {
                _own.Remove(_ssh.Id);
            }

            _ssh?.Dispose();
            _ssh = null;
        }

        return (wasUp, started.Elapsed);
    }

    /// <summary>What ssh wrote last that is not its debug: why it ended, in its own words.</summary>
    private static string Reason(IEnumerable<string> said) =>
        said.Where(line => line.Length > 0).LastOrDefault(line => Telling().IsMatch(line)) ?? said.LastOrDefault(line => line.Length > 0) ?? "ssh said nothing";

    [GeneratedRegex(@"(?i)error|fail|denied|refused|timed out|timeout|reset|closed|not responding|unreachable|could not|no route|verification")]
    private static partial Regex Telling();

    /// <summary>
    /// ssh with no shell between: each value is one argument. <c>BatchMode</c>, so
    /// it never waits on a prompt; <c>ExitOnForwardFailure</c>, so a port the VPS
    /// could not take ends it; the keep-alives, so a dead line ends it in a
    /// minute and a half; <c>-v</c>, for the line that says it is up. A tunnel
    /// with a key enters with that key alone (<c>-i</c>, <c>IdentitiesOnly</c>).
    /// </summary>
    private static ProcessStartInfo Start(Tunnel tunnel)
    {
        var start = new ProcessStartInfo(Ssh())
        {
            RedirectStandardError = true,
            RedirectStandardOutput = false,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var key = tunnel.KeyFile() is { } file ? new[] { "-i", file, "-o", "IdentitiesOnly=yes" } : [];
        foreach (var argument in new[]
        {
            "-v", "-N", "-R", tunnel.Forward, "-p", tunnel.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-o", "BatchMode=yes", "-o", "ExitOnForwardFailure=yes", "-o", "ServerAliveInterval=30", "-o", "ServerAliveCountMax=3",
            "-o", "ConnectTimeout=15",
        }.Concat(key).Append(tunnel.Destination))
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    /// <summary>Windows' own OpenSSH, else the ssh on the PATH.</summary>
    private static string Ssh()
    {
        var windows = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", "ssh.exe");
        return File.Exists(windows) ? windows : "ssh";
    }

    /// <summary>This tunnel's own ssh ended, by its process; one that ended by itself meanwhile is left as it is.</summary>
    private static void End(Process? ssh)
    {
        try
        {
            if (ssh is { HasExited: false })
            {
                ssh.Kill(entireProcessTree: true);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
            // It ended by itself meanwhile.
        }
    }

    private void Set(string state)
    {
        State = state;
        StateSince = DateTimeOffset.Now;
    }

    /// <summary>The tunnel stopped: its ssh ended, by its own process id, and said so.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        End(_ssh);
        await _loop.ConfigureAwait(false);
        _events.Add(new TunnelEvent(DateTimeOffset.Now, Tunnel.Name, TunnelEvent.Stopped));
        _stop.Dispose();
    }
}
