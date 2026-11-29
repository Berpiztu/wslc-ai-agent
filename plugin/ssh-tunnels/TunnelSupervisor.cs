namespace Berpiztu.SshTunnels;

/// <summary>
/// Every tunnel switched on, kept up while the plugin is loaded: started with
/// it, stopped when it is switched off or unloaded, and each change of the page
/// applied at once, a changed tunnel started again with what was changed.
/// </summary>
public sealed class TunnelSupervisor(TunnelStore store, TunnelEvents events, OwnProcesses own) : IHostedService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, TunnelRunner> _running = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What an earlier run left running ended first (OwnProcesses), then every tunnel switched on started.</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        own.EndLeftOver();
        return ApplyAsync();
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            foreach (var runner in _running.Values)
            {
                await runner.DisposeAsync();
            }

            _running.Clear();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>What runs made what the store says: a tunnel switched on and not running started, one switched off, removed or changed stopped (and a changed one started again).</summary>
    public async Task ApplyAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var wanted = store.All().Where(tunnel => tunnel.Enabled && tunnel.Invalid() is null).ToDictionary(tunnel => tunnel.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, runner) in _running.ToList())
            {
                if (!wanted.TryGetValue(name, out var tunnel) || tunnel != runner.Tunnel)
                {
                    await runner.DisposeAsync();
                    _running.Remove(name);
                }
            }

            foreach (var tunnel in wanted.Values.Where(tunnel => !_running.ContainsKey(tunnel.Name)))
            {
                _running[tunnel.Name] = new TunnelRunner(tunnel, events, own);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The tunnel's ssh ended and started again now: its next start not waited for.</summary>
    public async Task<bool> RestartAsync(string name)
    {
        await _gate.WaitAsync();
        try
        {
            if (!_running.Remove(name, out var runner))
            {
                return false;
            }

            await runner.DisposeAsync();
            _running[runner.Tunnel.Name] = new TunnelRunner(runner.Tunnel, events, own);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Every tunnel, as written and as it runs now, with its counts.</summary>
    public IReadOnlyList<TunnelStatus> Status()
    {
        _gate.Wait();
        try
        {
            return [.. store.All().Select(tunnel =>
            {
                _running.TryGetValue(tunnel.Name, out var runner);
                var state = runner is null ? (tunnel.Enabled ? "invalid" : "off") : runner.State;
                return new TunnelStatus(tunnel, state, runner?.StateSince, runner?.NextStart, runner?.ProcessId, tunnel.Invalid(), events.Counts(tunnel.Name));
            })];
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>A tunnel on the page: as written, its state (<c>off</c>, <c>connecting</c>, <c>up</c>, <c>waiting</c>, <c>invalid</c>) and since when, its next start, its ssh's process, why it cannot run, and its counts.</summary>
public sealed record TunnelStatus(Tunnel Tunnel, string State, DateTimeOffset? Since, DateTimeOffset? NextStart, int? ProcessId, string? Invalid, TunnelCounts Counts);
