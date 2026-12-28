using System.Text.Json;
using System.Text.RegularExpressions;
using WslcAgent.ApiClient;
using WslcAgent.ApiClient.Contracts;

namespace Berpiztu.Wslc.Compose;

/// <summary>
/// The commands, each one a call or two to the agent and what it answered,
/// printed. What a Compose file becomes, in which order its containers start
/// and what depends on what are the agent's to say: nothing of that is
/// decided here, so the command line and the Containers page never disagree.
/// </summary>
internal sealed partial class Commands(AgentConnection agent, Arguments arguments, Interrupt interrupt)
{
    private readonly ComposeFile _file = new(agent, arguments);

    private WslcAgentApi Api => agent.Api;

    private CancellationToken Stop => interrupt.Token;

    /// <summary>The level of the agent's API from which a Compose file is read for the services asked for by name.</summary>
    private const int ServicesByName = 10;

    /// <summary>The level from which it takes the time to stop, a forced recreate, services without the ones they depend on, and a build's arguments.</summary>
    private const int TakesChoices = 62;

    /// <summary>The level from which it has the rest of Compose's commands and options.</summary>
    private const int HasTheRest = 65;

    /// <summary>The level from which a down leaves what Compose leaves, takes the dependents of a service named, and can only say what it would remove.</summary>
    private const int DownAsCompose = 66;

    /// <summary>What an agent before that has nothing behind, or would let go by without a word.</summary>
    private static readonly string[] New =
        [Arguments.ScaleOption, Arguments.NoRecreate, Arguments.Rmi, Arguments.Signal, Arguments.NoInterpolate, Arguments.HashOption, Arguments.Output, Arguments.IndexOption];

    public Task<int> RunAsync()
    {
        if (agent.ApiLevel < HasTheRest
            && (arguments.Command is "run" or "attach" or "cp" or "export" or "scale" or "watch" or "rm" || New.Any(arguments.IsGiven) || arguments.Values(Arguments.FileOption).Count > 1
                || (arguments.Command == "down" && arguments.Services.Count > 0) || (arguments.Command is "up" or "create" && arguments.IsGiven(Arguments.Pull))))
        {
            throw new CommandFailed($"The agent at {agent.Address} is older than this wslc-compose and cannot do this. Update the agent.");
        }

        // An older agent would read the request without them and do something else than was asked.
        string[] choices = [Arguments.TimeoutOption, Arguments.ForceRecreate, Arguments.BuildArg, .. arguments.Command == "up" ? [Arguments.NoDeps] : Array.Empty<string>()];
        return agent.ApiLevel < TakesChoices && choices.FirstOrDefault(arguments.IsGiven) is { } choice
            ? throw new CommandFailed($"The agent at {agent.Address} is older than this wslc-compose and has no --{choice}. Update the agent, or leave it out.")
            : CommandAsync();
    }

    private Task<int> CommandAsync() => arguments.Command switch
    {
        "attach" => AttachAsync(),
        "build" => OfTheServicesAsked(BuildAsync),
        "config" => ConfigAsync(),
        "cp" => CopyAsync(),
        "create" => OfTheServicesAsked(UpAsync),
        "down" => DownAsync(),
        "events" => EventsAsync(),
        "exec" => ExecAsync(),
        "export" => ExportAsync(),
        "images" => ImagesAsync(),
        "kill" => KillAsync(),
        "logs" => LogsAsync(),
        "ls" => LsAsync(),
        "port" => PortAsync(),
        "ps" => PsAsync(),
        "pull" => PullAsync(),
        "push" => PushAsync(),
        "restart" => VerbAsync("restart", "Restarted"),
        "rm" => RemoveAsync(),
        "run" => RunServiceAsync(),
        "scale" => OfTheServicesAsked(UpAsync),
        "start" => VerbAsync("start", "Started"),
        "stats" => StatsAsync(),
        "stop" => VerbAsync("stop", "Stopped"),
        "top" => TopAsync(),
        "up" => OfTheServicesAsked(UpAsync),
        "version" => VersionAsync(),
        "volumes" => VolumesAsync(),
        "wait" => WaitAsync(),
        "watch" => WatchAsync(),
        _ => throw new UsageException($"Unknown command: {arguments.Command}"),
    };

    /// <summary>
    /// A build or an up of the services named, refused on an agent that does
    /// not know the names are there: it would read the request without them
    /// and bring up the whole project, which is not what was asked.
    /// </summary>
    private Task<int> OfTheServicesAsked(Func<Task<int>> command) =>
        arguments.Services.Count > 0 && agent.ApiLevel < ServicesByName
            ? throw new CommandFailed($"The agent at {agent.Address} is older than this wslc-compose and cannot take services by name: it would {arguments.Command} the whole project. Update the agent, or leave the names out.")
            : command();

    /// <summary>
    /// The file, each line with what the agent makes of it written after it
    /// as a comment, so what is printed is still the file. What is about the
    /// file as a whole, and the count, go to the error stream: the output
    /// stays something to keep or to pipe.
    /// </summary>
    private async Task<int> ConfigAsync()
    {
        var (_, plan) = await _file.ReadAsync(Stop);
        if (plan.Model is { } json && !arguments.Has(Arguments.Quiet) && !arguments.IsGiven(Arguments.HashOption) && Listed(plan) is null)
        {
            foreach (var lost in plan.Unsupported)
            {
                Terminal.Lost(lost);
            }

            var text = arguments.Format == "json" ? json : plan.ModelYaml ?? "";
            if (arguments.Last(Arguments.Output) is { Length: > 0 } output)
            {
                await File.WriteAllTextAsync(Path.GetFullPath(output), text.TrimEnd() + "\n", Stop);
            }
            else
            {
                Terminal.Line(text.TrimEnd());
            }

            return Program.Ok;
        }

        if (Listed(plan) is { } names)
        {
            // One of Compose's lists was asked for instead of the file: the names, one a line.
            foreach (var name in names)
            {
                Terminal.Line(name);
            }

            return Program.Ok;
        }

        // Quiet, as Compose has it: the file is read and judged, and nothing of it is printed.
        foreach (var line in arguments.Has(Arguments.Quiet) ? [] : plan.Lines)
        {
            Terminal.Line(Remark(line) is { Length: > 0 } remark
                ? $"{Written(line.Text)}  {Terminal.Tint($"# {remark}", Tone(line.Verdict))}"
                : Written(line.Text));
        }

        foreach (var note in plan.Notes)
        {
            Terminal.Warning(note);
        }

        Terminal.Aside($"{Terminal.Tint(plan.Name, Terminal.Bold, onError: true)}: {plan.Services.Count} services; "
            + $"{Counted(plan, ComposeLine.Converted)} lines converted, {Counted(plan, ComposeLine.Unsupported)} not supported, {Counted(plan, ComposeLine.Warning)} with a warning.");
        return Program.Ok;
    }

    /// <summary>
    /// What <c>config</c> prints in place of the file when one of its lists
    /// is asked for: the services taken, the file's profiles, the images, the
    /// volumes, or the variables with the value each was read as. Null when
    /// none was asked for.
    /// </summary>
    private IEnumerable<string>? Listed(ComposePlan plan) =>
        arguments.Has(Arguments.ServiceNames) ? plan.Services.Where(service => service.Enabled).Select(service => service.Name)
        : arguments.Has(Arguments.ProfileNames) ? plan.Services.SelectMany(service => service.Profiles).Distinct(StringComparer.Ordinal)
        : arguments.Has(Arguments.Images) ? plan.Services.Where(service => service.Enabled).Select(service => service.Launch.Image).Distinct(StringComparer.Ordinal)
        : arguments.Has(Arguments.Volumes) ? plan.Volumes.Select(volume => volume.Key)
        : arguments.Has(Arguments.Networks) ? plan.Networks.Select(network => network.Key)
        : arguments.Has(Arguments.Models) ? []
        : arguments.Has(Arguments.EnvironmentOption) ? plan.Variables.Where(variable => variable.Set).Select(variable => $"{variable.Name}={variable.Value}")
        : arguments.IsGiven(Arguments.HashOption) ? HashesOf(plan)
        : arguments.Has(Arguments.Variables) ? plan.Variables.Select(variable => $"{variable.Name}={variable.Value}")
        : null;

    /// <summary>
    /// Nothing is done, and what would be is said: Compose's <c>--dry-run</c>.
    /// Taken by every command that changes something, before it changes it:
    /// an option that makes a command harmless cannot be one that is let go
    /// by unheeded.
    /// </summary>
    private bool DryRun(IEnumerable<string> would)
    {
        if (!arguments.Has(Arguments.DryRun))
        {
            return false;
        }

        foreach (var line in would)
        {
            Terminal.Line($"{Terminal.Tint("DRY-RUN", Terminal.Gray)}  {line}");
        }

        return true;
    }

    /// <summary>
    /// The project was last saved from another file, and this one is about to
    /// take its place: two files that give themselves the same name are one
    /// project, and the second one's up leaves the first one's other services
    /// behind. Said, and asked on a terminal; --yes answers it, and without a
    /// terminal to ask on nothing else does. A dry run only says it.
    /// </summary>
    private bool Replaces(ProjectPreview preview, string former)
    {
        var left = preview.Orphans.Count > 0
            ? $", and the containers of services it does not have are left over ({string.Join(", ", preview.Orphans)})"
            : "";
        var said = $"Project {preview.Name} was last saved from {former}. This file takes its place{left}.";
        if (arguments.Has(Arguments.Yes) || arguments.Has(Arguments.DryRun))
        {
            Terminal.Danger(said);
            return true;
        }

        if (Terminal.Ask(said, "Replace it?"))
        {
            return true;
        }

        Terminal.Error(Terminal.CanAsk ? "Not replaced: nothing was done." : "Nothing was done: --yes replaces it.");
        return false;
    }

    /// <summary>How many lines have the verdict, in the verdict's colour when there are any.</summary>
    private static string Counted(ComposePlan plan, string verdict) =>
        plan.Lines.Count(line => line.Verdict == verdict) is > 0 and var some ? Terminal.Tint($"{some}", Tone(verdict), onError: true) : "0";

    /// <summary>What is said of a line beside it; nothing for one taken as written.</summary>
    private static string Remark(ComposeLine line)
    {
        var verdict = line.Verdict switch
        {
            ComposeLine.Converted => "converted",
            ComposeLine.Unsupported => "NOT SUPPORTED",
            ComposeLine.NotNeeded => "not needed",
            ComposeLine.Warning => "warning",
            _ => "",
        };
        return verdict.Length > 0 && line.Note.Length > 0 ? $"{verdict}: {line.Note}" : verdict + line.Note;
    }

    /// <summary>A verdict's colour, the one the Compose window gives it: taken green, changed or doubtful yellow, not given red.</summary>
    private static string Tone(string verdict) => verdict switch
    {
        ComposeLine.Converted or ComposeLine.Warning => Terminal.Yellow,
        ComposeLine.Unsupported => Terminal.Red,
        ComposeLine.NotNeeded => Terminal.Gray,
        _ => Terminal.Green,
    };

    /// <summary>A line of the file as an editor shows it: its key in a colour, a comment in grey.</summary>
    private static string Written(string text)
    {
        if (Keyed().Match(text) is { Success: true } keyed)
        {
            return keyed.Groups["lead"].Value + Terminal.Tint(keyed.Groups["key"].Value, Terminal.Cyan) + keyed.Groups["rest"].Value;
        }

        return text.TrimStart().StartsWith('#') ? Terminal.Tint(text, Terminal.Gray) : text;
    }

    /// <summary><c>key:</c> at the start of a line, after its indent and a list's dash: a key is followed by a space or by the line's end, which a port or an address is not.</summary>
    [GeneratedRegex(@"^(?<lead>\s*(?:- )?)(?<key>[A-Za-z_][\w.-]*)(?<rest>:(?:\s.*)?)$")]
    private static partial Regex Keyed();

    /// <summary>
    /// The images the file's services are built from, built and nothing else
    /// made: a job of the agent, followed line by line as an up is.
    /// </summary>
    private async Task<int> BuildAsync()
    {
        var (request, plan) = await _file.ReadAsync(Stop, send: !arguments.Has(Arguments.DryRun));
        foreach (var doubt in plan.Warnings)
        {
            Terminal.Warning(doubt);
        }

        if (DryRun(Built(plan).Keys.Select(image => $"would build image {image}")))
        {
            return Program.Ok;
        }

        var build = new ProjectBuildRequest(request, NoCache: arguments.Has(Arguments.NoCache), Pull: arguments.Has(Arguments.Pull), Args: Assigned(Arguments.BuildArg));
        var ended = await new JobFollower(Api, interrupt, Built(plan)).FollowAsync(await Api.BuildProjectAsync(build, Stop));
        foreach (var image in ended == Program.Ok && arguments.Has(Arguments.PushOption) ? Built(plan).Keys.ToList() : [])
        {
            await PushedAsync(image);
        }

        return ended;
    }

    /// <summary>Each service named with <c>--hash</c>, or all of them (<c>*</c>), with what it was read as in a few characters.</summary>
    private IEnumerable<string> HashesOf(ComposePlan plan)
    {
        var asked = arguments.Last(Arguments.HashOption).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return (plan.Hashes ?? new Dictionary<string, string>()).Where(hash => asked.Contains("*") || asked.Contains(hash.Key)).Select(hash => $"{hash.Key} {hash.Value}");
    }

    /// <summary>The service each image the file builds is for, by the image's name: what a build's lines are said by.</summary>
    private static Dictionary<string, string> Built(ComposePlan plan) =>
        plan.Services
            .Where(service => service.Enabled && service.Build is not null)
            .GroupBy(service => service.Launch.Image, StringComparer.Ordinal)
            .ToDictionary(image => image.Key, image => image.First().Name, StringComparer.Ordinal);

    /// <summary>
    /// The file saved as a project and brought up, as the Compose window's
    /// Run does: a job of the agent, followed here line by line until it
    /// ends. What the file asks for and will not get is said first.
    /// </summary>
    private async Task<int> UpAsync()
    {
        var (request, plan) = await _file.ReadAsync(Stop, send: !arguments.Has(Arguments.DryRun));
        foreach (var lost in plan.Unsupported)
        {
            Terminal.Lost(lost);
        }

        foreach (var doubt in plan.Warnings)
        {
            Terminal.Warning(doubt);
        }

        var attached = AttachedServices.Of(arguments, plan);

        // An up brings services up beside the ones the project already has: what it takes is added
        // to what the project is kept with, so `up web` and then `up` leave it kept with both.
        var up = new ProjectUpRequest(request, Start: !arguments.Has(Arguments.NoStart) && arguments.Command != "create", RemoveOrphans: arguments.Has(Arguments.RemoveOrphans), AddServices: true, Build: WhatToBuild,
            ForceRecreate: arguments.Has(Arguments.ForceRecreate), Timeout: arguments.Seconds(Arguments.TimeoutOption),
            NoRecreate: arguments.Has(Arguments.NoRecreate) || arguments.Command == "scale", Scale: arguments.Scales, Pull: PullPolicy, RecreateDependencies: arguments.Has(Arguments.AlwaysRecreateDeps));
        if (arguments.Scales.Keys.FirstOrDefault(name => plan.Services.All(service => service.Name != name)) is { } unknown)
        {
            throw new CommandFailed($"The file has no service '{unknown}' to scale.");
        }

        var preview = await Api.PreviewProjectAsync(up, Stop);
        if (up.Build != ProjectUpRequest.BuildAll && preview.NotBuilt is null && Built(plan).Count > 0)
        {
            throw new CommandFailed($"The agent at {agent.Address} is older than this wslc-compose and builds every image at every up. Update the agent, or say --build to have them built.");
        }

        if (preview.FormerFile is { } former)
        {
            if (!Replaces(preview, former))
            {
                return Program.Failed;
            }

            // Said yes to: the agent takes a save from another file only when it is told so.
            up = up with { ReplaceFile = true };
        }

        if (preview.Edited is { Count: > 0 } edited)
        {
            Terminal.Warning($"Changed by hand since the file made them, and recreated now as the file says ({string.Join(", ", edited)}): what was changed in them is lost, the names they are published on apart.");
        }

        if (preview.Orphans.Count > 0 && !up.RemoveOrphans)
        {
            Terminal.Warning($"{preview.Name} has containers whose service the file no longer has ({string.Join(", ", preview.Orphans)}). --remove-orphans removes them.");
        }

        foreach (var service in preview.NotBuilt ?? [])
        {
            Terminal.Aside($"{service}: image already there, not built.{(arguments.Has(Arguments.NoBuild) ? "" : " --build builds it again.")}");
        }

        if (DryRun(
            [
                .. preview.Networks.Select(network => $"would create network {network}"),
                .. preview.Volumes.Select(volume => $"would create volume {volume}"),
                .. preview.Builds.Select(image => $"would build image {image}"),
                .. preview.Create.Select(container => $"would create {(up.Start ? "and start " : "")}container {container}"),
                .. preview.Recreate.Select(container => $"would recreate container {container}"),
                .. (preview.Remove ?? []).Select(container => $"would remove container {container}"),
                .. preview.Keep.Select(container => $"would leave container {container} as it is"),
                .. (up.RemoveOrphans ? preview.Orphans : []).Select(container => $"would remove container {container}"),
            ]))
        {
            return Program.Ok;
        }

        // What the containers wrote before this up is not this up's to show.
        var began = preview.Exists && up.Start && !arguments.Has(Arguments.Detach) ? await LastWrittenAsync(preview.Name) : "";
        var ended = await new JobFollower(Api, interrupt, Built(plan)).FollowAsync(await Api.StartProjectAsync(up, Stop));

        // Detached, or with nothing started, or cancelled: it comes back here. Otherwise it stays
        // with the containers it brought up, as Compose's up does, showing what they write; and
        // when not all of them came up, with the ones that did, since those are running and worth
        // watching, and the command still ends as the failure it was.
        if (up.Start && ended == Program.Ok && arguments.Has(Arguments.Wait))
        {
            return await new ServiceWait(Api, Stop).ForAsync(preview.Name, plan, arguments.Seconds(Arguments.WaitTimeout));
        }

        if (!up.Start || arguments.Command == "scale" || arguments.Has(Arguments.Detach) || arguments.Has(Arguments.Wait) || ended == Program.Interrupted)
        {
            return ended;
        }

        if (ended == Program.Ok && arguments.Has(Arguments.WatchOption))
        {
            // Beside the logs: why it could not go on is said there.
            _ = Watch(preview.Name, plan).ContinueWith(watch => Terminal.Error(watch.Exception!.InnerException!.Message), TaskContinuationOptions.OnlyOnFaulted);
        }

        return ended == Program.Ok || (await TakenAsync(preview.Name, whole: false)).Any(member => member.Running)
            ? await AttachedAsync(preview.Name, attached, began, ended)
            : ended;
    }

    /// <summary>
    /// When the project's containers wrote last, by the stamp of the line:
    /// their clock is WSL's, which can be seconds away from Windows', so a
    /// moment of this one's would hide lines or show old ones. Why one could
    /// not start is the agent's line, stamped by Windows, and does not count.
    /// </summary>
    private async Task<string> LastWrittenAsync(string project) =>
        (await Api.GetProjectLogsAsync(project, tail: 1, cancellationToken: Stop)).Lines
            .Where(line => !line.Text.StartsWith("The container could not start: ", StringComparison.Ordinal))
            .Select(line => line.Time).Max(StringComparer.Ordinal) ?? "";

    /// <summary>The images an up builds: the ones that are not there, every one with <c>--build</c>, none with <c>--no-build</c>.</summary>
    private string WhatToBuild =>
        arguments.Has(Arguments.BuildImages) || arguments.Last(Arguments.Pull) == "build" ? ProjectUpRequest.BuildAll
        : arguments.Has(Arguments.NoBuild) ? ProjectUpRequest.BuildNone
        : ProjectUpRequest.BuildMissing;

    /// <summary>
    /// An up that was not detached: the logs of the services it brought up
    /// (<paramref name="attached"/>, <see cref="AttachedServices"/>), from the
    /// moment it began and as they are written, until they have all ended or
    /// Ctrl+C, which stops them, as it does under Compose (a second one
    /// leaves them as they are and comes back). <paramref name="ended"/>
    /// is how the up itself went, which is how the command ends when the
    /// containers end by themselves: an up that left one of them down is
    /// still a failure after the others have been watched.
    /// </summary>
    private async Task<int> AttachedAsync(string project, IReadOnlyList<string>? attached, string since, int ended)
    {
        var stream = Stream(project, attached, await Api.GetProjectContainersAsync(project, Stop));
        Terminal.Aside(ended == Program.Ok
            ? "Attached to the logs. Ctrl+C stops the containers; up -d comes back at once and leaves them running."
            : "Not all of them came up. Attached to the logs of the ones that did. Ctrl+C stops them.");
        interrupt.TakeNext(() => Volatile.Write(ref _stopAsked, 1));
        await stream.ReadAsync(0, Stop, since);
        int? aborted = null;
        await stream.FollowAsync(async () =>
        {
            if (Volatile.Read(ref _stopAsked) == 1 || !(await TakenAsync(project, whole: false)).Any(member => member.Running))
            {
                return true;
            }

            aborted = await AbortedAsync(project);
            return aborted is not null;
        }, Stop);
        if (Volatile.Read(ref _stopAsked) == 0 && aborted is null)
        {
            // All of them ended by themselves: the code asked for is still one of theirs.
            return await CodeFromAsync(project) ?? ended;
        }

        Terminal.Warning(aborted is null ? "Stopping…" : "Aborting on container exit…");
        if (arguments.Services.Count > 0)
        {
            await ServicesVerbAsync(project, "stop", "Stopped", whole: false);
        }
        else
        {
            Said(await Api.ProjectVerbAsync(project, "stop", Stop, arguments.Seconds(Arguments.TimeoutOption)), "Stopped");
        }

        return aborted is null ? Program.Interrupted : await CodeFromAsync(project) ?? aborted.Value;
    }

    /// <summary>With <c>--abort-on-container-exit</c>, <c>--abort-on-container-failure</c> or <c>--exit-code-from</c>: the code of the first container that ended, which ends the rest; null while there is none.</summary>
    private async Task<int?> AbortedAsync(string project)
    {
        var onFailure = arguments.Has(Arguments.AbortOnFailure);
        if (!onFailure && !arguments.Has(Arguments.AbortOnExit) && !arguments.IsGiven(Arguments.ExitCodeFrom))
        {
            return null;
        }

        var ended = (await Api.GetContainersAsync(cancellationToken: Stop, stats: false)).Containers
            .FirstOrDefault(container => container.Project == project && container.OneOff.Length == 0 && container.State == "exited" && (!onFailure || container.ExitCode is not (null or 0))
                && (arguments.Services.Count == 0 || arguments.Services.Contains(container.Service, StringComparer.Ordinal)));
        return ended is null ? null : ended.ExitCode ?? 0;
    }

    /// <summary>The code the service of <c>--exit-code-from</c> ended with; null when none was named.</summary>
    private async Task<int?> CodeFromAsync(string project) =>
        arguments.Last(Arguments.ExitCodeFrom) is { Length: > 0 } service
            ? (await Api.GetContainersAsync(cancellationToken: Stop, stats: false)).Containers.FirstOrDefault(container => container.Project == project && container.Service == service)?.ExitCode ?? 0
            : null;

    /// <summary>Follows the files of the services, each rebuilt with an up of it alone.</summary>
    private Task Watch(string project, ComposePlan plan) =>
        new ServiceWatch(Api, project, _file.Here, service => RebuildAsync(service), Stop).FollowAsync(
            [.. plan.Services.Where(service => service.Enabled && service.Watch is { Count: > 0 })]);

    private async Task RebuildAsync(string service)
    {
        var (request, plan) = await _file.ReadAsync(Stop, send: true);
        var up = new ProjectUpRequest(request with { Services = [service], NoDependencies = true }, Start: true, AddServices: true, ReplaceFile: true);
        var job = await Api.StartProjectAsync(up, Stop);
        while (job.State == ProjectJob.Running)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), Stop);
            try
            {
                job = await Api.GetProjectJobAsync(job.Id, Stop);
            }
            catch (AgentApiException ex) when (ex.StatusCode == 404)
            {
                // Forgotten a moment after it went well.
                break;
            }
        }

        if (job.State is ProjectJob.Failed or ProjectJob.Cancelled)
        {
            throw new CommandFailed(job.Error.Length > 0 ? job.Error : $"{plan.Name}: {job.State}");
        }

        Terminal.Done($"{service}: rebuilt");
    }

    /// <summary><c>watch</c>: the services brought up first, unless told not to, and then their files followed until Ctrl+C.</summary>
    private async Task<int> WatchAsync()
    {
        var (request, plan) = await _file.ReadAsync(Stop, send: true);
        if (plan.Services.All(service => !service.Enabled || service.Watch is not { Count: > 0 }))
        {
            throw new CommandFailed("None of the selected services is configured for watch: they have no develop.watch in the file.");
        }

        if (!arguments.Has(Arguments.NoUp))
        {
            var ended = await new JobFollower(Api, interrupt, Built(plan)).FollowAsync(await Api.StartProjectAsync(new ProjectUpRequest(request, Start: true, AddServices: true), Stop));
            if (ended != Program.Ok)
            {
                return ended;
            }
        }

        await Watch(plan.Name, plan);
        return Program.Ok;
    }

    /// <summary>Set by the Ctrl+C that ends an attached up: its containers are to be stopped.</summary>
    private int _stopAsked;

    /// <summary>
    /// The project's containers this command is about: of the services
    /// named, or all of them. A name the project has no container of is
    /// refused, unless less than the whole of them will do
    /// (<paramref name="whole"/> false): after an up that did not make them
    /// all, the ones there are.
    /// </summary>
    private async Task<List<ProjectMember>> TakenAsync(string project, bool whole = true)
    {
        var members = await Api.GetProjectContainersAsync(project, Stop);
        if (whole && arguments.Services.FirstOrDefault(name => members.All(member => member.Service != name)) is { } missing)
        {
            throw new CommandFailed($"Project {project} has no container of service '{missing}'. Its services with one: {string.Join(", ", members.Select(member => member.Service))}.");
        }

        return [.. members.Where(member => arguments.Services.Count == 0 || arguments.Services.Contains(member.Service, StringComparer.Ordinal))];
    }

    /// <summary>The logs of the services given, ready to be read: each line said by its container unless asked otherwise, in a column as wide as the longest name.</summary>
    private ProjectLogStream Stream(string project, IReadOnlyList<string>? services, IEnumerable<ProjectMember> members, Func<ProjectLogLine, bool>? shown = null)
    {
        var stream = new ProjectLogStream(Api, project, services, prefix: !arguments.Has(Arguments.NoLogPrefix), timestamps: arguments.Has(Arguments.Timestamps), shown);
        stream.Names(members.Where(member => services is { Count: 0 } || services?.Contains(member.Service, StringComparer.Ordinal) == true).Select(member => member.Name));
        return stream;
    }

    /// <summary>
    /// The project's logs, or those of the services named: what there is,
    /// the last lines of each container when a tail is asked for, and with
    /// <c>--follow</c> what is written from then on, until Ctrl+C.
    /// </summary>
    private async Task<int> LogsAsync()
    {
        var project = await _file.ProjectNameAsync(Stop);
        var members = await TakenAsync(project);
        var until = arguments.IsGiven(Arguments.Until) ? Moment.Of(arguments.Last(Arguments.Until)) : (DateTimeOffset?)null;
        var last = until is null ? "" : Moment.Stamp(arguments.Last(Arguments.Until));
        var named = arguments.Number(Arguments.IndexOption) is { } index ? members.Where(member => member.Number == index).Select(member => member.Name).ToHashSet(StringComparer.Ordinal) : null;
        var stream = Stream(project, arguments.Services, members, line => (last.Length == 0 || string.CompareOrdinal(line.Time, last) <= 0) && named?.Contains(line.Container) != false);
        await stream.ReadAsync(arguments.Tail, Stop, Moment.Stamp(arguments.Since));
        if (arguments.Has(Arguments.Follow))
        {
            await stream.FollowAsync(() => Task.FromResult(until <= DateTimeOffset.Now), Stop);
        }

        return Program.Ok;
    }

    private async Task<int> DownAsync()
    {
        var (project, file) = await _file.ProjectAsync(Stop);
        // An older agent would remove what was only asked about, or a run's container, at work as it may be.
        if (agent.ApiLevel < DownAsCompose && (arguments.Has(Arguments.DryRun) || arguments.Services.Count > 0
            || (!arguments.Has(Arguments.RemoveOrphans) && (await OfProjectAsync(project, oneOffs: true)).Any(container => container.OneOff.Length > 0))))
        {
            throw new CommandFailed($"The agent at {agent.Address} is older than this wslc-compose and would remove more than this asks for. Update the agent.");
        }

        // Stopped before they are removed, as Compose does: what they run ends as it should, and is not killed.
        var down = new ProjectDownRequest(arguments.Has(Arguments.Volumes), Stop: true, arguments.Seconds(Arguments.TimeoutOption), arguments.Services, arguments.Last(Arguments.Rmi),
            RemoveOrphans: arguments.Has(Arguments.RemoveOrphans), DryRun: arguments.Has(Arguments.DryRun), File: file);
        var removed = await Api.DownProjectAsync(project, down, Stop);
        if (DryRun(removed.Done.Select(what => $"would remove {(what.Contains(' ') ? what : $"container {what}")}")))
        {
            return Program.Ok;
        }

        Said(removed, "Removed");
        foreach (var note in removed.Notes ?? [])
        {
            Terminal.Warning(note);
        }

        return Program.Ok;
    }

    private async Task<int> VerbAsync(string verb, string done)
    {
        var project = await _file.ProjectNameAsync(Stop);
        if (arguments.Has(Arguments.DryRun))
        {
            // The containers the verb would go through: of the services named, or all of them.
            var members = await Api.GetProjectContainersAsync(project, Stop);
            DryRun(members
                .Where(member => arguments.Services.Count == 0 || arguments.Services.Contains(member.Service, StringComparer.Ordinal))
                .Select(member => $"would {verb} container {member.Name}"));
            return Program.Ok;
        }

        if (arguments.Services.Count > 0)
        {
            await ServicesVerbAsync(project, verb, done);
        }
        else
        {
            Said(await Api.ProjectVerbAsync(project, verb, Stop, arguments.Seconds(Arguments.TimeoutOption)), done);
        }

        if (!arguments.Has(Arguments.Wait))
        {
            return Program.Ok;
        }

        var plan = (await _file.ReadAsync(Stop)).Plan;
        return await new ServiceWait(Api, Stop).ForAsync(project, plan with
        {
            Services = [.. plan.Services.Where(service => arguments.Services.Count == 0 || arguments.Services.Contains(service.Name, StringComparer.Ordinal)).Select(service => arguments.Services.Count == 0 ? service : service with { Enabled = true })],
        }, arguments.Seconds(Arguments.WaitTimeout));
    }

    /// <summary>
    /// The verb on the containers of the services named, and no other: each
    /// with its own verb, in the order the project's services start in, the
    /// other way round to stop. The agent's rules stand as for any container:
    /// one whose service depends on a stopped one is not started, and says
    /// which.
    /// </summary>
    private async Task<int> ServicesVerbAsync(string project, string verb, string done, bool whole = true)
    {
        var asked = await TakenAsync(project, whole);
        var timeout = arguments.Seconds(Arguments.TimeoutOption);
        foreach (var member in verb == "stop" ? Enumerable.Reverse(asked) : asked)
        {
            await (verb switch
            {
                "start" => Api.StartContainerAsync(member.Id, Stop),
                "stop" => Api.StopContainerAsync(member.Id, Stop, timeout),
                _ => Api.RestartContainerAsync(member.Id, Stop, timeout),
            });
            Terminal.Done($"{done} {member.Name}");
        }

        return Program.Ok;
    }

    private static void Said(ProjectResult result, string done)
    {
        if (result.Done.Count == 0)
        {
            Terminal.Line($"{result.Name}: nothing to do.");
        }

        foreach (var item in result.Done)
        {
            Terminal.Done($"{done} {item}");
        }
    }

    /// <summary>Whether a list shows the container: the ones that are up, and with <c>--all</c> every one. One paused or being restarted is up, as Compose counts it.</summary>
    private bool IsListed(ContainerSummary container) => arguments.Has(Arguments.All) || IsUp(container);

    private static bool IsUp(ContainerSummary container) => container.State is "running" or "paused" or "restarting";

    /// <summary>A container as a template of <c>ps</c> names what it has.</summary>
    private static Dictionary<string, object?> Fields(ContainerSummary container) => new(StringComparer.Ordinal)
    {
        ["ID"] = container.Id, ["Name"] = container.Name, ["Names"] = container.Name, ["Image"] = container.Image, ["Command"] = container.Command, ["Project"] = container.Project,
        ["Service"] = ServiceOf(container), ["CreatedAt"] = container.CreatedAt, ["RunningFor"] = container.RunningFor, ["State"] = container.State, ["Status"] = container.Status,
        ["Health"] = container.HealthStatus, ["ExitCode"] = (long)(container.ExitCode ?? 0), ["Ports"] = string.Join(", ", container.Ports), ["Networks"] = container.Networks, ["Size"] = container.Size,
    };

    private async Task<int> PsAsync()
    {
        const int Status = 3;
        var project = await _file.ProjectNameAsync(Stop);
        // A status asked for is looked for among all of them; the ones a run made are listed with the stopped ones.
        var statuses = arguments.Values(Arguments.Status).Concat(Filtered("status")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var containers = (await OfProjectAsync(project, oneOffs: arguments.Has(Arguments.All)))
            .Where(container => statuses.Count > 0 ? statuses.Contains(container.State) : IsListed(container))
            .ToList();
        if (arguments.Has(Arguments.Quiet) || arguments.Has(Arguments.ServiceNames))
        {
            // Compose's two bare lists, for a script to read: the containers' ids, or the services that have one.
            foreach (var line in arguments.Has(Arguments.Quiet)
                ? containers.Select(container => container.Id)
                : containers.Select(ServiceOf).Distinct(StringComparer.Ordinal))
            {
                Terminal.Line(line);
            }

            return Program.Ok;
        }

        if (OutputTemplate.Is(arguments.Format))
        {
            OutputTemplate.Write(arguments.Format, [.. containers.Select(Fields)]);
            return Program.Ok;
        }

        if (Json())
        {
            // A line a container, as Compose prints them.
            foreach (var container in containers)
            {
                Terminal.Line(JsonSerializer.Serialize(new
                {
                    ID = container.Id,
                    container.Name,
                    container.Image,
                    Service = ServiceOf(container),
                    container.Project,
                    container.State,
                    container.Status,
                    Ports = string.Join(", ", container.Ports),
                }));
            }

            return Program.Ok;
        }

        Table.Write(
            ["NAME", "IMAGE", "SERVICE", "STATUS", "PORTS"],
            [.. containers.Select(container => new[]
            {
                container.Name,
                container.Image,
                ServiceOf(container),
                container.Status.Length > 0 ? container.Status : container.State,
                string.Join(", ", container.Ports),
            })],
            (row, column) => column != Status ? "" : containers[row].IsRunning ? Terminal.Green : Terminal.Gray);
        return Program.Ok;
    }

    /// <summary>
    /// The projects with a container that is up, or all of them with
    /// <c>--all</c>, each with how many of the containers listed are in each state,
    /// the running ones first: green with all of them running, grey with
    /// none, yellow with some, as the line round a project is on the page.
    /// </summary>
    private async Task<int> LsAsync()
    {
        const int Status = 1;
        var names = Filtered("name");
        var projects = (await Api.GetContainersAsync(cancellationToken: Stop, stats: false)).Containers
            .Where(container => container.Project.Length > 0 && IsListed(container) && (names.Count == 0 || names.Any(name => container.Project.Contains(name, StringComparison.Ordinal))))
            .GroupBy(container => container.Project, StringComparer.Ordinal)
            .OrderBy(project => project.Key, StringComparer.Ordinal)
            .ToList();
        if (arguments.Has(Arguments.Quiet))
        {
            foreach (var project in projects)
            {
                Terminal.Line(project.Key);
            }

            return Program.Ok;
        }

        if (Json())
        {
            Terminal.Line(JsonSerializer.Serialize(projects.Select(project => new { Name = project.Key, Status = States(project) })));
            return Program.Ok;
        }

        Table.Write(
            ["NAME", "STATUS"],
            [.. projects.Select(project => new[] { project.Key, States(project) })],
            (row, column) => column != Status ? ""
                : projects[row].All(container => container.IsRunning) ? Terminal.Green
                : projects[row].Any(container => container.IsRunning) ? Terminal.Yellow
                : Terminal.Gray);
        return Program.Ok;
    }

    /// <summary>How many of a project's containers are in each state, the running ones first: <c>running(2), exited(1)</c>.</summary>
    private static string States(IEnumerable<ContainerSummary> project) =>
        string.Join(", ", project
            .GroupBy(container => container.State, StringComparer.Ordinal)
            .OrderByDescending(state => state.Key == "running")
            .ThenBy(state => state.Key, StringComparer.Ordinal)
            .Select(state => $"{state.Key}({state.Count()})"));

    /// <summary>The values of <c>--filter KEY=value</c>; another key than the one the command has is refused.</summary>
    private List<string> Filtered(string key) =>
        [.. arguments.Values(Arguments.Filter).Select(filter => filter.StartsWith($"{key}=", StringComparison.Ordinal)
            ? filter[(key.Length + 1)..]
            : throw new UsageException($"{arguments.Command} filters by {key}=…, not by '{filter}'."))];

    /// <summary>The list is asked for as JSON. A template, which Compose's <c>--format</c> takes too, was refused before.</summary>
    private bool Json() => arguments.Format == "json";

    private async Task<int> VersionAsync()
    {
        if (arguments.Has(Arguments.Short))
        {
            Terminal.Line(Program.Version);
            return Program.Ok;
        }

        if (Json())
        {
            Terminal.Line(JsonSerializer.Serialize(new { version = Program.Version }));
            return Program.Ok;
        }

        Terminal.Line($"wslc-compose {Program.Version}");
        var health = await Api.GetHealthAsync(Stop);
        Terminal.Line($"WSLC AI Agent {health?.Version ?? "unknown"} at {agent.Address}");
        return Program.Ok;
    }
}
