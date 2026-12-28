using System.Text.Json;
using WslcAgent.ApiClient;
using WslcAgent.ApiClient.Contracts;

namespace Berpiztu.Wslc.Compose;

/// <summary>What is done to the containers of a project, or asked of them, one by one: <c>kill</c>, <c>rm</c>, <c>wait</c>, <c>top</c>, <c>port</c>, <c>stats</c> and <c>events</c>.</summary>
internal sealed partial class Commands
{
    private static readonly TimeSpan LookedAt = TimeSpan.FromSeconds(1);

    /// <summary>The project's containers, of the services named or of all; the ones a <c>run</c> made only when asked.</summary>
    private async Task<List<ContainerSummary>> OfProjectAsync(string project, bool oneOffs = false, bool stats = false)
    {
        var all = (await Api.GetContainersAsync(cancellationToken: Stop, stats: stats)).Containers
            .Where(container => container.Project == project && (oneOffs || container.OneOff.Length == 0)).ToList();
        if (arguments.Services.FirstOrDefault(service => all.All(container => ServiceOf(container) != service)) is { } missing)
        {
            throw new CommandFailed($"Project {project} has no container of service '{missing}'.");
        }

        return [.. all.Where(container => arguments.Services.Count == 0 || arguments.Services.Contains(ServiceOf(container), StringComparer.Ordinal))
            .OrderBy(ServiceOf, StringComparer.Ordinal).ThenBy(container => container.Number).ThenBy(container => container.Name, StringComparer.Ordinal)];
    }

    /// <summary>The service a container is of, or was made from by a <c>run</c>.</summary>
    private static string ServiceOf(ContainerSummary container) => container.OneOff.Length > 0 ? container.OneOff : container.Service;

    private async Task<int> KillAsync()
    {
        var project = await _file.ProjectNameAsync(Stop);
        var signal = arguments.Last(Arguments.Signal);
        var running = (await OfProjectAsync(project)).Where(container => container.IsRunning).ToList();
        if (DryRun(running.Select(container => $"would kill container {container.Name}")))
        {
            return Program.Ok;
        }

        foreach (var container in running)
        {
            await Api.KillContainerAsync(container.Id, signal, Stop);
            Terminal.Done($"Killed {container.Name}");
        }

        if (arguments.Has(Arguments.RemoveOrphans))
        {
            var services = (await _file.ReadAsync(Stop)).Plan.Services.Select(service => service.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var orphan in (await Api.GetContainersAsync(cancellationToken: Stop, stats: false)).Containers.Where(container => container.Project == project && container.OneOff.Length == 0 && !services.Contains(container.Service)))
            {
                await Api.RemoveContainerAsync(orphan.Id, force: true, Stop);
                Terminal.Done($"Removed {orphan.Name}");
            }
        }

        return Program.Ok;
    }

    /// <summary>The containers that are stopped, those of a <c>run</c> included; with <c>--stop</c>, the ones that run too, stopped first.</summary>
    private async Task<int> RemoveAsync()
    {
        var project = await _file.ProjectNameAsync(Stop);
        var chosen = (await OfProjectAsync(project, oneOffs: true)).Where(container => arguments.Has(Arguments.StopFirst) || !IsUp(container)).ToList();
        if (chosen.Count == 0)
        {
            Terminal.Aside("No stopped containers");
            return Program.Ok;
        }

        if (DryRun(chosen.Select(container => $"would remove container {container.Name}")))
        {
            return Program.Ok;
        }

        if (!arguments.Has(Arguments.Force) && !Terminal.Ask($"Going to remove {string.Join(", ", chosen.Select(container => container.Name))}", "Are you sure?"))
        {
            return Terminal.CanAsk ? Program.Ok : throw new CommandFailed("Nothing was removed: -f removes them without asking.");
        }

        foreach (var container in chosen)
        {
            if (container.IsRunning)
            {
                await Api.StopContainerAsync(container.Id, Stop);
            }

            await Api.RemoveContainerAsync(container.Id, force: false, Stop, volumes: arguments.Has(Arguments.Volumes));
            Terminal.Done($"Removed {container.Name}");
        }

        return Program.Ok;
    }

    /// <summary>Until every container of the services has stopped, or the first of them with <c>--down-project</c>; it ends with the code of the last one that stopped.</summary>
    private async Task<int> WaitAsync()
    {
        var project = await _file.ProjectNameAsync(Stop);
        var waiting = (await OfProjectAsync(project)).Where(IsUp).Select(container => container.Id).ToHashSet(StringComparer.Ordinal);
        if (waiting.Count == 0)
        {
            throw new CommandFailed($"no containers for project \"{project}\" are running");
        }

        var code = Program.Ok;
        while (waiting.Count > 0)
        {
            var now = (await Api.GetContainersAsync(cancellationToken: Stop, stats: false)).Containers;
            foreach (var id in waiting.ToList())
            {
                var container = now.FirstOrDefault(container => container.Id == id);
                if (container is not null && IsUp(container))
                {
                    continue;
                }

                waiting.Remove(id);
                code = container?.ExitCode ?? 0;
                Terminal.Line($"container \"{container?.Name ?? id}\" exited with status code {code}");
                if (arguments.Has(Arguments.DownProject))
                {
                    Said(await Api.DownProjectAsync(project, new ProjectDownRequest(Stop: true, RemoveOrphans: false), Stop), "Removed");
                    return code;
                }
            }

            if (waiting.Count > 0)
            {
                await Task.Delay(LookedAt, Stop);
            }
        }

        return code;
    }

    /// <summary>What runs in each container.</summary>
    private async Task<int> TopAsync()
    {
        var project = await _file.ProjectNameAsync(Stop);
        foreach (var container in (await OfProjectAsync(project)).Where(container => container.IsRunning))
        {
            Terminal.Line(container.Name);
            foreach (var line in await Api.GetContainerProcessesAsync(container.Id, Stop))
            {
                Terminal.Line(line);
            }

            Terminal.Line("");
        }

        return Program.Ok;
    }

    private async Task<int> PortAsync()
    {
        var container = (await RunningAsync(arguments.Services[0]))[0];
        var protocol = arguments.Last(Arguments.Protocol) is { Length: > 0 } asked ? asked : "tcp";
        var ports = Published((await Api.GetContainerDetailsAsync(container.Id, Stop)).Inspect);
        if (arguments.Services.Count == 1)
        {
            foreach (var (inside, outside) in ports)
            {
                Terminal.Line($"{inside} -> {outside}");
            }

            return Program.Ok;
        }

        var wanted = arguments.Services[1].Contains('/') ? arguments.Services[1] : $"{arguments.Services[1]}/{protocol}";
        var found = ports.Where(port => port.Inside == wanted).ToList();
        if (found.Count == 0)
        {
            throw new CommandFailed($"no port {wanted} for container {container.Name}{(ports.Count > 0 ? $": {string.Join(", ", ports.Select(port => $"{port.Inside} -> {port.Outside}"))}" : "")}");
        }

        foreach (var (_, outside) in found)
        {
            Terminal.Line(outside);
        }

        return Program.Ok;
    }

    /// <summary>The published ports of an inspect, each <c>80/tcp</c> with its <c>address:port</c> outside.</summary>
    internal static List<(string Inside, string Outside)> Published(string inspect)
    {
        using var document = JsonDocument.Parse(inspect);
        var root = document.RootElement;
        root = root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 ? root[0] : root;
        var ports = new List<(string, string)>();
        foreach (var holder in new[] { root, root.TryGetProperty("NetworkSettings", out var settings) ? settings : default })
        {
            if (ports.Count > 0 || holder.ValueKind != JsonValueKind.Object || !holder.TryGetProperty("Ports", out var all) || all.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var port in all.EnumerateObject().Where(port => port.Value.ValueKind == JsonValueKind.Array))
            {
                foreach (var bound in port.Value.EnumerateArray())
                {
                    var address = bound.TryGetProperty("HostIp", out var ip) ? ip.ToString() : "";
                    ports.Add((port.Name, $"{(address.Length > 0 ? address : "0.0.0.0")}:{(bound.TryGetProperty("HostPort", out var number) ? number.ToString() : "")}"));
                }
            }
        }

        return ports;
    }

    /// <summary>What each container uses, drawn again as it changes, or once with <c>--no-stream</c> or into a file.</summary>
    private async Task<int> StatsAsync()
    {
        var everywhere = arguments.Has(Arguments.AllProjects) || (arguments.Has(Arguments.Aggregate) && arguments.Services.Count == 0);
        var project = everywhere ? "" : await _file.ProjectNameAsync(Stop);
        var once = arguments.Has(Arguments.NoStream) || !Terminal.IsLive;
        var drawn = 0;
        while (true)
        {
            var containers = (everywhere
                ? (await Api.GetContainersAsync(cancellationToken: Stop)).Containers.Where(container => container.Project.Length > 0).OrderBy(container => container.Project, StringComparer.Ordinal).ToList()
                : await OfProjectAsync(project, oneOffs: true, stats: true)).Where(IsListed).ToList();
            Terminal.Hold();
            Terminal.Rewind(drawn);
            drawn = arguments.Has(Arguments.Aggregate) ? ShowSums(containers) : ShowStats(containers, everywhere);
            Terminal.Release();
            if (once)
            {
                return Program.Ok;
            }

            await Task.Delay(LookedAt, Stop);
        }
    }

    private int ShowStats(List<ContainerSummary> containers, bool everywhere)
    {
        if (OutputTemplate.Is(arguments.Format))
        {
            OutputTemplate.Write(arguments.Format, [.. containers.Select(container => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["ID"] = container.Id, ["Container"] = container.Id, ["Name"] = container.Name, ["Project"] = container.Project, ["Service"] = ServiceOf(container), ["CPUPerc"] = container.CpuPercent,
                ["MemUsage"] = container.MemUsage, ["MemPerc"] = container.MemPercent, ["NetIO"] = container.NetIo, ["BlockIO"] = container.DiskIo, ["PIDs"] = container.Pids,
            })]);
            return containers.Count + (arguments.Format.StartsWith("table ", StringComparison.Ordinal) ? 1 : 0);
        }

        if (Json())
        {
            foreach (var container in containers)
            {
                Terminal.Line(JsonSerializer.Serialize(new
                {
                    container.Project, container.Service, ID = container.Id, container.Name, CPUPerc = container.CpuPercent, container.MemUsage,
                    MemPerc = container.MemPercent, NetIO = container.NetIo, BlockIO = container.DiskIo, PIDs = container.Pids,
                }));
            }

            return containers.Count;
        }

        string[] titles = ["CONTAINER ID", "NAME", "CPU %", "MEM USAGE / LIMIT", "MEM %", "NET I/O", "BLOCK I/O", "PIDS"];
        Table.Write(everywhere ? ["PROJECT", .. titles] : titles, [.. containers.Select(container => (string[])
        [
            .. everywhere ? [container.Project] : Array.Empty<string>(),
            container.Id, container.Name, container.CpuPercent, container.MemUsage, container.MemPercent, container.NetIo, container.DiskIo, container.Pids,
        ])]);
        return containers.Count + 1;
    }

    private int ShowSums(List<ContainerSummary> containers)
    {
        var projects = containers.GroupBy(container => container.Project, StringComparer.Ordinal).Select(project => (project.Key,
            Cpu: project.Sum(container => Percent(container.CpuPercent)), Memory: project.Sum(container => Percent(container.MemPercent)), Count: project.Count())).ToList();
        if (Json())
        {
            foreach (var (name, cpu, memory, count) in projects)
            {
                Terminal.Line(JsonSerializer.Serialize(new { Project = name, Containers = count, CPUPerc = $"{cpu:0.00}%", MemPerc = $"{memory:0.00}%" }));
            }

            return projects.Count;
        }

        Table.Write(["PROJECT", "CONTAINERS", "CPU %", "MEM %"], [.. projects.Select(project => new[] { project.Key, $"{project.Count}", $"{project.Cpu:0.00}%", $"{project.Memory:0.00}%" })]);
        return projects.Count + 1;
    }

    private static double Percent(string text) =>
        double.TryParse(text.TrimEnd('%'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : 0;

    /// <summary>What happens to the project's containers, as the agent hears it, until Ctrl+C or the moment <c>--until</c> names.</summary>
    private async Task<int> EventsAsync()
    {
        var project = await _file.ProjectNameAsync(Stop);
        // From the last one there is, and not from now by Windows' clock: they are stamped by WSL's, which can be seconds behind.
        var since = arguments.IsGiven(Arguments.SinceOption) ? Moment.Of(arguments.Since)
            : (await Api.GetRecentEventsAsync(1, Stop)).Select(entry => entry.Time.AddTicks(1)).FirstOrDefault(DateTimeOffset.MinValue);
        DateTimeOffset? until = arguments.IsGiven(Arguments.Until) ? Moment.Of(arguments.Last(Arguments.Until)) : null;
        var known = new Dictionary<string, ContainerSummary>(StringComparer.Ordinal);
        var said = new HashSet<(DateTimeOffset, string, string)>();
        while (true)
        {
            // Kept once seen: one that is removed is told by its last events.
            var entries = (await Api.GetRecentEventsAsync(100, Stop)).Reverse().ToList();
            foreach (var container in (await Api.GetContainersAsync(cancellationToken: Stop, stats: false)).Containers.Where(container => container.Project == project))
            {
                known[container.Name] = container;
            }

            foreach (var entry in entries)
            {
                if (entry.Time < since || entry.Time > until || entry.Type != "container" || entry.Name is null || !known.TryGetValue(entry.Name, out var container)
                    || (arguments.Services.Count > 0 && !arguments.Services.Contains(ServiceOf(container), StringComparer.Ordinal)) || !said.Add((entry.Time, entry.Id, entry.Action)))
                {
                    continue;
                }

                Terminal.Line(arguments.Has(Arguments.JsonOption)
                    ? JsonSerializer.Serialize(new { time = entry.Time, type = entry.Type, service = ServiceOf(container), id = entry.Id, action = entry.Action, attributes = new { name = entry.Name, image = container.Image, exitCode = entry.ExitCode } })
                    : $"{entry.Time.LocalDateTime:yyyy-MM-dd HH:mm:ss.ffffff} container {entry.Action} {entry.Id} ({(entry.ExitCode is { } code ? $"exitCode={code}, " : "")}image={container.Image}, name={entry.Name})");
            }

            if (until <= DateTimeOffset.Now)
            {
                return Program.Ok;
            }

            await Task.Delay(LookedAt, Stop);
        }
    }
}
