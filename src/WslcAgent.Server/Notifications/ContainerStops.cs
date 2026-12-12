using WslcAgent.ApiClient.Contracts;
using WslcAgent.Mcp;
using WslcAgent.Server.Containers;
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
/// each time wslc restarts it, after a wait that doubles each time: its end
/// is said only when wslc's rule (moby's) will not start it again, so when it
/// stays down. An end with exit code 0 is a container that did what it was
/// made to do and is never said, nor is anything of the agent's own helpers
/// (a recreate's rehearsal, the Files and volume helpers, an image check),
/// which it makes and removes itself.
/// </summary>
public sealed class ContainerStops(Notifier notifier, ContainerNames names, IContainerService containers, TimeProvider time, ILogger<ContainerStops> logger)
{
    /// <summary>A stop asked for is killed first, and a kill that is not answered by its stop after ten seconds is killed again: a minute covers both.</summary>
    private static readonly TimeSpan Asked = TimeSpan.FromMinutes(1);

    /// <summary>wslc saves a policy restart's count just after the restart: read sooner, a container that dies at once would still show the one before.</summary>
    private static readonly TimeSpan CountSaved = TimeSpan.FromSeconds(2);

    /// <summary>The containers killed: their end, when it comes, was asked for.</summary>
    private readonly Dictionary<string, DateTimeOffset> _killed = new(StringComparer.Ordinal);

    /// <summary>The containers whose <c>die</c> was told: the <c>stop</c> that may follow it is the same end.</summary>
    private readonly Dictionary<string, DateTimeOffset> _told = new(StringComparer.Ordinal);

    private readonly Lock _gate = new();

    /// <summary>One event, as the reader reads it: a kill is remembered, an end with none before it notifies.</summary>
    public void Heard(WslcEvent heard)
    {
        if (heard.Type != "container" || heard.Action is not ("kill" or "die" or "stop")
            || (heard.Name is { } name && ContainerService.IsHelper(name)))
        {
            return;
        }

        var now = time.GetUtcNow();
        lock (_gate)
        {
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
            }
        }

        if (heard.ExitCode == 0)
        {
            return;
        }

        _ = NotifyAsync(heard);
    }

    private static void Forget(Dictionary<string, DateTimeOffset> heard, DateTimeOffset now)
    {
        foreach (var old in heard.Where(h => now - h.Value > Asked).Select(h => h.Key).ToList())
        {
            heard.Remove(old);
        }
    }

    private async Task NotifyAsync(WslcEvent stopped)
    {
        var policy = stopped.Action == "die" ? await PolicyAsync(stopped.Id) : RestartPolicyInfo.None;
        if (policy.Native && WslcRestarts(policy, stopped.ExitCode))
        {
            return;
        }

        var name = await names.OfAsync(stopped.Id);
        var code = stopped.ExitCode is { } exit ? $", exit code {exit}" : "";
        var restarts = policy.Native ? $", after {policy.RestartCount} restart(s) under its restart policy {policy.Policy}" : "";
        notifier.Raise(NotificationKind.ContainerStopped, NotificationSeverity.Error,
            $"{name} stopped", $"The container stopped without being asked to{code}{restarts}.", NotificationLink.Containers);
    }

    /// <summary>The container's restart policy, read again once wslc has saved its count when it is wslc's own; none when it cannot be read.</summary>
    private async Task<RestartPolicyInfo> PolicyAsync(string id)
    {
        try
        {
            var policy = await containers.GetRestartPolicyAsync(id);
            if (!policy.Native)
            {
                return policy;
            }

            await Task.Delay(CountSaved, time);
            return await containers.GetRestartPolicyAsync(id);
        }
        catch (Exception failed) when (failed is WslcException or WslcNotFoundException or TimeoutException or InvalidOperationException)
        {
            logger.LogDebug("notifications: the restart policy of {Container} could not be read: {Message}", id, failed.Message);
            return RestartPolicyInfo.None;
        }
    }

    /// <summary>
    /// Whether wslc starts the container again after this end, by its rule
    /// (WSL #42218, moby's): <c>always</c> and <c>unless-stopped</c> do, a stop
    /// by hand being killed first and never reaching here; <c>on-failure</c> on
    /// an exit code other than 0, while its restarts are below its most
    /// (<c>on-failure:N</c>; none, no limit).
    /// </summary>
    internal static bool WslcRestarts(RestartPolicyInfo policy, int? exitCode)
    {
        if (policy.Policy is RestartPolicyInfo.Always or RestartPolicyInfo.UnlessStopped)
        {
            return true;
        }

        if (!RestartPolicyInfo.IsOnFailure(policy.Policy) || exitCode is 0 or null)
        {
            return false;
        }

        var most = policy.Policy == RestartPolicyInfo.OnFailure ? 0 : int.Parse(policy.Policy[(RestartPolicyInfo.OnFailure.Length + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        return most == 0 || policy.RestartCount < most;
    }
}
