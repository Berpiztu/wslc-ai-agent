using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WslcAgent.ApiClient.Contracts;
using WslcAgent.Mcp;
using WslcAgent.Server.Containers;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Projects;

/// <summary>
/// Brings a Compose file up as a project: its networks and volumes, the
/// images it builds, then a container a service, in the order they depend on
/// each other, each marked as the project's. Asked again for a project that
/// exists, it applies the file to what is there: a service that did not
/// change is left alone, one that did is recreated through the container's
/// own recreate (rehearsed first, the old one put back if the new one does
/// not start), a new one is created, and a container whose service left the
/// file is removed only when the caller said so. Asked for the images alone
/// (<see cref="StartBuildAsync"/>), it builds the ones the file's services
/// are built from and makes nothing else. It runs as a job of the
/// agent: the caller gets its id at once and asks how it goes. A container it
/// makes is a Run of its own (<see cref="ContainerLaunches"/>), so the
/// Containers table shows each one on its way, with its image's pull, its
/// cancel, and, failed, its row kept with its settings to open in the form.
/// The project is a row of that table too, the one its containers stand
/// under: while it is being saved, and for as long as a failure of it has not
/// been dismissed, that row says how far the save has got and opens its log,
/// which holds every step and what the builds printed. The log is read in the view a container's logs are read in, which
/// colours a line by the time and the level it starts with: the job's own
/// lines are written so, and what <c>wslc</c> prints is kept as printed.
/// </summary>
public sealed class ProjectRunner(
    IProjectService projects,
    IContainerService containers,
    INetworkService networks,
    IVolumeService volumes,
    ContainerLaunches launches,
    WslcEvents events,
    IWslcRunner wslc,
    ProjectStore store,
    Publishing.PublishingService publishing,
    ProjectContexts contexts,
    Images.ImageSecurity security,
    ProjectGaps gaps,
    Images.PatchedServices patched,
    ILogger<ProjectRunner> logger)
{
    /// <summary>What a project's row says in the Image column: it is no container's image.</summary>
    public const string RowImage = "Compose project";

    private const int MaxLines = 2000;
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LaunchPoll = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan HealthShownWithin = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan KeepDone = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan KeepCancelled = TimeSpan.FromSeconds(45);

    private readonly ConcurrentDictionary<string, Job> _jobs = new();

    /// <summary>What saving the file would do, with nothing done: what the question before the save is made of.</summary>
    public async Task<ProjectPreview> PreviewAsync(ProjectUpRequest request, CancellationToken cancellationToken = default)
    {
        var plan = await projects.PlanAsync(request.File, cancellationToken);
        var state = await StateAsync(plan, cancellationToken);
        var services = plan.Services.Where(service => service.Enabled).ToList();
        var builds = await ToBuildAsync(services, request.Build, cancellationToken);
        var notes = new List<string>();
        var images = await PatchesAsync(plan, (_, text) => notes.Add(text), settle: false, cancellationToken);

        // As things stand now: an image the save itself builds is not built yet, so a container it
        // will recreate for that is still listed as left alone here, and said when the save gets to it.
        var stale = new HashSet<string>(StringComparer.Ordinal);
        foreach (var service in services)
        {
            if (state.Containers.TryGetValue(service.Name, out var made)
                && (Forced(request, service.Name) || await ImageChangedAsync(made, images.GetValueOrDefault(service.Name, service.Launch.Image), cancellationToken)))
            {
                stale.Add(service.Name);
            }
        }

        return new ProjectPreview(
            plan.Name,
            state.Containers.Count > 0,
            [.. services.Where(service => IsMade(request, service) && !state.Containers.ContainsKey(service.Name)).Select(service => service.Launch.Name), .. NewReplicas(request, services, state).Select(replica => replica.Name)],
            services.Where(service => state.Containers.TryGetValue(service.Name, out var existing) && IsMade(request, service) && !request.NoRecreate && (Changed(existing, service) || stale.Contains(service.Name))).Select(service => service.Launch.Name).ToList(),
            services.Where(service => state.Containers.TryGetValue(service.Name, out var existing) && IsMade(request, service) && (request.NoRecreate || (!Changed(existing, service) && !stale.Contains(service.Name)))).Select(service => service.Launch.Name).ToList(),
            Orphans(state, plan).Select(orphan => orphan.Name).ToList(),
            plan.Networks.Where(network => !network.External && !state.Networks.Contains(network.Name)).Select(network => network.Name).ToList(),
            plan.Volumes.Where(volume => !volume.External && !state.Volumes.Contains(volume.Name)).Select(volume => volume.Name).ToList(),
            builds.Select(service => service.Launch.Image).ToList(),
            plan.Unsupported,
            [.. plan.Warnings, .. notes],
            // The mark of what it was made from is written by a save and by nothing else: a container
            // of the project without it was recreated since, by hand.
            services.Where(service => state.Containers.TryGetValue(service.Name, out var existing) && existing.Config.Length == 0).Select(service => service.Launch.Name).ToList(),
            // External to the project and not on the machine: the save would stop at the first of them.
            [
                .. plan.Networks.Where(network => network.External && !state.Networks.Contains(network.Name)).Select(network => $"network {network.Name}"),
                .. plan.Volumes.Where(volume => volume.External && !state.Volumes.Contains(volume.Name)).Select(volume => $"volume {volume.Name}"),
            ],
            FormerFile(plan, request.File),
            services.Where(service => service.Build is not null).Except(builds).Select(service => service.Name).ToList(),
            Surplus(request, services, state).Select(extra => extra.Name).ToList());
    }

    /// <summary>How many containers the save leaves of a service: one, unless it says another number.</summary>
    private static int Wanted(ProjectUpRequest request, ComposeService service) => request.Scale?.TryGetValue(service.Name, out var number) == true ? number : 1;

    /// <summary>The service gets its first container: not the one a run is of, nor one asked for none of.</summary>
    private static bool IsMade(ProjectUpRequest request, ComposeService service) => service.Name != request.Without && Wanted(request, service) > 0;

    /// <summary>The containers from the second on that are asked for and are not there.</summary>
    private static List<(ComposeService Service, int Number, string Name)> NewReplicas(ProjectUpRequest request, IEnumerable<ComposeService> services, State state) =>
        [.. from service in services.Where(service => service.Name != request.Without)
            from number in Enumerable.Range(2, Math.Max(0, Wanted(request, service) - 1))
            where !state.Replicas.Any(replica => replica.Service == service.Name && replica.Number == number)
            select (service, number, ReplicaName(service, number))];

    /// <summary>The containers over the number asked for. A run's services are left as they are.</summary>
    private static List<Existing> Surplus(ProjectUpRequest request, IEnumerable<ComposeService> services, State state) =>
        request.Without.Length > 0 ? [] :
        [
            .. from service in services
               from existing in state.Containers.Values.Concat(state.Replicas)
               where existing.Service == service.Name && existing.Number > Wanted(request, service)
               orderby existing.Number descending
               select existing,
        ];

    /// <summary><c>shop-web-2</c>, after the first one's <c>shop-web-1</c>. A service with a name of its own has one container and no more, as under Compose.</summary>
    private static string ReplicaName(ComposeService service, int number) =>
        service.Launch.Name.EndsWith($"-{service.Name}-1", StringComparison.Ordinal)
            ? $"{service.Launch.Name[..^1]}{number}"
            : throw new ArgumentException($"{service.Name} has a container_name of its own ({service.Launch.Name}), so there can be only one of it.");

    /// <summary>Whether the service's container is recreated though nothing of it changed: asked for, and the service is one of those named, or none was; or it is one they depend on, and those were asked for.</summary>
    internal static bool Forced(ProjectUpRequest request, string service) =>
        request.File.Services is { Count: > 0 } named && !named.Contains(service, StringComparer.Ordinal) ? request.RecreateDependencies : request.ForceRecreate;

    /// <summary>
    /// The services whose image a save builds, of those with a <c>build</c>,
    /// as it was asked (<see cref="ProjectUpRequest.Build"/>). Asked to build
    /// none, an image that is not on the machine refuses the save: its
    /// service has nothing to run.
    /// </summary>
    private async Task<List<ComposeService>> ToBuildAsync(IEnumerable<ComposeService> services, string asked, CancellationToken cancellationToken)
    {
        if (asked is not (ProjectUpRequest.BuildAll or ProjectUpRequest.BuildMissing or ProjectUpRequest.BuildNone))
        {
            throw new ArgumentException($"build is '{ProjectUpRequest.BuildMissing}', '{ProjectUpRequest.BuildNone}' or left out, not '{asked}'.");
        }

        var built = services.Where(service => service.Build is not null).ToList();
        if (asked == ProjectUpRequest.BuildAll)
        {
            return built;
        }

        var absent = new HashSet<string>(StringComparer.Ordinal);
        foreach (var image in built.Select(service => service.Launch.Image).Distinct(StringComparer.Ordinal))
        {
            if (await IdAsync(image, cancellationToken) is not { Length: > 0 })
            {
                absent.Add(image);
            }
        }

        if (asked == ProjectUpRequest.BuildNone && absent.Count > 0)
        {
            throw new InvalidOperationException($"Not on this machine, and asked not to build: {string.Join(", ", absent)}. Nothing was done.");
        }

        return built.Where(service => absent.Contains(service.Launch.Image)).ToList();
    }

    /// <summary>
    /// The file the project was last saved from, when this save comes from
    /// another: two Compose files that give themselves the same name are one
    /// project, and the second one's save leaves the first one's other
    /// services behind. A file is known by its path, on the machine that sent
    /// it or else on this one; a pasted file has none, and is not compared.
    /// </summary>
    private string? FormerFile(ComposePlan plan, ComposePlanRequest file)
    {
        var now = Origin(file.ClientFile, plan.File);
        var former = FormerFile(store.Read(plan.Name), now);
        if (former is not null)
        {
            logger.LogWarning("project {Project}: saving it from {File} would replace {Former}, the file it was last saved from", plan.Name, now, former);
        }

        return former;
    }

    /// <summary>The kept project's file when <paramref name="now"/> is another; null when either has no path.</summary>
    internal static string? FormerFile(StoredProject? kept, string now)
    {
        var former = kept is null ? "" : Origin(kept.ClientFile, kept.File);
        return former.Length == 0 || now.Length == 0 || string.Equals(former, now, StringComparison.OrdinalIgnoreCase) ? null : former;
    }

    /// <summary>A file's path on the machine that sent it, or else on this one.</summary>
    private static string Origin(string clientFile, string agentFile) => (clientFile.Trim().Length > 0 ? clientFile : agentFile).Trim();

    /// <summary>Starts the save. The file is read first, so one that cannot be read is refused here and no job is begun.</summary>
    public async Task<ProjectJob> StartAsync(ProjectUpRequest request, CancellationToken cancellationToken = default)
    {
        var plan = await projects.PlanAsync(request.File, cancellationToken);

        // Checked here, and not only by the client that asked first: one too old to ask would
        // replace the project's file without a word, and leave its other containers over.
        // A run leaves the project's file as it is.
        if (!request.ReplaceFile && request.Without.Length == 0 && FormerFile(plan, request.File) is { } former)
        {
            throw new InvalidOperationException(
                $"Project {plan.Name} was last saved from {former}, and this file would take its place. Nothing was done. "
                + "Save it again saying it replaces that file: the Compose window and wslc-compose ask for it (wslc-compose up -y), from version 1.6.4.3 on.");
        }

        return Begin(plan, (job, stop) => SaveAsync(job, plan, request, stop));
    }

    /// <summary>
    /// Starts a build of the images the file's services are built from, and
    /// of nothing else: no network, no volume, no container, and the file is
    /// not kept. A job as a save is, with the same row, log and cancel.
    /// </summary>
    public async Task<ProjectJob> StartBuildAsync(ProjectBuildRequest request, CancellationToken cancellationToken = default)
    {
        var plan = await projects.PlanAsync(request.File, cancellationToken);
        return Begin(plan, (job, stop) => BuildsAsync(job, plan, request, stop));
    }

    private ProjectJob Begin(ComposePlan plan, Func<Job, CancellationToken, Task> work)
    {
        var job = new Job(Guid.NewGuid().ToString("N")[..12], plan.Name);
        _jobs[job.Id] = job;
        _ = Task.Run(() => RunAsync(job, plan.Name, work), CancellationToken.None);

        // Its row is new in the Containers table: every client is told to look.
        events.Publish(new ChangeNotice([ChangeNotice.Container]));
        return job.Snapshot();
    }

    public ProjectJob Get(string id) =>
        _jobs.TryGetValue(id, out var job) ? job.Snapshot() : throw new KeyNotFoundException("Unknown project job");

    /// <summary>
    /// The projects being saved, as rows of the Containers table beside the
    /// runs it follows: one saved is listed two seconds more, a cancelled one
    /// 45 seconds so the table says why, and a failed one until it is
    /// dismissed, with its log.
    /// </summary>
    public IReadOnlyList<ContainerLaunch> Rows()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (id, job) in _jobs)
        {
            if (job.State != ProjectJob.Failed && job.FinishedAt is { } finished && now - finished > (job.State == ProjectJob.Done ? KeepDone : KeepCancelled))
            {
                _jobs.TryRemove(new KeyValuePair<string, Job>(id, job));
            }
        }

        return _jobs.Values.Select(job => job.Row()).ToList();
    }

    /// <summary>The id is a project's save, not a container's run: the table's cancel and dismiss are for this runner.</summary>
    public bool Owns(string id) => _jobs.ContainsKey(id);

    /// <summary>Stops the save where it is: what it has made stays, and the run it was waiting on is cancelled with it.</summary>
    public void Cancel(string id)
    {
        if (!_jobs.TryGetValue(id, out var job))
        {
            throw new KeyNotFoundException("Unknown project job");
        }

        job.Cancellation.Cancel();
    }

    /// <summary>Forgets a save that has ended: the row's cross once it failed or was cancelled. One still on its way is not dismissed.</summary>
    public void Dismiss(string id)
    {
        if (!_jobs.TryGetValue(id, out var job))
        {
            return;
        }

        if (job.FinishedAt is null)
        {
            throw new InvalidOperationException("The project is still being saved; cancel it first.");
        }

        _jobs.TryRemove(new KeyValuePair<string, Job>(id, job));
    }

    /// <summary>The job's work to its end, whichever it is: done, cancelled, or failed with why.</summary>
    private async Task RunAsync(Job job, string project, Func<Job, CancellationToken, Task> work)
    {
        // Its containers are on their way while it runs: not a gap in the project (ProjectGaps).
        gaps.Hold(project);
        try
        {
            await work(job, job.Cancellation.Token);
            job.Finish(ProjectJob.Done, "");
        }
        catch (OperationCanceledException)
        {
            job.Note("WARNING", "Cancelled");
            job.Finish(ProjectJob.Cancelled, "Cancelled");
        }
        catch (Exception ex)
        {
            // Whatever stops it, the job has to end: a row of the table is waiting on it.
            logger.LogError("project {Project} failed at '{Step}': {Message}", project, job.Step, ex.Message);
            job.Note("ERROR", ex.Message);
            job.Finish(ProjectJob.Failed, ex.Message);
        }
        finally
        {
            gaps.Release(project);
        }

        try
        {
            store.KeepLastJob(job.Snapshot());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            logger.LogWarning("project {Project}: the log of its last job could not be kept: {Message}", project, ex.Message);
        }

        events.Publish(new ChangeNotice([ChangeNotice.Container]));
    }

    /// <summary>
    /// The project's last save or build: the one under way, as it goes, or
    /// else the last one kept, done, cancelled or failed. What the project's
    /// Save log button opens, so a save that went well can still be read.
    /// </summary>
    public ProjectJob LastJob(string project)
    {
        var job = _jobs.Values.Where(job => job.Name == project && job.FinishedAt is null).Select(job => job.Snapshot()).FirstOrDefault()
            ?? store.LastJob(project)
            ?? throw new KeyNotFoundException($"Project {project} has no save or build kept yet.");

        // What the project is now, after the save that made it: a service whose container is gone, and what cannot start for it.
        return gaps.Of(project) is { } gap
            ? job with { Log = [.. job.Log, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} | {(gap.Blocked.Count > 0 ? "ERROR" : "WARNING"),-8} | Now: {gap.Text}"] }
            : job;
    }

    private async Task SaveAsync(Job job, ComposePlan plan, ProjectUpRequest request, CancellationToken stop)
    {
        plan = await ForThisWslcAsync(plan, job.Note, stop);
        var state = await StateAsync(plan, stop);
        var services = plan.Services.Where(service => service.Enabled).ToList();
        var newNetworks = plan.Networks.Where(network => !state.Networks.Contains(network.Name)).ToList();
        var newVolumes = plan.Volumes.Where(volume => !state.Volumes.Contains(volume.Name)).ToList();
        var builds = await ToBuildAsync(services, request.Build, stop);
        var orphans = request.RemoveOrphans ? Orphans(state, plan) : new List<Existing>();
        var surplus = Surplus(request, services, state);
        var replicas = services.Where(service => service.Name != request.Without).Sum(service => Math.Max(0, Wanted(request, service) - 1));
        await RequireImagesAsync(request, services, builds, stop);
        job.Expect(newNetworks.Count + newVolumes.Count + builds.Count + services.Count + replicas + surplus.Count + orphans.Count);

        // Kept before anything is made, not once all of it is: a save that fails half way leaves
        // the project on the machine, in the list with its containers, and its file has to be
        // there with it, the very one that was tried, to be opened, read and mended.
        // A run changes nothing of the project that is kept: it only leaves one when there is none.
        if (request.Without.Length == 0 || store.Read(plan.Name) is null)
        {
            store.Keep(plan, request.File with { Services = Kept(plan, request, state) });
        }

        foreach (var network in newNetworks)
        {
            await NetworkAsync(job, plan, network, stop);
        }

        foreach (var volume in newVolumes)
        {
            await VolumeAsync(job, plan, volume, stop);
        }

        await PullAsync(job, request, services, stop);
        foreach (var same in Together(builds))
        {
            await BuildAsync(job, same, stop);
        }

        var images = await PatchesAsync(plan, job.Note, settle: request.Without.Length == 0, stop);
        foreach (var service in services)
        {
            // A run waits for what its service waits for, though its container is made apart.
            if (request.Start)
            {
                await DependenciesAsync(job, plan, service, stop);
            }

            var image = images.GetValueOrDefault(service.Name, service.Launch.Image);
            if (IsMade(request, service))
            {
                await ContainerAsync(job, plan, service, image, state.Containers.GetValueOrDefault(service.Name), 1, request, stop);
            }

            foreach (var number in service.Name == request.Without ? [] : Enumerable.Range(2, Math.Max(0, Wanted(request, service) - 1)))
            {
                await ContainerAsync(job, plan, service, image, state.Replicas.FirstOrDefault(replica => replica.Service == service.Name && replica.Number == number), number, request, stop);
            }
        }

        foreach (var extra in surplus)
        {
            job.Say($"Removing {extra.Name}");
            if (extra.Running)
            {
                await containers.StopAsync(extra.Id, stop, request.Timeout);
            }

            await containers.RemoveAsync(extra.Id, force: true, stop);
            job.Advance();
        }

        // Never without the caller having been asked: a container is not removed for having left a file.
        foreach (var orphan in orphans)
        {
            job.Say($"Removing {orphan.Name}");
            await containers.RemoveAsync(orphan.Id, force: true, stop);
            job.Advance();
        }

        job.Say(request.Without.Length > 0 ? "Ready" : request.Start ? "Started" : "Saved");
    }

    /// <summary>With <c>pull: never</c>, an image that is neither there nor built refuses the save before anything is made.</summary>
    private async Task RequireImagesAsync(ProjectUpRequest request, List<ComposeService> services, List<ComposeService> builds, CancellationToken stop)
    {
        if (request.Pull is not ("" or "always" or "missing" or "never"))
        {
            throw new ArgumentException($"pull is 'always', 'missing' or 'never', not '{request.Pull}'.");
        }

        foreach (var image in request.Pull == "never" ? services.Except(builds).Select(service => service.Launch.Image).Distinct(StringComparer.Ordinal) : [])
        {
            if (await IdAsync(image, stop) is not { Length: > 0 })
            {
                throw new InvalidOperationException($"Not on this machine, and asked not to pull: {image}. Nothing was done.");
            }
        }
    }

    /// <summary>The images that are not built pulled again, when asked; and the one a run is of when it is missing, since its container is made with nobody to say how the pull goes.</summary>
    private async Task PullAsync(Job job, ProjectUpRequest request, List<ComposeService> services, CancellationToken stop)
    {
        foreach (var image in services
            .Where(service => service.Build is null && (request.Pull == "always" || service.Name == request.Without))
            .Select(service => service.Launch.Image).Distinct(StringComparer.Ordinal))
        {
            if (request.Pull == "always" || await IdAsync(image, stop) is not { Length: > 0 })
            {
                job.Say($"Pulling {image}");
                await wslc.StreamAsync(["image", "pull", image], job.Add, stop);
            }
        }
    }

    /// <summary>
    /// The services the project is kept with after this save: what its
    /// start goes by from now on, and what the Compose window shows ticked.
    /// Always by name, the ones this save took, whether they were named or
    /// came from the whole file and its profiles: a project kept "for its
    /// whole file" showed nothing ticked while one of its services ran,
    /// which said the opposite of what was there. When the save adds to the
    /// project (<see cref="ProjectUpRequest.AddServices"/>), with them the
    /// ones it was kept with before, or, kept with none yet, the ones it has
    /// a container of.
    /// </summary>
    private List<string> Kept(ComposePlan plan, ProjectUpRequest request, State state)
    {
        var before = !request.AddServices ? []
            : store.Read(plan.Name)?.Services is { Count: > 0 } kept ? kept
            : state.Containers.Keys.AsEnumerable();
        var all = before
            .Concat(plan.Services.Where(service => service.Enabled).Select(service => service.Name))
            .ToHashSet(StringComparer.Ordinal);

        // One with no container is not missing when none was asked for.
        all.ExceptWith(plan.Services.Where(service => !IsMade(request, service)).Select(service => service.Name));

        // In the file's order, and only what the file still has: a name it lost would be refused at the next reading.
        return [.. plan.Services.Select(service => service.Name).Where(all.Contains)];
    }

    private async Task BuildsAsync(Job job, ComposePlan plan, ProjectBuildRequest request, CancellationToken stop)
    {
        var builds = plan.Services.Where(service => service.Enabled && service.Build is not null).ToList();
        if (builds.Count == 0)
        {
            job.Say("Nothing to build: no service of the file has a build");
            return;
        }

        job.Expect(builds.Count);
        foreach (var same in Together(builds))
        {
            await BuildAsync(job, same, stop, request.NoCache, request.Pull, request.Args);
        }

        job.Say("Built");
    }

    /// <summary>
    /// The services to build, those built from the same thing together: the
    /// same context, Dockerfile, target and arguments make the same image,
    /// whatever each service calls it, so it is built once and given every
    /// one of their names. A file with four services on one Dockerfile was
    /// built four times over, and with no cache each time from nothing.
    /// </summary>
    private static List<List<ComposeService>> Together(IEnumerable<ComposeService> builds) =>
        builds
            .GroupBy(service => string.Join('\n', new[] { service.Build!.Context, service.Build.Dockerfile, service.Build.Target }.Concat(service.Build.Args)), StringComparer.Ordinal)
            .Select(same => same.ToList())
            .ToList();

    private async Task NetworkAsync(Job job, ComposePlan plan, ComposeNetwork network, CancellationToken stop)
    {
        if (network.External)
        {
            throw new InvalidOperationException($"The network {network.Name} is external to the project and is not on this machine: create it first.");
        }

        job.Say($"Creating network {network.Name}");
        await networks.CreateAsync(new CreateNetworkRequest(network.Name, Subnet: network.Subnet, Gateway: network.Gateway, Internal: network.Internal, Ipv6: network.Ipv6, Label: $"{ProjectLabels.Project}={plan.Name}"), stop);
        job.Advance();
    }

    private async Task VolumeAsync(Job job, ComposePlan plan, ComposeVolume volume, CancellationToken stop)
    {
        if (volume.External)
        {
            throw new InvalidOperationException($"The volume {volume.Name} is external to the project and is not on this machine: create it first.");
        }

        job.Say($"Creating volume {volume.Name}");
        await volumes.CreateAsync(new CreateVolumeRequest(volume.Name, volume.Driver, Label: $"{ProjectLabels.Project}={plan.Name}", Option: volume.Options.FirstOrDefault() ?? ""), stop);
        job.Advance();
    }

    /// <summary>
    /// <c>build --progress plain --tag IMAGE… [--file] [--target] [--no-cache] [--pull] [--build-arg]… CONTEXT</c>,
    /// its output into the job's log: one build for the services built from
    /// the same thing (<see cref="Together"/>), with a <c>--tag</c> for each
    /// of their images. The Dockerfile is the context's, as Compose reads it.
    /// A context a client on another machine sent is no folder here
    /// (<see cref="ProjectContexts"/>): the context is then <c>-</c>, it
    /// goes to the command's standard input as the archive made of it for
    /// this build, and the Dockerfile is named by its path inside it.
    /// </summary>
    private async Task BuildAsync(Job job, IReadOnlyList<ComposeService> same, CancellationToken stop, bool noCache = false, bool pull = false, IReadOnlyList<string>? given = null)
    {
        var build = same[0].Build!;
        var images = same.Select(service => service.Launch.Image).Distinct(StringComparer.Ordinal).ToList();
        job.Say($"Building {string.Join(", ", images)}");
        var sent = build.Context.Length == 0 || ProjectContexts.IsSent(build.Context);
        if (sent)
        {
            await SentContextAsync(build.Context, images, stop);
        }

        var dockerfile = build.Dockerfile.Length == 0 || Path.IsPathFullyQualified(build.Dockerfile) ? build.Dockerfile
            : sent ? InArchive(build.Dockerfile)
            : Path.GetFullPath(Path.Combine(build.Context, build.Dockerfile));
        if (!sent)
        {
            OnThisMachine(build.Context, dockerfile, images);
        }

        var args = new List<string> { "build", "--progress", "plain" };
        foreach (var image in images)
        {
            args.Option("--tag", image);
        }

        args
            .Option("--file", dockerfile)
            .Option("--target", build.Target)
            .Flag("--no-cache", noCache)
            .Flag("--pull", pull);
        foreach (var value in BuildArgs(build.Args, given ?? []))
        {
            args.Option("--build-arg", value);
        }

        args.Add(sent ? "-" : build.Context);
        // With the arguments' values hidden, as the agent's log says every command: one given to a build may be a token.
        job.Note("DEBUG", "wslc " + ShownValues.Line(args));
        if (sent)
        {
            await using var archive = await contexts.OpenAsync(build.Context, stop);
            await wslc.StreamAsync(args, job.Add, stop, archive);
        }
        else
        {
            await wslc.StreamAsync(args, job.Add, stop);
        }

        // Every build is checked before anything is made from it: under Block,
        // a vulnerable library fails the job here, with no container made.
        await security.GuardAsync(images, job.Note, stop);

        // The job counts a build a service: the one build is all of theirs.
        foreach (var _ in same)
        {
            job.Advance();
        }
    }

    /// <summary>A build's arguments: the file's, and over them the ones given with the build, by their names.</summary>
    internal static IReadOnlyList<string> BuildArgs(IReadOnlyList<string> file, IReadOnlyList<string> given)
    {
        var names = given.Select(NameOf).ToHashSet(StringComparer.Ordinal);
        return [.. file.Where(arg => !names.Contains(NameOf(arg))), .. given];

        static string NameOf(string arg) => arg.Split('=', 2)[0];
    }

    /// <summary>The first <c>wslc</c> that reads a build's context from its standard input.</summary>
    private static readonly Version ReadsContextFromInput = new(3, 0, 3);

    /// <summary>The first <c>wslc</c> that takes capabilities and IPv6 networks.</summary>
    private static readonly Version TakesCapabilitiesAndIpv6 = new(3, 0, 5);

    /// <summary>
    /// What an older <c>wslc</c> cannot take, left out and said: a file with
    /// <c>cap_add</c>, <c>cap_drop</c> or <c>enable_ipv6</c> runs on it as it
    /// did before wslc 3.0.5 brought them, and one with <c>restart: on-failure</c>
    /// without a restart policy before wslc 3.1, instead of failing on what the
    /// CLI or the agent does not take.
    /// </summary>
    private async Task<ComposePlan> ForThisWslcAsync(ComposePlan plan, Action<string, string> say, CancellationToken stop)
    {
        var capabilities = plan.Services.Any(service => service.Launch.CapAdd.Count > 0 || service.Launch.CapDrop.Count > 0) || plan.Networks.Any(network => network.Ipv6);
        var onFailure = plan.Services.Any(service => RestartPolicyInfo.IsOnFailure(service.Launch.RestartPolicy));
        if (!capabilities && !onFailure)
        {
            return plan;
        }

        var said = await WslcVersion.ReadAsync(wslc, stop);
        if (WslcVersion.Parse(said) is not { } version)
        {
            return plan;
        }

        if (capabilities && version < TakesCapabilitiesAndIpv6)
        {
            say("WARNING", $"This machine's wslc is {said}: cap_add, cap_drop and enable_ipv6 need {TakesCapabilitiesAndIpv6} or later, and are left out. Update WSL (wsl --update) to have them.");
            plan = plan with
            {
                Services = [.. plan.Services.Select(service => service with { Launch = service.Launch with { CapAdd = [], CapDrop = [] } })],
                Networks = [.. plan.Networks.Select(network => network with { Ipv6 = false })],
            };
        }

        if (onFailure && version < WslcVersion.RestartPolicies)
        {
            say("WARNING", $"This machine's wslc is {said}: restart: on-failure needs {WslcVersion.RestartPolicies} or later, and is left out. Update WSL (wsl --update) to have it.");
            plan = plan with
            {
                Services = [.. plan.Services.Select(service => RestartPolicyInfo.IsOnFailure(service.Launch.RestartPolicy)
                    ? service with { Launch = service.Launch with { RestartPolicy = RestartPolicyInfo.No } }
                    : service)],
            };
        }

        return plan;
    }

    /// <summary>
    /// A context a client sent can be built from: it is here, and this
    /// machine's <c>wslc</c> reads one from its standard input. Said before
    /// the build begins, in words that say what to do, where the command
    /// itself would say that <c>-</c> is no folder.
    /// </summary>
    private async Task SentContextAsync(string context, IReadOnlyList<string> images, CancellationToken stop)
    {
        if (context.Length == 0 || !File.Exists(context))
        {
            throw new InvalidOperationException($"The build context of {string.Join(", ", images)} is not on the agent: it was not sent, or was let go of since. Run the build again from the machine that has the folder.");
        }

        var said = await WslcVersion.ReadAsync(wslc, stop);
        if (WslcVersion.Parse(said) is { } version && version < ReadsContextFromInput)
        {
            throw new InvalidOperationException($"This machine's wslc is {said}, and building from a folder of another machine needs {ReadsContextFromInput} or later, which reads the context sent. Update WSL (wsl --update), or build from a folder of this machine.");
        }
    }

    /// <summary>
    /// A build from a folder of this machine has that folder and its
    /// Dockerfile here. Said before the build begins, in words that say what
    /// to do, where the command itself says only that the system cannot find
    /// the file specified: it is what a project whose sources are on another
    /// machine comes to when it is saved with none of them sent, its context
    /// read as a folder of this one.
    /// </summary>
    private static void OnThisMachine(string context, string dockerfile, IReadOnlyList<string> images)
    {
        var file = dockerfile.Length > 0 ? dockerfile : Path.Combine(context, "Dockerfile");
        var missing = !Directory.Exists(context) ? $"the folder {context}"
            : !File.Exists(file) ? $"the Dockerfile {file}"
            : null;
        if (missing is not null)
        {
            throw new InvalidOperationException(
                $"{string.Join(", ", images)} cannot be built: {missing} is not on this machine. When the project's sources are on another machine, save it from that machine with its context taken From this device, so what the images are built from is sent.");
        }
    }

    /// <summary>A Dockerfile as the file writes it, as a path inside the archive: forward slashes, and no <c>./</c> before it.</summary>
    private static string InArchive(string dockerfile)
    {
        var path = dockerfile.Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[2..];
        }

        return path;
    }

    /// <summary>
    /// The container was made from another image than the one its service's
    /// image is now: the name was built again, or pulled anew, after it was
    /// created. Asked of <c>wslc</c>, which says of a container the image it
    /// was made from and of a name the image it points to. False when either
    /// cannot be told (an image not on the machine yet, which the launch
    /// pulls): nothing is recreated on a guess.
    /// </summary>
    private async Task<bool> ImageChangedAsync(Existing existing, string image, CancellationToken cancellationToken)
    {
        try
        {
            var made = Inspected((await wslc.RunAsync(["container", "inspect", existing.Id], cancellationToken: cancellationToken)).Stdout, "Image");
            var now = Inspected((await wslc.RunAsync(["image", "inspect", image], cancellationToken: cancellationToken)).Stdout, "Id");
            return made.Length > 0 && now.Length > 0 && made != now;
        }
        catch (Exception ex) when (ex is WslcException or JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// The services Zaindari's patch moved to it (<see cref="Images.PatchedServices"/>),
    /// with the patch each runs: while its file names the image it was patched
    /// from, that image is still the one patched, and the patch is on the
    /// machine. Otherwise the service runs what its file says: the file names
    /// another image, the image was pulled anew or built again (a newer version,
    /// which Zaindari checks as any), or the patch is gone; and, when
    /// <paramref name="settle"/> (a save, not its question), the record is let
    /// go. Each is said, either way, so nobody wonders what a service runs.
    /// </summary>
    private async Task<Dictionary<string, string>> PatchesAsync(ComposePlan plan, Action<string, string> say, bool settle, CancellationToken cancellationToken)
    {
        var images = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var record in patched.Of(plan.Name))
        {
            var service = plan.Services.FirstOrDefault(other => other.Name == record.Service);
            var name = service?.Launch.Name ?? record.Service;
            var otherwise =
                service is null ? $"{name}: the file has no such service any more"
                : service.Build is not null || !Images.ImageMarks.SameReference(service.Launch.Image, record.Original) ? $"{name}: its file names {service.Launch.Image} now, not {record.Original}"
                : await IdAsync(record.Patch, cancellationToken) is not { Length: > 0 } ? $"{name}: its patch {record.Patch} is no longer on the machine"
                : record.OriginalId.Length > 0 && await IdAsync(record.Original, cancellationToken) is { Length: > 0 } now && now != record.OriginalId
                    ? $"{name}: {record.Original} is another image now than the one patched (pulled anew or built again)"
                : null;

            if (otherwise is null)
            {
                images[record.Service] = record.Patch;
                say("INFO", $"{name} runs its patch {record.Patch}, Zaindari's of {record.Original} ({record.At:yyyy-MM-dd HH:mm}).");
                continue;
            }

            say("INFO", $"{otherwise}; it runs what its file says, and its patch {record.Patch} is {(settle ? "let go" : "let go at the save")}.");
            if (settle)
            {
                patched.Forget(plan.Name, record.Service);
            }
        }

        return images;
    }

    /// <summary>The id of the image a name points to; empty when it is not on the machine, or cannot be told.</summary>
    private async Task<string> IdAsync(string image, CancellationToken cancellationToken)
    {
        try
        {
            return Inspected((await wslc.RunAsync(["image", "inspect", image], cancellationToken: cancellationToken)).Stdout, "Id");
        }
        catch (Exception ex) when (ex is WslcException or WslcNotFoundException or TimeoutException or JsonException)
        {
            return "";
        }
    }

    /// <summary>A text of what an inspect says of its one object: the answer is a list of one.</summary>
    private static string Inspected(string json, string name)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var one = root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 ? root[0] : root;
        return one.ValueKind == JsonValueKind.Object && one.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
    }

    /// <summary>What the service waits for before it starts: a dependency healthy, or run to its end.</summary>
    private async Task DependenciesAsync(Job job, ComposePlan plan, ComposeService service, CancellationToken stop)
    {
        foreach (var dependency in service.DependsOn.Where(dependency => dependency.Condition != ComposeDependency.Started))
        {
            if (plan.Services.FirstOrDefault(other => other.Name == dependency.Service && other.Enabled) is not { } other)
            {
                continue;
            }

            var healthy = dependency.Condition == ComposeDependency.Healthy;
            job.Say($"Waiting for {other.Launch.Name} to {(healthy ? "be healthy" : "finish")}");
            var healthShownBy = DateTimeOffset.UtcNow + HealthShownWithin;
            while (true)
            {
                var row = (await containers.ListAsync(all: true, cancellationToken: stop, stats: false)).Containers.FirstOrDefault(container => container.Name == other.Launch.Name);
                if (DependencyMet(row, healthy, DateTimeOffset.UtcNow > healthShownBy, service.Launch.Name))
                {
                    break;
                }

                await Task.Delay(Poll, stop);
            }
        }
    }

    /// <summary>
    /// Whether what a service waits for has come: its dependency healthy, or run to its end with
    /// exit code 0. It throws, with why, once it cannot come any more. As in Compose, the wait
    /// itself has no limit: a dependency that downloads or migrates takes the time it takes, and
    /// the job's cancel is what ends a wait nobody wants. The one limit is on a health that never
    /// shows (<paramref name="healthOverdue"/>): a container with no health check has none to wait for.
    /// </summary>
    internal static bool DependencyMet(ContainerSummary? row, bool healthy, bool healthOverdue, string waiting)
    {
        if (row is null || row.State == "created")
        {
            return false;
        }

        if (!healthy)
        {
            if (row.State != "exited")
            {
                return false;
            }

            return row.ExitCode is null or 0
                ? true
                : throw new InvalidOperationException($"{row.Name} ended with exit code {row.ExitCode}, and {waiting} waits for it to end well.");
        }

        if (row.HealthStatus == "healthy")
        {
            return true;
        }

        if (row.State == "exited")
        {
            throw new InvalidOperationException($"{row.Name} stopped before it was healthy, and {waiting} waits for it.");
        }

        if (row.HealthStatus == "unhealthy")
        {
            throw new InvalidOperationException($"{row.Name} is unhealthy, and {waiting} waits for it.");
        }

        if (row.IsRunning && row.HealthStatus.Length == 0 && healthOverdue)
        {
            throw new InvalidOperationException($"{row.Name} has no health check, and {waiting} waits for it to be healthy.");
        }

        return false;
    }

    /// <summary>
    /// The service's container: made, left as it is, started, or recreated when the service changed.
    /// It runs <paramref name="image"/>, its file's or the patch it was moved to; its mark is of the service as its file has it.
    /// </summary>
    private async Task ContainerAsync(Job job, ComposePlan plan, ComposeService service, string image, Existing? existing, int number, ProjectUpRequest request, CancellationToken stop)
    {
        var start = request.Start;
        var forced = Forced(request, service.Name);
        var launch = service.Launch with { Image = image, Project = $"{plan.Name}/{service.Name}", ProjectConfig = Hash(service), Start = start };
        if (number > 1)
        {
            launch = launch with { Name = ReplicaName(service, number), ProjectNumber = number };
        }

        // Asked for alone, it starts though what it depends on does not run.
        var alone = request.File.NoDependencies;
        if (existing is null)
        {
            // Created, and then started, as Compose does it, and not run in one step: a container
            // that cannot start (its port is taken) is then left made and stopped, to be started once
            // what was in its way is gone, where a run that fails leaves nothing behind at all.
            // wslc takes a port at the start, not at the create: one that is taken does not stop the create.
            job.Say($"Creating {launch.Name}");
            await LaunchedAsync(launches.Enqueue(launch with { Start = false }), stop);
            if (start)
            {
                job.Say($"Starting {launch.Name}");
                await containers.StartAsync(launch.Name, stop, alone);
            }
        }
        else if (!request.NoRecreate && (forced || Changed(existing, service) || await ImageChangedAsync(existing, launch.Image, stop)))
        {
            // Not stopped half way: a recreate cut short could leave neither the old container nor the new one.
            // The file is what the container is made from again, whatever was changed in it by hand;
            // the names it is published on stay, since a Compose file has no way to say them.
            // Recreated too when the file says the same and its image does not: built again, or pulled
            // anew, since the container was made. A container goes on running the image it was made
            // from, so without this an up after a build left the old code running, saying "unchanged".
            job.Say(!forced && !Changed(existing, service) ? $"Recreating {existing.Name}: its image changed" : $"Recreating {existing.Name}");
            await containers.RecreateAsync(existing.Id, publishing.Keeping(existing.Name, launch), CancellationToken.None, request.Timeout);
            stop.ThrowIfCancellationRequested();
        }
        else if (start && !existing.Running)
        {
            job.Say($"Starting {existing.Name}");
            await containers.StartAsync(existing.Id, stop, alone);
        }
        else
        {
            job.Note("INFO", $"{existing.Name}: unchanged");
        }

        job.Advance();
    }

    /// <summary>
    /// Waits for a Run the project began. Every client is told a run has
    /// appeared, since no window asked for this one and the table would not
    /// look for it. One that fails or is cancelled stops the project there:
    /// its row stays in the table, with what it was started with. The project
    /// cancelled, its run is cancelled with it.
    /// </summary>
    private async Task LaunchedAsync(ContainerLaunch launched, CancellationToken stop)
    {
        events.Publish(new ChangeNotice([ChangeNotice.Container]));
        while (true)
        {
            try
            {
                await Task.Delay(LaunchPoll, stop);
            }
            catch (OperationCanceledException)
            {
                // Ended and forgotten in this half second, it has nothing left to cancel.
                if (launches.List().Any(launch => launch.Id == launched.Id && launch.Active))
                {
                    launches.Cancel(launched.Id);
                }

                throw;
            }

            var now = launches.List().FirstOrDefault(launch => launch.Id == launched.Id);

            // A finished run is listed two seconds more, then its real row takes its place.
            if (now is null || now.Phase == "done")
            {
                return;
            }

            if (now.Phase is "error" or "cancelled")
            {
                throw new InvalidOperationException($"{launched.Name}: {(now.Error.Length > 0 ? now.Error : now.Status)}");
            }
        }
    }

    /// <summary>The project's containers whose service the file no longer has, or leaves out.</summary>
    /// <summary>
    /// The project's containers whose service the file no longer has. Of the
    /// whole file, not of what this save takes of it: a service left out by
    /// its profiles, or not among the ones asked for by name, is still the
    /// file's, and its container is nobody's orphan.
    /// </summary>
    private static List<Existing> Orphans(State state, ComposePlan plan) =>
        state.Containers.Values.Concat(state.Replicas).Where(existing => plan.Services.All(service => service.Name != existing.Service)).ToList();

    /// <summary>The service as it was read, in a few characters: what its container carries, and what a later save compares.</summary>
    /// <remarks>
    /// A build context sent by a client is named by what is in it, so its name
    /// is left out: sources that changed and were not built make no other
    /// container, and once they are built it is the image that says so.
    /// </remarks>
    internal static string Hash(ComposeService service) =>
        HashOf(service, service.Build is { } build && (build.Context.Length == 0 || ProjectContexts.IsSent(build.Context)) ? build with { Context = "" } : service.Build);

    /// <summary>The container was made from something else than the service says now. One made when a sent context's name counted is known by that too.</summary>
    private static bool Changed(Existing existing, ComposeService service) =>
        existing.Config != Hash(service) && existing.Config != HashOf(service, service.Build);

    private static string HashOf(ComposeService service, ComposeBuild? build)
    {
        var text = JsonSerializer.Serialize(new { Launch = service.Launch with { Start = true, Project = "", ProjectConfig = "" }, Build = build });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    /// <summary>What is on the machine of this project: its containers by service, and the names of the networks and volumes there are.</summary>
    private async Task<State> StateAsync(ComposePlan plan, CancellationToken cancellationToken)
    {
        var result = await wslc.RunAsync(["container", "list", "--all", "--no-trunc", "--filter", $"label={ProjectLabels.Project}={plan.Name}", "--format", "json"], cancellationToken: cancellationToken);
        var existing = new Dictionary<string, Existing>(StringComparer.Ordinal);
        var replicas = new List<Existing>();
        foreach (var row in WslcJson.ParseRows(result.Stdout))
        {
            var (_, service, config) = ProjectLabels.Of(row.GetString("Labels"));
            if (service.Length > 0)
            {
                var number = ProjectLabels.NumberOf(row.GetString("Labels"));
                var container = new Existing(row.GetString("ID"), row.GetString("Names"), service, config, row.GetString("State") == "running", number);
                if (number > 1)
                {
                    replicas.Add(container);
                }
                else
                {
                    existing[service] = container;
                }
            }
        }

        var networkNames = (await networks.ListAsync(cancellationToken)).Networks.Select(network => network.Name).ToHashSet(StringComparer.Ordinal);
        var volumeNames = (await volumes.ListAsync(cancellationToken)).Volumes.Select(volume => volume.Name).ToHashSet(StringComparer.Ordinal);
        return new State(existing, replicas, networkNames, volumeNames);
    }

    private sealed record Existing(string Id, string Name, string Service, string Config, bool Running, int Number);

    private sealed record State(Dictionary<string, Existing> Containers, List<Existing> Replicas, HashSet<string> Networks, HashSet<string> Volumes);

    /// <summary>One save: the step it is at, how far it has got, and what it has printed.</summary>
    private sealed class Job(string id, string name)
    {
        /// <summary>The project the job is for.</summary>
        public string Name => name;

        private readonly Lock _gate = new();
        private readonly LinkedList<string> _log = new();
        private string _state = ProjectJob.Running;
        private string _step = "Reading the project";
        private string _error = "";
        private int _expected = 1;
        private int _made;
        private DateTimeOffset? _finishedAt;

        public string Id { get; } = id;

        public CancellationTokenSource Cancellation { get; } = new();

        public DateTimeOffset? FinishedAt
        {
            get
            {
                lock (_gate)
                {
                    return _finishedAt;
                }
            }
        }

        public string State
        {
            get
            {
                lock (_gate)
                {
                    return _state;
                }
            }
        }

        public string Step
        {
            get
            {
                lock (_gate)
                {
                    return _step;
                }
            }
        }

        /// <summary>How many things the save has to make: what its percentage is counted over.</summary>
        public void Expect(int things)
        {
            lock (_gate)
            {
                _expected = Math.Max(things, 1);
            }
        }

        public void Advance()
        {
            lock (_gate)
            {
                _made++;
            }
        }

        /// <summary>A new step: what the row waiting on the job says, and a line of its log.</summary>
        public void Say(string step)
        {
            lock (_gate)
            {
                _step = step;
            }

            Note("INFO", step);
        }

        /// <summary>A line of the job's own, as the agent's log writes one (<c>time | LEVEL | text</c>): what the logs view colours it by.</summary>
        public void Note(string level, string text) => Add($"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} | {level,-8} | {text}");

        /// <summary>A line as it came: what <c>wslc</c> printed.</summary>
        public void Add(string line)
        {
            lock (_gate)
            {
                _log.AddLast(line);
                if (_log.Count > MaxLines)
                {
                    _log.RemoveFirst();
                }
            }
        }

        public void Finish(string state, string error)
        {
            lock (_gate)
            {
                _state = state;
                _error = error;
                _finishedAt = DateTimeOffset.UtcNow;
            }
        }

        public ProjectJob Snapshot()
        {
            lock (_gate)
            {
                return new ProjectJob(Id, name, _state, _step, [.. _log], _error, Percent());
            }
        }

        /// <summary>The save as a row of the Containers table: a run's shape, marked as a project's with the job's id.</summary>
        public ContainerLaunch Row()
        {
            lock (_gate)
            {
                var phase = _state switch
                {
                    ProjectJob.Running => "run",
                    ProjectJob.Done => "done",
                    ProjectJob.Cancelled => "cancelled",
                    _ => "error",
                };
                return new ContainerLaunch(Id, RowImage, name, phase, _error.Length > 0 ? $"{_step}: {_error}" : _step, Percent(), _error, "", [], null, Id, name);
            }
        }

        private int Percent() => _state == ProjectJob.Done ? 100 : Math.Clamp(_made * 100 / _expected, 0, 99);
    }
}
