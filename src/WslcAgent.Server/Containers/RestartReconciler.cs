using WslcAgent.Mcp;
using WslcAgent.Server.Sessions;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Containers;

/// <summary>
/// Once, shortly after the agent starts:
/// <see cref="RestartPolicyReconciler"/> starts every enrolled container the
/// policy says should run. The other time the policy is applied is when a
/// session is started from the app, which <c>SessionService</c> does.
/// <para>
/// Starting a container starts its session, since <c>wslc</c> starts the
/// session a command is sent to. With Settings → Security → Session at agent
/// start switched off, a session found stopped is left as it is: nothing is
/// sent to it.
/// </para>
/// </summary>
public sealed class RestartReconciler(
    RestartPolicyReconciler reconciler,
    AgentStartSettingsStore settings,
    ISessionService sessions,
    ILogger<RestartReconciler> logger) : BackgroundService
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(2);

    /// <summary>How many times the policies are tried when <c>wslc</c> fails under them, and how long between two.</summary>
    private const int Attempts = 5;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(Delay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!settings.Get().StartStoppedSession && !await SessionRunningAsync(stoppingToken))
        {
            logger.LogInformation("the session is stopped and Settings says not to start it when the agent starts: the restart policies wait for it to be started");
            return;
        }

        await ReconcileAsync(stoppingToken);
    }

    /// <summary>
    /// The restart policies applied, tried again when <c>wslc</c> fails under
    /// them: a session that another program starts at the same moment answers
    /// with its disk in use (ERROR_SHARING_VIOLATION) for a second or two. A
    /// failure is never let out of here, since a background service that
    /// throws stops the whole agent; the last one is said and left to the next
    /// start of the session.
    /// </summary>
    private async Task ReconcileAsync(CancellationToken stoppingToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await reconciler.ReconcileAsync(cancellationToken: stoppingToken);
                return;
            }
            catch (Exception failed) when (failed is WslcException or WslcNotFoundException or TimeoutException)
            {
                if (attempt == Attempts)
                {
                    logger.LogError("restart policies not applied: {Message}", failed.Message);
                    return;
                }

                logger.LogWarning("restart policies: wslc failed ({Message}); trying again in {Seconds} s", failed.Message, RetryDelay.TotalSeconds);
            }

            try
            {
                await Task.Delay(RetryDelay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Whether the session the agent targets runs now; a look that fails says it does not, so nothing is started on a guess.</summary>
    private async Task<bool> SessionRunningAsync(CancellationToken cancellationToken)
    {
        try
        {
            var list = await sessions.ListAsync(cancellationToken);
            return list.Sessions.Any(session => session.Active && session.Name == list.Selected);
        }
        catch (Exception failed) when (failed is not OperationCanceledException)
        {
            logger.LogWarning("could not tell whether the session is running: {Message}", failed.Message);
            return false;
        }
    }
}