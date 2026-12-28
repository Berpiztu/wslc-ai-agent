namespace Berpiztu.Wslc.Compose;

/// <summary>
/// The command line as it was meant: the command, what its options were given
/// and the switches set. It is Compose's own command line, whole: a script
/// written for Compose has its first word changed and runs, so every option
/// Compose has for these commands is taken here, and none of them is an
/// error. What each one gets is one of three things, said per command in
/// <see cref="ComposeOptions"/>:
/// it is done; it is taken and there is nothing to do, since what it asks
/// for is what happens anyway; or it is not there yet, and then the command
/// says so and does nothing (<see cref="NotThereYet"/>): going on without
/// it, a script would reach its end having done something else than it
/// asked for. Only the few that change nothing of what comes out are let go
/// by, and said (<see cref="LetGo"/>). An option that is no option of
/// Compose's, or not of this command, is refused, as Compose refuses it.
/// How the line is read is <see cref="ArgumentReader"/>'s.
/// </summary>
internal sealed class Arguments
{
    public const string Help = "help";
    public const string VersionFlag = "version";
    public const string DryRun = "dry-run";
    public const string NoStart = "no-start";
    public const string RemoveOrphans = "remove-orphans";
    public const string Volumes = "volumes";
    public const string Quiet = "quiet";
    public const string NoCache = "no-cache";
    public const string Pull = "pull";
    public const string ServiceNames = "services";
    public const string ProfileNames = "profiles";
    public const string Images = "images";
    public const string Variables = "variables";
    public const string Short = "short";
    public const string Detach = "detach";
    public const string Follow = "follow";
    public const string Timestamps = "timestamps";
    public const string NoLogPrefix = "no-log-prefix";
    public const string Yes = "yes";
    public const string All = "all";
    public const string BuildImages = "build";
    public const string NoBuild = "no-build";
    public const string Attach = "attach";
    public const string NoAttach = "no-attach";
    public const string AttachDependencies = "attach-dependencies";
    public const string BuildArg = "build-arg";
    public const string ForceRecreate = "force-recreate";
    public const string NoDeps = "no-deps";
    public const string Wait = "wait";
    public const string WaitTimeout = "wait-timeout";

    public const string FileOption = "file";
    public const string ProjectOption = "project-name";
    public const string DirectoryOption = "project-directory";
    public const string ProfileOption = "profile";
    public const string EnvFileOption = "env-file";
    public const string AgentOption = "agent";
    public const string TokenOption = "token";
    public const string AnsiOption = "ansi";
    public const string ProgressOption = "progress";
    public const string FormatOption = "format";
    public const string ParallelOption = "parallel";
    public const string TailOption = "tail";
    public const string SinceOption = "since";
    public const string TimeoutOption = "timeout";

    // Of run and exec.
    public const string Env = "env";
    public const string Interactive = "interactive";
    public const string NoTty = "no-tty";
    public const string Publish = "publish";
    public const string Remove = "rm";
    public const string Tty = "tty";
    public const string IndexOption = "index";
    public const string EnvFromFile = "env-from-file";
    public const string Entrypoint = "entrypoint";
    public const string LabelOption = "label";
    public const string NameOption = "name";
    public const string CapAdd = "cap-add";
    public const string CapDrop = "cap-drop";
    public const string ServicePorts = "service-ports";
    public const string UseAliases = "use-aliases";

    // Of the other commands.
    public const string AbortOnExit = "abort-on-container-exit";
    public const string AbortOnFailure = "abort-on-container-failure";
    public const string Aggregate = "aggregate";
    public const string AllProjects = "all-projects";

    /// <summary>The format of <c>config</c> that is this command's own: the file as it is, each line with what it becomes on WSLC.</summary>
    public const string Annotated = "annotated";
    public const string AlwaysRecreateDeps = "always-recreate-deps";
    public const string DownProject = "down-project";
    public const string EnvironmentOption = "environment";
    public const string ExitCodeFrom = "exit-code-from";
    public const string Filter = "filter";
    public const string FollowLink = "follow-link";
    public const string Force = "force";
    public const string HashOption = "hash";
    public const string IgnoreBuildable = "ignore-buildable";
    public const string IgnoreMissing = "ignore-missing";
    public const string IgnorePullFailures = "ignore-pull-failures";
    public const string IncludeDeps = "include-deps";
    public const string JsonOption = "json";
    public const string Models = "models";
    public const string Networks = "networks";
    public const string NoInterpolate = "no-interpolate";
    public const string NoRecreate = "no-recreate";
    public const string NoStdin = "no-stdin";
    public const string NoStream = "no-stream";
    public const string NoUp = "no-up";
    public const string Output = "output";
    public const string Policy = "policy";
    public const string Protocol = "protocol";
    public const string PushOption = "push";
    public const string Rmi = "rmi";
    public const string ScaleOption = "scale";
    public const string Signal = "signal";
    public const string SigProxy = "sig-proxy";
    public const string Status = "status";
    public const string StopFirst = "stop";
    public const string Until = "until";
    public const string WatchOption = "watch";
    public const string User = "user";
    public const string Volume = "volume";
    public const string WorkingFolder = "workdir";

    /// <summary>How many words a command takes after it, when it is not any number of services' names: the least and the most, and what they are.</summary>
    private static readonly Dictionary<string, (int Least, int Most, string What)> Words = new(StringComparer.Ordinal)
    {
        ["attach"] = (1, 1, "a service"), ["cp"] = (2, 2, "what to copy and where to, one of them SERVICE:PATH"), ["exec"] = (2, int.MaxValue, "a service and the command to run in its container"),
        ["export"] = (1, 1, "a service"), ["ls"] = (0, 0, "no service's name: it is of every project"), ["port"] = (1, 2, "a service and one of its ports"),
        ["run"] = (1, int.MaxValue, "a service"), ["scale"] = (1, int.MaxValue, "SERVICE=NUMBER"), ["version"] = (0, 0, "no service's name"), ["wait"] = (1, int.MaxValue, "a service"),
    };

    private readonly Dictionary<string, List<string>> _values;
    private readonly HashSet<string> _switches;
    private readonly HashSet<string> _off;
    private readonly List<string> _rest;

    public Arguments(string command, Dictionary<string, List<string>> values, HashSet<string> switches, HashSet<string> off, List<string> rest) =>
        (Command, _values, _switches, _off, _rest) = (command, values, switches, off, rest);

    /// <summary>The command; empty when none was written.</summary>
    public string Command { get; }

    /// <summary>The Compose file named; empty to look for the standard one.</summary>
    public string File => One(FileOption);

    /// <summary>The project's name; empty to take the file's.</summary>
    public string Project => One(ProjectOption);

    /// <summary>The folder the file's relative paths start from; empty for the file's own.</summary>
    public string Directory => One(DirectoryOption);

    public IReadOnlyList<string> Profiles => Values(ProfileOption);

    /// <summary>The files the variables are read from before the folder's own <c>.env</c>, in the order given: a later one wins.</summary>
    public IReadOnlyList<string> EnvFiles => Values(EnvFileOption);

    /// <summary>The services named after the command: it is of them alone. None, of the whole project.</summary>
    public IReadOnlyList<string> Services => RunsInside(Command) ? [.. _rest.Take(1)] : Command == "scale" ? [.. Scales.Keys] : _rest;

    /// <summary>What to run inside the container, as it was written after the service of a <c>run</c> or an <c>exec</c>; empty for the service's own command.</summary>
    public IReadOnlyList<string> Inside => RunsInside(Command) ? [.. _rest.Skip(1)] : [];

    /// <summary>Another agent than this machine's; empty for this machine's.</summary>
    public string Agent => One(AgentOption);

    public string Token => One(TokenOption);

    /// <summary>
    /// Colour on what is printed: <c>auto</c>, <c>always</c> or <c>never</c>;
    /// empty for auto. Never, too, when the older <c>--no-ansi</c> says so or
    /// when the progress asked for is not the one drawn on a terminal
    /// (<c>--progress plain</c>): plain lines are what is printed with no
    /// colour.
    /// </summary>
    public string Ansi =>
        One(AnsiOption) is { Length: > 0 } ansi ? ansi
        : Has("no-ansi") || Has("no-color") || One(ProgressOption) is "plain" or "quiet" or "json" ? "never"
        : "";

    /// <summary>How many lines of each container's log to begin with; 0 for all of them, which is what Compose shows when it is not said (and for <c>all</c>).</summary>
    public int Tail => int.TryParse(One(TailOption), out var lines) && lines > 0 ? lines : 0;

    /// <summary>The moment to read the logs from, as given (<c>--since</c>); empty for none.</summary>
    public string Since => One(SinceOption);

    /// <summary>How a list is printed: <c>table</c> (or nothing) or <c>json</c>.</summary>
    public string Format => One(FormatOption);

    public bool Has(string option) => _switches.Contains(option);

    /// <summary>A switch that is on by itself, put off (<c>--sig-proxy=false</c>).</summary>
    public bool IsOff(string option) => _off.Contains(option);

    /// <summary>
    /// The options given that this command does not do yet, and that would
    /// change what it does: it stops at them.
    /// </summary>
    public IReadOnlyList<string> NotThereYet =>
        ComposeOptions.Of(Command) is { } options ? [.. Given.Where(option => options.Later.Contains(option))] : [];

    /// <summary>The options given that this command does not do and goes on without, since what comes out is the same.</summary>
    public IReadOnlyList<string> LetGo =>
        ComposeOptions.Of(Command) is { } options ? [.. Given.Where(option => options.LetGo.Contains(option))] : [];

    /// <summary>The seconds an option was given; null when it was not.</summary>
    public int? Seconds(string option) => Number(option, "a number of seconds");

    /// <summary>The number an option was given; null when it was not.</summary>
    public int? Number(string option, string what = "a number") =>
        One(option) is not { Length: > 0 } text ? null
        : int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number
        : throw new UsageException($"--{option} is {what}, not '{text}'.");

    /// <summary>The value an option was given, the last one when it was given twice; empty when it was not.</summary>
    public string Last(string option) => One(option);

    public static Arguments Parse(IReadOnlyList<string> args) => new ArgumentReader(args).Read();

    /// <summary>Whether what follows the command's service is a command of the container's own.</summary>
    public static bool RunsInside(string command) => command is "run" or "exec";

    /// <summary>
    /// The command exists, and was given what it takes (its options were
    /// looked at as they were read). Said before the agent is asked for
    /// anything.
    /// </summary>
    public void Check()
    {
        if (ComposeOptions.WhyNot(Command) is { } why)
        {
            throw new UsageException($"'{Command}' cannot be done on WSLC: {why}.");
        }

        if (ComposeOptions.Of(Command) is not { } known)
        {
            throw new UsageException($"Unknown command: {Command}");
        }

        if (Given.FirstOrDefault(option => known.Never.Contains(option)) is { } never)
        {
            throw new UsageException($"wslc-compose {Command} cannot do --{never}: wslc has nothing for it. Nothing was done.");
        }

        if (Words.TryGetValue(Command, out var words) && (_rest.Count < words.Least || _rest.Count > words.Most))
        {
            throw new UsageException($"'{Command}' takes {words.What}.");
        }

        if (NotThereYet is { Count: > 0 } missing)
        {
            throw new UsageException($"wslc-compose {Command} has no {string.Join(", ", missing.Select(option => $"--{option}"))} yet. Nothing was done.");
        }

        if (Format is not ("" or "json") && !(Command == "config" && Format == Annotated) && !(Command is "ps" or "stats" or "volumes" && OutputTemplate.Is(Format)) && Format != (Command switch { "config" => "yaml", "version" => "pretty", _ => "table" }))
        {
            throw new UsageException($"wslc-compose {Command} has --format {(Command == "config" ? "yaml" : Command == "version" ? "pretty" : "table")} and json{(Command is "ps" or "stats" or "volumes" ? ", and templates ({{.Name}})" : "")}, not '{Format}'. Nothing was done.");
        }

        if (Last(Rmi) is not ("" or "local" or "all"))
        {
            throw new UsageException($"--rmi takes local or all, not '{Last(Rmi)}'.");
        }

        _ = (Seconds(TimeoutOption), Seconds(WaitTimeout), Number(IndexOption));
        _ = Scales;
        if (Command is "up" or "create")
        {
            NotTogether(ForceRecreate, NoRecreate);
            NotTogether(AlwaysRecreateDeps, NoRecreate);
            NotTogether(Detach, AbortOnExit);
            NotTogether(Detach, AbortOnFailure);
            NotTogether(Detach, ExitCodeFrom);
            NotTogether(Detach, WatchOption);
            NotTogether(AbortOnExit, AbortOnFailure);
            NotTogether(NoBuild, WatchOption);
            NotTogether(BuildImages, NoBuild);
            NotTogether(Attach, AttachDependencies);
            NotTogether(Detach, Attach);
            NotTogether(Detach, AttachDependencies);
            NotTogether(Wait, Attach);
            NotTogether(Wait, AttachDependencies);
        }
    }

    /// <summary>How many containers of each service were asked for: <c>--scale web=2</c>, or the words of a <c>scale</c>.</summary>
    public Dictionary<string, int> Scales
    {
        get
        {
            var scales = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var pair in Command == "scale" ? _rest : Values(ScaleOption))
            {
                var at = pair.IndexOf('=');
                scales[at > 0 ? pair[..at] : ""] = at > 0 && int.TryParse(pair[(at + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
                    ? number
                    : throw new UsageException($"A scale is SERVICE=NUMBER, not '{pair}'.");
            }

            return scales;
        }
    }

    /// <summary>Two options that ask for opposite things, refused as Compose refuses them.</summary>
    private void NotTogether(string one, string other)
    {
        if (IsGiven(one) && IsGiven(other))
        {
            throw new UsageException($"--{one} and --{other} do not go together.");
        }
    }

    /// <summary>Every value an option was given, in the order written; empty when it was not given.</summary>
    public IReadOnlyList<string> Values(string option) => _values.GetValueOrDefault(option) ?? [];

    public bool IsGiven(string option) => Given.Contains(option);

    /// <summary>Every option given, by its name.</summary>
    private IEnumerable<string> Given => _switches.Concat(_values.Keys);

    /// <summary>An option's value; given twice, the last one.</summary>
    private string One(string option) => Values(option) is { Count: > 0 } given ? given[^1] : "";
}
