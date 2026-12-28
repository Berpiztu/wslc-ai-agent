using static Berpiztu.Wslc.Compose.Arguments;

namespace Berpiztu.Wslc.Compose;

/// <summary>
/// Compose's commands and the options of each, as <c>docker compose COMMAND
/// --help</c> says them, with what each option gets here. A letter is an
/// option of its command: <c>-v</c> is the volumes of a down and a volume of
/// a run, <c>-t</c> the timeout of a stop and the timestamps of a log.
/// A test holds the table against Compose's own list, so an option new in it
/// is not missed.
/// </summary>
/// <param name="Done">Done as asked.</param>
/// <param name="Letters">The options that have a letter too, by it.</param>
internal sealed record ComposeOptions(string[] Done, Dictionary<char, string> Letters)
{
    /// <summary>Taken with nothing to do: what they ask for is what happens anyway, or is about something this command does not have.</summary>
    public string[] Same { get; init; } = [];

    /// <summary>Not there yet: said, and the command does nothing. Where an option new in Compose goes until it is done.</summary>
    public string[] Later { get; init; } = [];

    /// <summary>What <c>wslc</c> has nothing for: said so, and the command does nothing.</summary>
    public string[] Never { get; init; } = [];

    /// <summary>Not there, and what comes out is the same without them: said, and the command goes on.</summary>
    public string[] LetGo { get; init; } = [];

    /// <summary>The options of every command: Compose's own, and the two of this one (which agent, and its token).</summary>
    public static readonly ComposeOptions Everywhere = new(
        [FileOption, ProjectOption, DirectoryOption, ProfileOption, EnvFileOption, AgentOption, TokenOption, AnsiOption, "no-ansi", ProgressOption, DryRun, Help, VersionFlag],
        new() { ['f'] = FileOption, ['p'] = ProjectOption, ['h'] = Help, ['v'] = VersionFlag })
    {
        Same = ["compatibility", "all-resources", ParallelOption, "verbose"],
    };

    private static readonly Dictionary<string, ComposeOptions> Commands = new(StringComparer.Ordinal)
    {
        ["attach"] = new([IndexOption, NoStdin, SigProxy], []) { Never = ["detach-keys"] },
        ["build"] = new([NoCache, Pull, BuildArg, PushOption], new() { ['q'] = Quiet, ['m'] = "memory" })
        {
            Same = [Quiet, "with-dependencies", "compress", "force-rm", "no-rm"], Never = ["check", "print", "ssh"], LetGo = ["builder", "memory", "provenance", "sbom"],
        },
        ["config"] = new([Quiet, ServiceNames, ProfileNames, Images, Volumes, Variables, Networks, Models, EnvironmentOption, HashOption, FormatOption, Output, NoInterpolate, "no-normalize", "no-path-resolution", "no-env-resolution"], new() { ['q'] = Quiet, ['o'] = Output })
        {
            // What the agent cannot read it refuses before anything is printed.
            Same = ["no-consistency"], Never = ["lock-image-digests", "resolve-image-digests"],
        },
        ["cp"] = new([All, FollowLink, IndexOption], new() { ['a'] = "archive", ['L'] = FollowLink }) { Same = ["archive"] },
        ["create"] = new([BuildImages, ForceRecreate, NoBuild, NoRecreate, Pull, RemoveOrphans, ScaleOption, Yes], new() { ['y'] = Yes }) { Same = ["quiet-pull"] },
        // The agent's down is of every container of the project, the ones the file no longer has among them.
        ["down"] = new([Volumes, TimeoutOption, Rmi], new() { ['v'] = Volumes, ['t'] = TimeoutOption }) { Same = [RemoveOrphans] },
        ["events"] = new([JsonOption, SinceOption, Until], []),
        // What is typed always goes in, and a terminal is given whenever there is one, as under Compose.
        ["exec"] = new([Detach, Env, IndexOption, NoTty, User, WorkingFolder], new() { ['d'] = Detach, ['e'] = Env, ['i'] = Interactive, ['t'] = Tty, ['T'] = NoTty, ['u'] = User, ['w'] = WorkingFolder })
        {
            Same = [Interactive, Tty], Never = ["privileged"],
        },
        ["export"] = new([IndexOption, Output], new() { ['o'] = Output }),
        ["images"] = new([FormatOption, Quiet], new() { ['q'] = Quiet }),
        ["kill"] = new([RemoveOrphans, Signal], new() { ['s'] = Signal }),
        ["logs"] = new([Follow, TailOption, Timestamps, SinceOption, Until, IndexOption, NoLogPrefix, "no-color"], new() { ['f'] = Follow, ['n'] = TailOption, ['t'] = Timestamps }),
        ["ls"] = new([All, Quiet, FormatOption, Filter], new() { ['a'] = All, ['q'] = Quiet }),
        ["port"] = new([IndexOption, Protocol], []),
        ["ps"] = new([All, Quiet, ServiceNames, FormatOption, Filter, Status], new() { ['a'] = All, ['q'] = Quiet }) { Same = ["no-trunc"], LetGo = ["orphans"] },
        ["pull"] = new([IgnoreBuildable, IgnorePullFailures, IncludeDeps, Policy, Quiet], new() { ['q'] = Quiet }),
        ["push"] = new([IgnoreMissing, IncludeDeps, Quiet], new() { ['q'] = Quiet }),
        // A restart is of the services named and of no other.
        ["restart"] = new([TimeoutOption], new() { ['t'] = TimeoutOption }) { Same = [NoDeps] },
        ["rm"] = new([Force, StopFirst, Volumes], new() { ['f'] = Force, ['s'] = StopFirst, ['v'] = Volumes }),
        ["run"] = new(
            [BuildImages, CapAdd, CapDrop, Detach, Entrypoint, Env, EnvFromFile, LabelOption, NameOption, NoDeps, NoRecreate, NoTty, Publish, Pull, Quiet, RemoveOrphans, Remove, ServicePorts, UseAliases,
                User, Volume, WorkingFolder],
            new()
            {
                ['d'] = Detach, ['e'] = Env, ['i'] = Interactive, ['l'] = LabelOption, ['p'] = Publish, ['P'] = ServicePorts, ['q'] = Quiet, ['t'] = Tty, ['T'] = NoTty,
                ['u'] = User, ['v'] = Volume, ['w'] = WorkingFolder,
            })
        {
            Same = [Interactive, Tty, "quiet-build", "quiet-pull"],
        },
        ["scale"] = new([NoDeps], []),
        ["start"] = new([Wait, WaitTimeout], []),
        ["stats"] = new([Aggregate, All, AllProjects, FormatOption, NoStream], new() { ['a'] = All }) { Same = ["no-trunc"] },
        ["stop"] = new([TimeoutOption], new() { ['t'] = TimeoutOption }),
        ["top"] = new([], []),
        ["up"] = new(
            [Detach, NoStart, RemoveOrphans, NoLogPrefix, Timestamps, "no-color", Yes, BuildImages, NoBuild, Attach, NoAttach, AttachDependencies, ForceRecreate, NoRecreate, NoDeps, TimeoutOption, Wait,
                WaitTimeout, Pull, ScaleOption, AbortOnExit, AbortOnFailure, ExitCodeFrom, WatchOption, AlwaysRecreateDeps],
            new() { ['d'] = Detach, ['t'] = TimeoutOption, ['V'] = "renew-anon-volumes", ['w'] = WatchOption, ['y'] = Yes })
        {
            // A container recreated here is made anew, its anonymous volumes with it.
            Same = ["quiet-pull", "quiet-build", "menu", "renew-anon-volumes"],
        },
        ["version"] = new([Short, FormatOption], new() { ['f'] = FormatOption }),
        ["volumes"] = new([FormatOption, Quiet], new() { ['q'] = Quiet }),
        ["wait"] = new([DownProject], []),
        ["watch"] = new([NoUp, Quiet], []) { Same = ["prune"] },
    };

    /// <summary>Compose's commands that WSLC has nothing to do them with, and why.</summary>
    private static readonly Dictionary<string, string> Impossible = new(StringComparer.Ordinal)
    {
        ["bridge"] = "it turns a project into files for other platforms with Docker's own images",
        ["commit"] = "wslc cannot make an image from a container",
        ["pause"] = "wslc cannot pause a container",
        ["publish"] = "wslc cannot put a Compose file in a registry",
        ["unpause"] = "wslc cannot pause a container",
    };

    /// <summary>The options that are followed by a value. Three more are, after some commands and not after others (<see cref="TakesValue"/>).</summary>
    private static readonly HashSet<string> Valued = new(StringComparer.Ordinal)
    {
        FileOption, ProjectOption, DirectoryOption, ProfileOption, EnvFileOption, AgentOption, TokenOption, AnsiOption, ProgressOption, FormatOption,
        TimeoutOption, WaitTimeout, ScaleOption, ExitCodeFrom, Attach, NoAttach, BuildArg, "builder", "memory", "ssh", "provenance", "sbom",
        Rmi, Filter, Status, Output, HashOption, TailOption, SinceOption, Until, IndexOption, "detach-keys",
        CapAdd, CapDrop, Entrypoint, Env, EnvFromFile, LabelOption, NameOption, Publish, User, Volume, WorkingFolder, Signal, Protocol, Policy,
    };

    public static IEnumerable<string> Names => Commands.Keys.Concat(Impossible.Keys);

    /// <summary>The options of a command; null for one there are none known of.</summary>
    public static ComposeOptions? Of(string command) => Commands.GetValueOrDefault(command);

    /// <summary>Why a command of Compose's cannot be done; null for any other.</summary>
    public static string? WhyNot(string command) => Impossible.GetValueOrDefault(command);

    /// <summary>Whether it is an option of some command, by its name or by its letter.</summary>
    public static bool IsKnown(string option) =>
        Commands.Values.Any(options => options.Has(option) || (option.Length == 1 && options.Letters.ContainsKey(option[0])));

    /// <summary>
    /// Whether the option is followed by a value. Some of Compose's are after
    /// one command and not after another: <c>--pull</c> is a switch of
    /// <c>build</c> and takes a policy everywhere else, and
    /// <c>--parallel</c> takes a number everywhere but after <c>build</c>,
    /// where it is an old switch.
    /// </summary>
    public static bool TakesValue(string option, string command) =>
        option is Pull or ParallelOption ? command != "build" : Valued.Contains(option);

    public bool Has(string option) => Done.Contains(option) || Same.Contains(option) || Later.Contains(option) || Never.Contains(option) || LetGo.Contains(option);
}
