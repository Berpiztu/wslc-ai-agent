namespace WslcAgent.ApiClient.Contracts;

/// <summary>
/// The launch fields: what the Run, Create and View &amp; edit
/// forms send, and what <c>wslc container run|create</c> is built from.
/// Empty strings and empty lists mean "not given".
/// </summary>
public sealed record ContainerLaunchRequest
{
    /// <summary>Image reference (<c>repo[:tag]</c> or id). Required.</summary>
    public required string Image { get; init; }

    public string Name { get; init; } = "";

    /// <summary>Command after the image; empty runs the image ENTRYPOINT/CMD. Split like a shell.</summary>
    public string Command { get; init; } = "";

    public string Entrypoint { get; init; } = "";

    /// <summary>Memory limit as the CLI takes it, e.g. <c>512m</c>.</summary>
    public string Memory { get; init; } = "";

    /// <summary>CPU limit, e.g. <c>1.5</c>.</summary>
    public string Cpus { get; init; } = "";

    /// <summary>Port publications, <c>[host:]hostPort:containerPort</c>, one per <c>--publish</c>.</summary>
    public IReadOnlyList<string> Publish { get; init; } = [];

    /// <summary>Mounts, <c>source:target[:ro]</c> (a host path or a volume name), one per <c>--volume</c>.</summary>
    public IReadOnlyList<string> Volumes { get; init; } = [];

    /// <summary>Working directory inside the container. A host path here is remapped to the first volume's target.</summary>
    public string Workdir { get; init; } = "";

    /// <summary>Environment, <c>KEY=value</c>, one per <c>--env</c>.</summary>
    public IReadOnlyList<string> Env { get; init; } = [];

    /// <summary>Primary network; empty is the default bridge.</summary>
    public string Network { get; init; } = "";

    /// <summary>Static IPv4 on the primary network; honoured on user-defined networks only.</summary>
    public string Ip { get; init; } = "";

    /// <summary>Aliases on the primary network, one per <c>--network-alias</c>.</summary>
    public IReadOnlyList<string> NetworkAliases { get; init; } = [];

    /// <summary>Extra networks attached after the container exists: <c>name</c> or <c>name 172.19.0.2</c>.</summary>
    public IReadOnlyList<string> ConnectNetworks { get; init; } = [];

    public string User { get; init; } = "";

    /// <summary>
    /// Restart policy: <c>no</c>, <c>unless-stopped</c> or <c>always</c>, kept by the agent;
    /// with wslc 3.1 or later, wslc's own <c>--restart</c>, set when the container is made,
    /// which also takes <c>on-failure</c> and <c>on-failure:N</c>.
    /// </summary>
    public string RestartPolicy { get; init; } = "no";

    /// <summary>
    /// Agent-owned public names, one row per port to publish, <c>containerPort:name</c>
    /// (<c>8080:open-webui</c>); the suffix and the domain come from Settings →
    /// Publishing. Saving the form publishes and unpublishes the difference. Not a CLI flag.
    /// </summary>
    public IReadOnlyList<string> PublicNames { get; init; } = [];

    /// <summary>Seconds before a stop becomes a kill; <c>0</c> immediate, <c>-1</c> never.</summary>
    public string StopTimeout { get; init; } = "";

    public string HealthCmd { get; init; } = "";

    public string HealthInterval { get; init; } = "";

    public string HealthTimeout { get; init; } = "";

    public string HealthRetries { get; init; } = "";

    public string HealthStartPeriod { get; init; } = "";

    /// <summary>
    /// Every GPU of the machine passed in (<c>--gpus all</c>): the only form
    /// of the flag WSLC takes. Inspect does not show it; the agent reads it
    /// from the container's metadata label, so a recreate keeps it.
    /// </summary>
    public bool Gpus { get; init; }

    /// <summary>Emit <c>--no-healthcheck</c> and drop every health field.</summary>
    public bool NoHealthcheck { get; init; }

    /// <summary>Labels, <c>key=value</c>, one per <c>--label</c>.</summary>
    public IReadOnlyList<string> Labels { get; init; } = [];

    /// <summary>
    /// The container's host name; empty leaves the runtime's, its id. Inspect
    /// does not show it, nor the domain name, the DNS, the tmpfs mounts, the
    /// shm size and the stop signal below: the agent keeps them in a label of
    /// the container, so details show them and a recreate keeps them.
    /// </summary>
    public string Hostname { get; init; } = "";

    public string Domainname { get; init; } = "";

    /// <summary>DNS servers, one per <c>--dns</c>.</summary>
    public IReadOnlyList<string> Dns { get; init; } = [];

    /// <summary>DNS search domains, one per <c>--dns-search</c>.</summary>
    public IReadOnlyList<string> DnsSearch { get; init; } = [];

    /// <summary>Resolver options, one per <c>--dns-option</c>.</summary>
    public IReadOnlyList<string> DnsOptions { get; init; } = [];

    /// <summary>tmpfs mounts, <c>/path[:options]</c>, one per <c>--tmpfs</c>.</summary>
    public IReadOnlyList<string> Tmpfs { get; init; } = [];

    /// <summary>Size of <c>/dev/shm</c> as the CLI takes it, e.g. <c>64m</c>.</summary>
    public string ShmSize { get; init; } = "";

    /// <summary>Limits, <c>name=soft[:hard]</c>, one per <c>--ulimit</c>.</summary>
    public IReadOnlyList<string> Ulimits { get; init; } = [];

    /// <summary>Linux capabilities added, one per <c>--cap-add</c> (<c>NET_ADMIN</c>, <c>ALL</c>); wslc 3.0.5 on.</summary>
    public IReadOnlyList<string> CapAdd { get; init; } = [];

    /// <summary>Linux capabilities dropped, one per <c>--cap-drop</c>; wslc 3.0.5 on.</summary>
    public IReadOnlyList<string> CapDrop { get; init; } = [];

    /// <summary>The signal a stop sends, e.g. <c>SIGINT</c>; empty leaves the image's.</summary>
    public string StopSignal { get; init; } = "";

    /// <summary>
    /// The project and the service the container belongs to, <c>project/service</c>,
    /// when a Compose file brought it up; empty for a container on its own.
    /// The agent's own, not a CLI flag: it travels in labels of the container,
    /// and the forms carry it through unseen, so editing a project's container
    /// does not take it out of its project.
    /// </summary>
    public string Project { get; init; } = "";

    /// <summary>The service as its file had it when the container was made, in a few characters; set by the project's save alone, so a container edited by hand no longer matches its file and the next save puts it back.</summary>
    public string ProjectConfig { get; init; } = "";

    /// <summary>Which of its service's containers it is when there are several, from 2 on; 0 for the first or the only one. Left out of what is written then, so a service reads as it always did.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int ProjectNumber { get; init; }

    /// <summary>Start the container (run detached) rather than only create it.</summary>
    public bool Start { get; init; } = true;
}

/// <summary>Answer of create, run and recreate: the new container's id.</summary>
/// <param name="Notes">What the launch had to adjust, and what the image check found when it let the container be made.</param>
/// <param name="ImageWarnings">Those of <paramref name="Notes"/> that are the image check's: the container was made from an image with known vulnerabilities, and is said in the warning colour. Null from an agent too old to say, and when there are none.</param>
public sealed record ContainerCreated(string Id, IReadOnlyList<string> Notes, IReadOnlyList<string>? ImageWarnings = null);

/// <summary>Restart policy of one container: the one the agent keeps, or wslc's own (3.1 on).</summary>
/// <param name="Policy"><c>no</c>, <c>unless-stopped</c> or <c>always</c>; wslc's own may also be <c>on-failure</c> or <c>on-failure:N</c>.</param>
/// <param name="Desired"><c>running</c> or <c>stopped</c>: what the user last asked for; for wslc's own, the state it is in.</param>
/// <param name="Enrolled">True when the agent keeps the policy (<c>restart-policies.json</c>); false for <c>no</c> and for wslc's own.</param>
/// <param name="Native">The policy is wslc's own, set on the container when it was made (wslc 3.1 on): wslc restarts it, not the agent, and changing it means recreating the container.</param>
/// <param name="RestartCount">How many times wslc restarted the container under its own policy, as its inspect says; 0 for the agent's.</param>
public sealed record RestartPolicyInfo(string Policy, string Desired, bool Enrolled, bool Native = false, int RestartCount = 0)
{
    public const string No = "no";
    public const string UnlessStopped = "unless-stopped";
    public const string Always = "always";
    public const string OnFailure = "on-failure";
    public const string Running = "running";
    public const string Stopped = "stopped";

    public static readonly RestartPolicyInfo None = new(No, Stopped, false);

    /// <summary>A policy the agent keeps itself: <c>no</c>, <c>unless-stopped</c> or <c>always</c>.</summary>
    public static bool IsKnown(string policy) => policy is No or UnlessStopped or Always;

    /// <summary>A policy wslc 3.1 or later takes in <c>--restart</c>: the agent's three, and <c>on-failure</c> with or without a limit of retries.</summary>
    public static bool IsWslcPolicy(string policy) => IsKnown(policy) || IsOnFailure(policy);

    /// <summary><c>on-failure</c>, or <c>on-failure:N</c> with N a whole number.</summary>
    public static bool IsOnFailure(string policy) =>
        policy == OnFailure
        || (policy.StartsWith(OnFailure + ":", StringComparison.Ordinal)
            && int.TryParse(policy.AsSpan(OnFailure.Length + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _));

    /// <summary>A policy as wslc's inspect gives it (<c>Name</c>, <c>MaximumRetryCount</c>), written as <c>--restart</c> takes it; empty for none.</summary>
    public static string OfWslc(string name, int maximumRetryCount) => name switch
    {
        OnFailure when maximumRetryCount > 0 => $"{OnFailure}:{maximumRetryCount}",
        OnFailure or UnlessStopped or Always => name,
        _ => "",
    };
}

/// <summary>Body of <c>POST /api/v1/containers/{id}/update-image</c>.</summary>
/// <param name="Image">The new image with its version: <c>ghcr.io/owner/app:1.5</c>.</param>
/// <param name="Patch">Once pulled, the image is patched (<c>/image-security/patch</c>) and the container moved to the patch instead; an image with nothing to patch is used as pulled.</param>
/// <param name="Form">View &amp; edit's settings, when its Save names an image not on the machine: once pulled, the container is recreated with them, not with what it has now.</param>
public sealed record UpdateContainerImageRequest(string Image, bool Patch = false, ContainerLaunchRequest? Form = null);

/// <summary>Body of <c>PUT /api/v1/containers/{id}/restart-policy</c>.</summary>
public sealed record SetRestartPolicyRequest(string Policy);

/// <summary>One mount of a container, for the details view.</summary>
public sealed record MountInfo(string Type, string Source, string Destination, string Mode);

/// <summary>Body of <c>GET /api/v1/containers/{id}/details</c>: header, mounts, the form the container was launched with, its policy, its public names, and the raw inspect JSON.</summary>
/// <param name="Uid">The agent's own number for this container, as on its list row: what a resource card on the dashboard points at.</param>
public sealed record ContainerDetails(
    string Id,
    string Name,
    string Image,
    string State,
    bool IsRunning,
    IReadOnlyList<string> Ports,
    string Created,
    IReadOnlyList<MountInfo> Mounts,
    ContainerLaunchRequest Form,
    RestartPolicyInfo RestartPolicy,
    string Inspect,
    IReadOnlyList<Publication> Publications,
    int Uid = 0);

/// <summary>Body of <c>GET /api/v1/containers/{id}/logs</c>.</summary>
public sealed record ContainerLogs(string Text);

/// <summary>Body of <c>GET</c> and <c>PUT /api/v1/containers/{id}/logs/cleared</c>: the stamp of the last line cleared in a viewer (the container's clock), or null when the history shows whole.</summary>
public sealed record ContainerLogsCleared(DateTimeOffset? ClearedAt);

/// <summary>Body of <c>POST /api/v1/containers/launch-form</c>: an inspect JSON, or an exported launch request, as text.</summary>
public sealed record LaunchFormSource(string Json);

/// <summary>Body of <c>GET /api/v1/host/folders</c>: one level of the agent machine's folders.</summary>
/// <param name="Files">The folder's files of the kinds asked for (<c>files=.yaml,.yml</c>), by name; null when none was asked for, or from an agent too old to list them.</param>
public sealed record HostFolderListing(string Path, string Parent, IReadOnlyList<string> Folders, IReadOnlyList<string>? Files = null);

/// <summary>Body of <c>POST /api/v1/host/folders</c>.</summary>
public sealed record CreateHostFolderRequest(string Parent, string Name);

/// <summary>
/// A Run or a Create the agent carries out after the dialog closed: the image
/// is pulled first when it is not local, then the container is run, or only
/// created when the request's <c>Start</c> is false. Rows of
/// <c>GET /api/v1/containers/launches</c>.
/// </summary>
/// <param name="Name">The container name asked for, or <c>run-</c> and a short id.</param>
/// <param name="Phase"><c>pull</c>, <c>run</c>, <c>done</c>, <c>error</c> or <c>cancelled</c>.</param>
/// <param name="Status">The line to show: the pull's progress, <c>Starting container…</c> or <c>Creating container…</c>, or why it ended.</param>
/// <param name="Pct">The pull's percentage; 100 once the run starts.</param>
/// <param name="ContainerId">The container created, once done.</param>
/// <param name="Notes">What the run had to adjust (a static ip dropped), once done.</param>
/// <param name="Fields">Once failed: the form's fields the failure is about (<see cref="LaunchFields"/>), each with the CLI's reason.</param>
/// <param name="Project">Not a container's run but a project being saved from its Compose file: the id of its job (<c>GET /api/v1/projects/jobs/{id}</c>), whose log is the row's. Empty for a run.</param>
/// <param name="Group">The name of the project the row is of: the project's own save, and each run it starts. Empty for a container on its own.</param>
public sealed record ContainerLaunch(
    string Id,
    string Image,
    string Name,
    string Phase,
    string Status,
    int Pct,
    string Error,
    string ContainerId,
    IReadOnlyList<string> Notes,
    IReadOnlyDictionary<string, string>? Fields = null,
    string Project = "",
    string Group = "")
{
    private static readonly IReadOnlyDictionary<string, string> NoFields = new Dictionary<string, string>();

    public bool Active => Phase is "pull" or "run";

    /// <summary>It ended well: listed a moment more, in the success colour, until the row of what it made takes its place.</summary>
    public bool Done => Phase == "done";

    /// <summary>The row is a project's save, not a run: it has a log to open and no settings to edit.</summary>
    public bool IsProject => !string.IsNullOrEmpty(Project);

    /// <summary><see cref="Fields"/>, never null: an older agent sends none.</summary>
    public IReadOnlyDictionary<string, string> FieldErrors => Fields ?? NoFields;
}
