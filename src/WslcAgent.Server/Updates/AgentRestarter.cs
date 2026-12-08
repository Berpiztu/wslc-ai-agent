using System.ComponentModel;
using WslcAgent.ApiClient.Contracts;
using WslcAgent.Server.Notifications;

namespace WslcAgent.Server.Updates;

/// <summary>
/// Starts the agent again, for a reason it says (its memory). It waits until
/// the work a stop would cut short has ended (<see cref="AgentWork"/>), has
/// its logon task script schedule the one-off task WSLC-AI-Agent-Restart,
/// which waits for the agent's port to be free and starts it, says so in a
/// notification and in the log, and stops. One restart at a time; one that
/// could not be scheduled is said, and the agent goes on.
/// </summary>
public sealed class AgentRestarter(AgentWork work, Notifier notifier, IHostApplicationLifetime lifetime, TimeProvider time, ILogger<AgentRestarter> logger)
{
    /// <summary>What every line a restart writes to the agent's log begins with.</summary>
    public const string LogPrefix = "restart: ";

    /// <summary>How often the work under way is looked at while the restart waits for it.</summary>
    private static readonly TimeSpan WorkPoll = TimeSpan.FromSeconds(10);

    /// <summary>Time for the notification to reach the clients before the agent goes.</summary>
    private static readonly TimeSpan Farewell = TimeSpan.FromSeconds(1);

    private int _requested;

    /// <summary>Whether a restart is waiting for the work under way, or under way itself.</summary>
    public bool Requested => Volatile.Read(ref _requested) == 1;

    /// <summary>
    /// Asks for a restart; false when one already is, or when the agent cannot
    /// start itself again: run from a build, it has no logon task.
    /// </summary>
    public bool Request(string reason)
    {
        if (LogonTaskScript.Installed() is not { } script)
        {
            logger.LogWarning(LogPrefix + "the agent would start itself again, but it runs from a build, with no logon task: {Reason}", reason);
            return false;
        }

        if (Interlocked.Exchange(ref _requested, 1) == 1)
        {
            return false;
        }

        _ = RestartAsync(script, reason);
        return true;
    }

    private async Task RestartAsync(string script, string reason)
    {
        try
        {
            if (work.InFlight > 0)
            {
                logger.LogWarning(LogPrefix + "the agent starts itself again once {Count} file transfer(s) or backup(s) have ended: {Reason}", work.InFlight, reason);
                while (work.InFlight > 0)
                {
                    await Task.Delay(WorkPoll, time, lifetime.ApplicationStopping);
                }
            }

            LogonTaskScript.Run(script, Path.GetDirectoryName(script)!, ["-ScheduleRestart"], "restart");
            logger.LogWarning(LogPrefix + "the agent stops, and the task WSLC-AI-Agent-Restart starts it again: {Reason}", reason);
            notifier.Raise(NotificationKind.AgentMemory, NotificationSeverity.Warning, "Agent: starting again", reason, NotificationLink.System);
            await Task.Delay(Farewell, time, lifetime.ApplicationStopping);
            lifetime.StopApplication();
        }
        catch (OperationCanceledException)
        {
            // The agent is stopping already.
        }
        catch (Exception failed) when (failed is InvalidOperationException or IOException or Win32Exception)
        {
            logger.LogError(LogPrefix + "the agent could not start itself again: {Message}", failed.Message);
            notifier.Raise(NotificationKind.AgentMemory, NotificationSeverity.Error, "Agent: could not start again", failed.Message, NotificationLink.System);
            Volatile.Write(ref _requested, 0);
        }
    }
}
