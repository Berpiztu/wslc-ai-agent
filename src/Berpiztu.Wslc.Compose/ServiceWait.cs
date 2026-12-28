using WslcAgent.ApiClient;
using WslcAgent.ApiClient.Contracts;

namespace Berpiztu.Wslc.Compose;

/// <summary>
/// An <c>up --wait</c>: comes back when the services it brought up are
/// ready, and fails as soon as one cannot be. Ready is running, or healthy
/// for one with a health check; and for one another service waits to end
/// (<c>service_completed_successfully</c>), to have ended well.
/// </summary>
internal sealed class ServiceWait(WslcAgentApi api, CancellationToken stop)
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(1);

    /// <param name="seconds">How long to wait, at most; null for as long as it takes.</param>
    public async Task<int> ForAsync(string project, ComposePlan plan, int? seconds)
    {
        var until = seconds is { } most ? DateTime.UtcNow.AddSeconds(most) : DateTime.MaxValue;
        var services = plan.Services.Where(service => service.Enabled).ToList();
        while (true)
        {
            var containers = (await api.GetContainersAsync(cancellationToken: stop, stats: false)).Containers.Where(container => container.Project == project).ToList();
            var waiting = services
                .Where(service => !IsReady(containers.FirstOrDefault(container => container.Service == service.Name), service.Launch.HealthCmd.Length > 0, Ends(plan, service.Name)))
                .Select(service => service.Name)
                .ToList();
            if (waiting.Count == 0)
            {
                Terminal.Done($"Ready: {string.Join(", ", services.Select(service => service.Name))}");
                return Program.Ok;
            }

            if (DateTime.UtcNow >= until)
            {
                throw new CommandFailed($"Not ready after {seconds} s: {string.Join(", ", waiting)}. The containers were left as they are.");
            }

            await Task.Delay(Every, stop);
        }
    }

    /// <summary>Another service waits for this one to have ended.</summary>
    private static bool Ends(ComposePlan plan, string service) =>
        plan.Services.Any(other => other.Enabled && other.DependsOn.Any(dependency => dependency.Service == service && dependency.Condition == ComposeDependency.Completed));

    /// <summary>
    /// Whether a service's container is ready; it throws, with why, once it
    /// cannot be any more. <paramref name="hasCheck"/> is of the file's
    /// health check, since a container shows its health only some moments
    /// after it starts.
    /// </summary>
    internal static bool IsReady(ContainerSummary? container, bool hasCheck, bool ends)
    {
        if (container is null || container.State == "created")
        {
            return false;
        }

        if (container.State is "exited" or "dead")
        {
            return ends && container.ExitCode is (null or 0)
                ? true
                : throw new CommandFailed($"{container.Name} ended with exit code {container.ExitCode ?? 0} before it was ready.");
        }

        return !ends && container.HealthStatus switch
        {
            "healthy" => true,
            "unhealthy" => throw new CommandFailed($"{container.Name} is unhealthy."),
            "" => container.IsRunning && !hasCheck,
            _ => false,
        };
    }
}
