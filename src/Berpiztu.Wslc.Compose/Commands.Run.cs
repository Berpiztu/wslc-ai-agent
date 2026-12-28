using WslcAgent.ApiClient.Contracts;

namespace Berpiztu.Wslc.Compose;

/// <summary><c>run</c>: a container of its own for one task, made from a service; and <c>attach</c>, to one that runs.</summary>
internal sealed partial class Commands
{
    /// <summary>
    /// What the service needs is made ready first, by a job of the agent as
    /// an up is (its image, networks and volumes, and the services it depends
    /// on), and said on the error stream: the output is the task's alone. Then
    /// its container is made and started with this command's terminal or
    /// streams, and it ends with the task's own code.
    /// </summary>
    private async Task<int> RunServiceAsync()
    {
        Terminal.ToErrors();
        var service = arguments.Services[0];
        var (request, plan) = await _file.ReadAsync(Stop, send: !arguments.Has(Arguments.DryRun));
        foreach (var lost in plan.Unsupported.Where(lost => lost.StartsWith($"{service}:", StringComparison.Ordinal)))
        {
            Terminal.Lost(lost);
        }

        if (DryRun([$"would run a container of {service}: {(arguments.Inside.Count > 0 ? string.Join(' ', arguments.Inside) : "its own command")}"]))
        {
            return Program.Ok;
        }

        var up = new ProjectUpRequest(request, Start: true, RemoveOrphans: arguments.Has(Arguments.RemoveOrphans), AddServices: true, Build: WhatToBuild,
            Without: service, NoRecreate: arguments.Has(Arguments.NoRecreate), Pull: PullPolicy);
        var ready = await new JobFollower(Api, interrupt, Built(plan)).FollowAsync(await Api.StartProjectAsync(up, Stop));
        if (ready != Program.Ok)
        {
            return ready;
        }

        var detached = arguments.Has(Arguments.Detach);
        var terminal = !detached && HasTerminal;
        var env = new List<string>();
        foreach (var file in arguments.Values(Arguments.EnvFromFile))
        {
            env.AddRange((await ComposeFile.PairsAsync(file, Stop)).Select(pair => $"{pair.Key}={pair.Value}"));
        }

        var made = await Api.CreateProjectRunAsync(new ProjectRunRequest(
            request, service, arguments.Inside,
            Entrypoint: arguments.IsGiven(Arguments.Entrypoint) ? arguments.Last(Arguments.Entrypoint) : null,
            Name: arguments.Last(Arguments.NameOption),
            Env: [.. env, .. Assigned(Arguments.Env)],
            Volumes: [.. arguments.Values(Arguments.Volume).Select(mount => Mounted(mount, plan))],
            Publish: arguments.Values(Arguments.Publish),
            Labels: arguments.Values(Arguments.LabelOption),
            CapAdd: arguments.Values(Arguments.CapAdd),
            CapDrop: arguments.Values(Arguments.CapDrop),
            User: arguments.Last(Arguments.User),
            Workdir: arguments.Last(Arguments.WorkingFolder),
            ServicePorts: arguments.Has(Arguments.ServicePorts),
            UseAliases: arguments.Has(Arguments.UseAliases),
            Remove: arguments.Has(Arguments.Remove),
            Interactive: !detached,
            Terminal: terminal), Stop);
        Terminal.ToOutput();
        if (detached)
        {
            await Api.StartContainerAsync(made.Id, Stop);
            Terminal.Line(made.Name);
            return Program.Ok;
        }

        PassInterruptTo(made.Id);
        return await new AttachedCommand(Stop, silent: arguments.Has(Arguments.Quiet)).RunAsync(Api.ContainerStartAttachUrl(made.Id), new AttachedStart([], Terminal: terminal));
    }

    private async Task<int> AttachAsync()
    {
        var container = (await RunningAsync(arguments.Services[0]))[0];
        var input = !arguments.Has(Arguments.NoStdin);
        if (!arguments.IsOff(Arguments.SigProxy))
        {
            PassInterruptTo(container.Id);
        }

        return await new AttachedCommand(Stop, reads: input).RunAsync(Api.ContainerAttachUrl(container.Id), new AttachedStart([], Terminal: input && HasTerminal));
    }

    /// <summary>The first Ctrl+C goes to what the container runs, as Compose passes it on; the one after it stops this command. With a terminal they are keys, and never come here.</summary>
    private void PassInterruptTo(string container) =>
        interrupt.TakeNext(() => _ = Task.Run(async () =>
        {
            try
            {
                await Api.KillContainerAsync(container, "INT");
            }
            catch (Exception ex) when (ex is WslcAgent.ApiClient.AgentApiException or HttpRequestException)
            {
                // Ended meanwhile: there is nobody to tell.
            }
        }));

    /// <summary>A mount whose folder is written from here (<c>./src:/src</c>), in full: from this folder, or from the project's on an agent of another machine.</summary>
    private string Mounted(string mount, ComposePlan plan)
    {
        var at = mount.StartsWith('.') ? mount.IndexOf(':') : -1;
        return at < 0 ? mount : Path.GetFullPath(mount[..at], agent.IsLocal || plan.Folder.Length == 0 ? Environment.CurrentDirectory : plan.Folder) + mount[at..];
    }

    /// <summary>What <c>--pull</c> says of an up, a create or a run; empty for what is done anyway, pulling what is missing.</summary>
    private string PullPolicy => arguments.Last(Arguments.Pull) switch
    {
        "" or "policy" or "missing" or "if_not_present" or "build" => "",
        "always" => "always",
        "never" => "never",
        var other => throw new UsageException($"--pull takes always, missing, never or build, not '{other}'."),
    };

    /// <summary>The containers of a service that are running, the first one first; with <c>--index</c>, that one alone.</summary>
    private async Task<List<ProjectMember>> RunningAsync(string service)
    {
        var project = await _file.ProjectNameAsync(Stop);
        var running = (await Api.GetProjectContainersAsync(project, Stop)).Where(member => member.Service == service && member.Running).OrderBy(member => member.Number).ToList();
        if (arguments.Number(Arguments.IndexOption) is { } index)
        {
            running = running.Where(member => member.Number == index).ToList();
            return running.Count > 0 ? running : throw new CommandFailed($"service \"{service}\" is not running container #{index}");
        }

        return running.Count > 0 ? running : throw new CommandFailed($"service \"{service}\" is not running");
    }
}
