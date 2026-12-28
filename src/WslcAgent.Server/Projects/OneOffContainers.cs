using WslcAgent.ApiClient.Contracts;
using WslcAgent.Mcp;
using WslcAgent.Server.Containers;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Projects;

/// <summary>
/// The container of a <c>run</c>: a service's settings, for one task, beside
/// the container the project has for that service and never in its place. It
/// is the project's, and goes with it, but it says it is a one-off
/// (<see cref="ProjectLabels.OneOff"/>) and not the service's: an <c>up</c>
/// neither counts it nor recreates it. Made and not started: whoever asked
/// for it starts it with its own terminal or streams
/// (<see cref="AttachedCommands"/>).
/// </summary>
public sealed class OneOffContainers(IProjectService projects, INetworkService networks, Images.ImageSecurity security, IWslcRunner wslc)
{
    public async Task<ProjectRunContainer> CreateAsync(ProjectRunRequest request, CancellationToken cancellationToken = default)
    {
        var plan = await projects.PlanAsync(request.File with { Services = [request.Service] }, cancellationToken);
        var service = plan.Services.First(service => service.Name == request.Service);
        var launch = LaunchOf(plan.Name, service, request);
        await security.GuardLaunchAsync(launch.Image, cancellationToken);
        var created = await wslc.RunAsync(Args(launch, request), TimeSpan.FromMinutes(60), cancellationToken);
        var id = created.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? launch.Name;
        foreach (var network in launch.ConnectNetworks)
        {
            // Its address is the service's own container's to have.
            await networks.ConnectAsync(network.Split(' ', 2)[0].Trim(), id, "", cancellationToken);
        }

        return new ProjectRunContainer(id, launch.Name);
    }

    /// <summary>The service's launch with what the run changes of it.</summary>
    internal static ContainerLaunchRequest LaunchOf(string project, ComposeService service, ProjectRunRequest request)
    {
        var own = service.Launch;
        var names = (request.Env ?? []).Select(NameOf).ToHashSet(StringComparer.Ordinal);
        var targets = (request.Volumes ?? []).Select(LaunchArgs.MountTarget).ToHashSet(StringComparer.Ordinal);
        return own with
        {
            Name = request.Name.Trim().Length > 0 ? request.Name.Trim() : $"{project}-{service.Name}-run-{Guid.NewGuid().ToString("N")[..12]}",
            // With another entrypoint the service's command is not for it; one given is added word by word (Args).
            Command = request.Command is { Count: > 0 } || request.Entrypoint is not null ? "" : own.Command,
            Entrypoint = request.Entrypoint ?? own.Entrypoint,
            Env = [.. own.Env.Where(pair => !names.Contains(NameOf(pair))), .. request.Env ?? []],
            Volumes = [.. own.Volumes.Where(mount => !targets.Contains(LaunchArgs.MountTarget(mount))), .. request.Volumes ?? []],
            Publish = [.. request.ServicePorts ? own.Publish : [], .. request.Publish ?? []],
            Labels = [.. own.Labels, .. request.Labels ?? []],
            CapAdd = [.. own.CapAdd, .. request.CapAdd ?? []],
            CapDrop = [.. own.CapDrop, .. request.CapDrop ?? []],
            User = request.User.Length > 0 ? request.User : own.User,
            Workdir = request.Workdir.Length > 0 ? request.Workdir : own.Workdir,
            NetworkAliases = request.UseAliases ? own.NetworkAliases : [],
            Ip = "",
            RestartPolicy = RestartPolicyInfo.No,
            // Of the project, and of no service of it.
            Project = $"{project}/",
            ProjectConfig = "",
        };
    }

    internal static List<string> Args(ContainerLaunchRequest launch, ProjectRunRequest request)
    {
        var args = LaunchArgs.Create(launch);
        var flags = new List<string>().Flag("--interactive", request.Interactive).Flag("--tty", request.Terminal).Flag("--rm", request.Remove);
        flags.AddRange(["--label", $"{ProjectLabels.OneOff}={request.Service}"]);
        // After "container create".
        args.InsertRange(2, flags);
        args.AddRange(request.Command ?? []);
        return args;
    }

    private static string NameOf(string pair) => pair.Split('=', 2)[0];
}
