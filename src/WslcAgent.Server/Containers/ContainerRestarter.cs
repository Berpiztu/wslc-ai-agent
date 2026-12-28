using WslcAgent.ApiClient.Contracts;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Containers;

/// <summary>
/// One <c>wslc container restart</c> (WSL 2.9.12). An older CLI has no such
/// verb and answers <c>Unrecognized command</c>; the stop + start pair it
/// replaced is the fallback, so the verb works on every WSL the agent
/// supports. Either way the container ends running.
/// </summary>
public sealed class ContainerRestarter(IWslcRunner wslc, RestartPolicyStore policies, ILogger<ContainerRestarter> logger)
{
    /// <summary><c>container stop|restart [-t SECONDS] ID</c>: what the container is given to stop before it is killed, or its own when it is not said.</summary>
    internal static List<string> Args(string verb, string id, int? timeout)
    {
        if (timeout < 0)
        {
            throw new ArgumentException($"The time to stop is a number of seconds, not {timeout}.");
        }

        var args = new List<string> { "container", verb }.Option("-t", timeout?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "");
        args.Add(id);
        return args;
    }

    /// <summary>How long <c>wslc</c> is waited for: <paramref name="seconds"/>, or more when the container is given more.</summary>
    internal static TimeSpan Limit(int seconds, int? timeout) => TimeSpan.FromSeconds(Math.Max(seconds, (timeout ?? 0) + 30.0));

    public async Task RestartAsync(string container, CancellationToken cancellationToken = default, int? timeout = null)
    {
        var id = WslcArgs.Require(container, "container");
        try
        {
            await wslc.RunAsync(Args("restart", id, timeout), Limit(120, timeout), cancellationToken);
        }
        catch (WslcException ex) when (ex.IsUnrecognizedCommand)
        {
            try
            {
                await wslc.RunAsync(Args("stop", id, timeout), Limit(90, timeout), cancellationToken);
            }
            catch (WslcException stop)
            {
                // Already stopped (or never started): start is still the goal.
                logger.LogInformation("restart: stop of {Container} skipped: {Message}", id, stop.Message);
            }

            await wslc.RunAsync(["container", "start", id], cancellationToken: cancellationToken);
        }

        policies.SetDesired(id, RestartPolicyInfo.Running);
    }
}
