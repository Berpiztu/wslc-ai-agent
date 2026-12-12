using WslcAgent.ApiClient.Contracts;
using WslcAgent.Mcp;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Notifications;

/// <summary>
/// A container that stopped without being asked to, heard from
/// <c>wslc events</c>. A stop someone asked for — from the application, the
/// MCP tools or a terminal, a restart or a recreate alike — is killed first.
/// Up to wslc 3.0.1 the CLI answered <c>kill</c>, then <c>stop</c> with the
/// exit code; from 3.0.2 it reports as Docker does: <c>kill</c>, <c>die</c>
/// with the exit code, then <c>stop</c>, and a container that ends on its own
/// only <c>die</c>. So a <c>die</c> or a <c>stop</c> with no <c>kill</c> of the
/// same container before it is one nobody asked for, said once whichever
/// comes. A session stopped takes its containers down without a word on the
/// stream, so those never reach here; the session's own notification says it.
/// A container under wslc's own restart policy (3.1 on) dies the same way
/// each time wslc restarts it, then starts: its end is said only when no
/// start follows and it is not restarting, so when it stayed down.
/// </summary>
public sealed class ContainerStops(Notifier notifier, ContainerNames names, IContainerService containers, TimeProvider time, ILogger<ContainerStops> logger)
{
    /// <summary>A stop asked for is killed first, and a kill that is not answered by its stop after ten seconds is killed again: a minute covers both.</summary>
    private static readonly TimeSpan Asked = TimeSpan.FromMinutes(1);

    /// <summary>How long a container under wslc's restart policy is given to start again before its end is said; a longer back-off is read from its state.</summary>
    private static readonly TimeSpan RestartWait = TimeSpan.FromSeconds(10);

    /// <summary>The containers whose unasked end waits for a start: a start heard completes the wait.</summary>
    private readonly Dictionary<string, TaskCompletionSource> _restarting = new(StringComparer.Ordinal);

    /// <summary>The containers killed: their end, when it comes, was asked for.</summary>
    private readonly Dictionary<string, DateTimeOffset> _killed = new(StringComparer.Ordinal);

    /// <summary>The containers whose <c>die</c> was told: the <c>stop</c> that may follow it is the same end.</summary>
    private readonly Dictionary<string, DateTimeOffset> _told = new(StringComparer.Ordinal);

    private readonly Lock _gate = new();

    /// <summary>One event, as the reader reads it: a kill is remembered, an end with none before it notifies.</summary>
    public void Heard(WslcEvent heard)
    {
        if (heard.Type != "container" || heard.Action is not ("kill" or "die" or "stop" or "start"))
        {
            return;
        }

        var now = time.GetUtcNow();
        TaskCompletionSource? started = null;
        lock (_gate)
        {
            if (heard.Action == "start")
            {
                if (_restarting.Remove(heard.Id, out var waiting))
                {
                    waiting.TrySetResult();
                }

                return;
            }

            Forget(_killed, now);
            Forget(_told, now);
            if (heard.Action == "kill")
            {
                _killed[heard.Id] = now;
                return;
            }

            if (_killed.ContainsKey(heard.Id))
            {
                // Asked for. Its die keeps the kill for the stop that follows
                // it; the stop is the last word of the end, and lets it go.
                if (heard.Action == "stop")
                {
                    _killed.Remove(heard.Id);
                }

                return;
            }

            if (heard.Action == "stop" && _told.Remove(heard.Id))
            {
                return;
            }

            if (heard.Action == "die")
            {
                _told[heard.Id] = now;
                // Waited for from now: wslc starts a container again within a second.
                started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _restarting[heard.Id] = started;
            }
        }

        _ = NotifyAsync(heard, started);
    }

    private static void Forget(Dictionary<string, DateTimeOffset> heard, DateTimeOffset now)
    {
        foreach (var old in heard.Where(h => now - h.Value > Asked).Select(h => h.Key).ToList())
        {
            heard.Remove(old);
        }
    }

    private async Task NotifyAsync(WslcEvent stopped, TaskCompletionSource? started)
    {
        var policy = started is null ? null : await StayedDownAsync(stopped.Id, started);
        if (started is not null && policy is null)
        {
            return;
        }

        var name = await names.OfAsync(stopped.Id);
        var code = stopped.ExitCode is { } exit ? $", exit code {exit}" : "";
        var restarts = policy is { Native: true } ? $", after {policy.RestartCount} restart(s) under its restart policy {policy.Policy}" : "";
        notifier.Raise(NotificationKind.ContainerStopped, NotificationSeverity.Error,
            $"{name} stopped", $"The container stopped without being asked to{code}{restarts}.", NotificationLink.Containers);
    }

    /// <summary>
    /// The container's restart policy when its end is to be said; null when
    /// wslc's own restart policy brought it back: it started again within
    /// <see cref="RestartWait"/>, or is running or restarting after it.
    /// </summary>
    private async Task<RestartPolicyInfo?> StayedDownAsync(string id, TaskCompletionSource started)
    {
        try
        {
            var policy = await containers.GetRestartPolicyAsync(id);
            if (!policy.Native)
            {
                return policy;
            }

            if (await Task.WhenAny(started.Task, Task.Delay(RestartWait, time)) == started.Task)
            {
                return null;
            }

            var details = await containers.DetailsAsync(id);
            return details.State is "running" or "restarting" ? null : details.RestartPolicy;
        }
        catch (Exception failed) when (failed is WslcException or WslcNotFoundException or TimeoutException or InvalidOperationException)
        {
            logger.LogDebug("notifications: the restart policy of {Container} could not be read: {Message}", id, failed.Message);
            return RestartPolicyInfo.None;
        }
        finally
        {
            lock (_gate)
            {
                if (_restarting.TryGetValue(id, out var waiting) && waiting == started)
                {
                    _restarting.Remove(id);
                }
            }
        }
    }
}
