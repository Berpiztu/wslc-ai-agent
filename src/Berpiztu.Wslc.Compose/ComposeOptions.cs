using static Berpiztu.Wslc.Compose.Arguments;

namespace Berpiztu.Wslc.Compose;

/// <summary>
/// Compose's commands and the options of each, as <c>docker compose COMMAND
/// --help</c> says them, with what each option gets here. A letter is an
/// option of its command: <c>-v</c> is the volumes of a down and a volume of
/// a run, <c>-t</c> the timeout of a stop and the timestamps of a log.
/// </summary>
/// <param name="Done">Done as asked.</param>
/// <param name="Same">Taken with nothing to do: what they ask for is what happens anyway, or is about something this command does not have.</param>
/// <param name="Later">Not there yet: said, and the command does nothing. Where an option new in Compose goes until it is done.</param>
/// <param name="Letters">The options that have a letter too, by it.</param>
internal sealed record ComposeOptions(string[] Done, string[] Same, string[] Later, Dictionary<char, string> Letters)
{
    /// <summary>Not there, and what comes out is the same without them: said, and the command goes on.</summary>
    public string[] LetGo { get; init; } = [];

    /// <summary>The options of every command: Compose's own, and the two of this one (which agent, and its token).</summary>
    public static readonly ComposeOptions Everywhere = new(
        Done: [FileOption, ProjectOption, DirectoryOption, ProfileOption, EnvFileOption, AgentOption, TokenOption, AnsiOption, "no-ansi", ProgressOption, DryRun, Help, VersionFlag],
        Same: ["compatibility", "all-resources", ParallelOption],
        Later: [],
        Letters: new() { ['f'] = FileOption, ['p'] = ProjectOption, ['h'] = Help, ['v'] = VersionFlag });

    /// <summary>
    /// The commands whose options are known. <c>run</c> is not there yet
    /// (<see cref="Missing"/>); its options are, because what follows its
    /// service is read by them.
    /// </summary>
    private static readonly Dictionary<string, ComposeOptions> Commands = new(StringComparer.Ordinal)
    {
        ["config"] = new(
            Done: [Quiet, ServiceNames, ProfileNames, Images, Volumes, Variables],
            Same: [],
            Later: [FormatOption, "output", "hash", "environment", "models", "networks", "no-consistency", "no-env-resolution", "no-interpolate", "no-normalize",
                "no-path-resolution", "resolve-image-digests", "lock-image-digests"],
            Letters: new() { ['q'] = Quiet, ['o'] = "output" }),
        ["build"] = new(
            Done: [NoCache, Pull, BuildArg],
            Same: [Quiet, "with-dependencies", "compress", "force-rm", "no-rm"],
            Later: ["check", "print", "push", "ssh"],
            Letters: new() { ['q'] = Quiet, ['m'] = "memory" })
        {
            LetGo = ["builder", "memory", "provenance", "sbom"],
        },
        ["up"] = new(
            Done: [Detach, NoStart, RemoveOrphans, NoLogPrefix, Timestamps, "no-color", Yes, BuildImages, NoBuild, Attach, NoAttach, AttachDependencies,
                ForceRecreate, NoDeps, TimeoutOption, Wait, WaitTimeout],
            Same: ["quiet-pull", "quiet-build", "menu"],
            Later: ["no-recreate", "always-recreate-deps", Pull, "scale",
                "abort-on-container-exit", "abort-on-container-failure", "exit-code-from", "renew-anon-volumes", "watch"],
            Letters: new() { ['d'] = Detach, ['t'] = TimeoutOption, ['V'] = "renew-anon-volumes", ['w'] = "watch", ['y'] = Yes }),
        // The agent's down is of every container of the project, the ones the file no longer has among them.
        ["down"] = new(Done: [Volumes, TimeoutOption], Same: [RemoveOrphans], Later: ["rmi"], Letters: new() { ['v'] = Volumes, ['t'] = TimeoutOption }),
        ["start"] = new(Done: [], Same: [], Later: [Wait, WaitTimeout], Letters: []),
        ["stop"] = new(Done: [TimeoutOption], Same: [], Later: [], Letters: new() { ['t'] = TimeoutOption }),
        // A restart is of the services named and of no other.
        ["restart"] = new(Done: [TimeoutOption], Same: [NoDeps], Later: [], Letters: new() { ['t'] = TimeoutOption }),
        ["logs"] = new(
            Done: [Follow, TailOption, Timestamps, SinceOption, NoLogPrefix, "no-color"],
            Same: [],
            Later: ["until", IndexOption],
            Letters: new() { ['f'] = Follow, ['n'] = TailOption, ['t'] = Timestamps }),
        ["ps"] = new(
            Done: [All, Quiet, ServiceNames, FormatOption],
            Same: ["no-trunc"],
            Later: ["filter", "status"],
            Letters: new() { ['a'] = All, ['q'] = Quiet })
        {
            LetGo = ["orphans"],
        },
        ["ls"] = new(Done: [All, Quiet, FormatOption], Same: [], Later: ["filter"], Letters: new() { ['a'] = All, ['q'] = Quiet }),
        ["version"] = new(Done: [Short], Same: [], Later: [FormatOption], Letters: new() { ['f'] = FormatOption }),
        ["run"] = new(
            Done: [],
            Same: [],
            Later: ["build", "cap-add", "cap-drop", Detach, "entrypoint", Env, "env-from-file", Interactive, "label", "name", "no-deps", "no-recreate", NoTty, Publish, Pull,
                Quiet, "quiet-build", "quiet-pull", RemoveOrphans, Remove, "service-ports", Tty, "use-aliases", User, Volume, WorkingFolder],
            Letters: new()
            {
                ['d'] = Detach, ['e'] = Env, ['i'] = Interactive, ['l'] = "label", ['p'] = Publish, ['P'] = "service-ports", ['q'] = Quiet, ['t'] = Tty, ['T'] = NoTty,
                ['u'] = User, ['v'] = Volume, ['w'] = WorkingFolder,
            }),
        ["exec"] = new(
            Done: [Detach, Env, IndexOption, NoTty, User, WorkingFolder],
            // What is typed always goes in, and a terminal is given whenever there is one, as under Compose.
            Same: [Interactive, Tty],
            Later: [Privileged],
            Letters: new() { ['d'] = Detach, ['e'] = Env, ['i'] = Interactive, ['t'] = Tty, ['T'] = NoTty, ['u'] = User, ['w'] = WorkingFolder }),
    };

    /// <summary>Compose's commands that the agent has nothing behind yet: named, so the answer is "not yet" and not "unknown".</summary>
    private static readonly HashSet<string> NotYet = new(StringComparer.Ordinal)
    {
        "attach", "bridge", "commit", "cp", "create", "events", "export", "images", "kill", "pause", "port", "publish", "pull", "push", "rm", "run", "scale",
        "stats", "top", "unpause", "volumes", "wait", "watch",
    };

    /// <summary>The options that are followed by a value. Two more are, after some commands and not after others (<see cref="TakesValue"/>).</summary>
    private static readonly HashSet<string> Valued = new(StringComparer.Ordinal)
    {
        FileOption, ProjectOption, DirectoryOption, ProfileOption, EnvFileOption, AgentOption, TokenOption, AnsiOption, ProgressOption, FormatOption,
        TimeoutOption, WaitTimeout, "scale", "exit-code-from", Attach, NoAttach, BuildArg, "builder", "memory", "ssh", "provenance", "sbom",
        "rmi", "filter", "status", "output", "hash", TailOption, SinceOption, "until", IndexOption,
        "cap-add", "cap-drop", "entrypoint", Env, "env-from-file", "label", "name", Publish, User, Volume, WorkingFolder,
    };

    /// <summary>The options of a command; null for one there are none known of.</summary>
    public static ComposeOptions? Of(string command) => Commands.GetValueOrDefault(command);

    /// <summary>Whether Compose has the command and this one does not do it yet.</summary>
    public static bool Missing(string command) => NotYet.Contains(command);

    /// <summary>Whether it is an option of some command, by its name or by its letter.</summary>
    public static bool IsKnown(string option) =>
        Commands.Values.Any(options => options.Has(option) || (option.Length == 1 && options.Letters.ContainsKey(option[0])));

    /// <summary>
    /// Whether the option is followed by a value. Two of Compose's are after
    /// one command and not after another: <c>--pull</c> is a switch of
    /// <c>build</c> and takes a policy everywhere else, and
    /// <c>--parallel</c> takes a number everywhere but after <c>build</c>,
    /// where it is an old switch.
    /// </summary>
    public static bool TakesValue(string option, string command) =>
        option is Pull or ParallelOption ? command != "build" : Valued.Contains(option);

    public bool Has(string option) => Done.Contains(option) || Same.Contains(option) || Later.Contains(option) || LetGo.Contains(option);
}
