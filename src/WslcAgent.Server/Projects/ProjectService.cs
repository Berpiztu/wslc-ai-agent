using System.Collections;
using System.Text.RegularExpressions;
using WslcAgent.ApiClient.Contracts;
using WslcAgent.Mcp;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Projects;

/// <summary>
/// Compose files on the agent's machine: found, read with the <c>.env</c>
/// beside them, and handed to <see cref="ComposeReader"/>. A file given as
/// text has no folder, and is read with the variables alone. A folder may
/// hold several Compose files: the one with a standard name is taken, as
/// Compose does, and the others are said, so the user can ask for one of them
/// by its own path. A file that names a network or a volume as external is
/// read knowing which of them the machine has, so one that is missing is
/// said on its line: asked of the two services that list them, when the
/// agent gives them (a reading with none, as a test's, says nothing of it).
/// </summary>
public sealed partial class ProjectService(INetworkService? networks = null, IVolumeService? volumes = null, ProjectContexts? contexts = null, ProjectStore? store = null) : IProjectService
{
    /// <summary>The names a Compose file goes by in its folder, in the order Compose looks for them.</summary>
    private static readonly string[] FileNames = ["compose.yaml", "compose.yml", "docker-compose.yaml", "docker-compose.yml"];

    /// <summary>A file larger than this is not a Compose file: not opened to find out.</summary>
    private const long LargestFile = 1024 * 1024;

    /// <summary>
    /// The file is read. One given as text with no folder is read again from
    /// the folder its project was last saved with, when the agent has that
    /// project (only the reading says which project the file is), or else
    /// from the folder it is in on the machine it came from, the same path
    /// here. And one
    /// that names something external is read again with what the machine
    /// has, since only then is there anything to look for. Most files are
    /// read once and cost no question to <c>wslc</c>.
    /// </summary>
    public async Task<ComposePlan> PlanAsync(ComposePlanRequest request, CancellationToken cancellationToken = default)
    {
        var sent = Sent(request);
        var plan = Plan(request, null, sent);
        if (KeptFolder(request, plan) is { } kept)
        {
            request = request with { Folder = kept };
            plan = Plan(request, null, sent);
        }
        else if (request.Path.Trim().Length == 0 && request.Folder.Trim().Length == 0 && (request.ClientFolder ?? "").Trim() is { Length: > 0 } same)
        {
            // A project new to this machine, from a file of another: it lives here where it
            // lives there, at the same path, which is what its relative paths were written for.
            request = request with { Folder = same };
            plan = Plan(request, null, sent);
        }

        return (plan.Networks.Any(network => network.External) || plan.Volumes.Any(volume => volume.External))
            && await ThereAsync(cancellationToken) is { } there
            ? Plan(request, there, sent)
            : plan;
    }

    /// <summary>
    /// The folder of this machine a file given as text is read from when it
    /// names none: the one its project was last saved with. It is how a
    /// client on another machine brings up again a project that lives here
    /// (its mounts, its <c>.env</c>, its <c>env_file</c> are this machine's),
    /// sending only what changed on its side, the file and what it is built
    /// from. Null when the request has its own folder, the agent keeps no
    /// such project, or the folder it was saved with is gone.
    /// </summary>
    private string? KeptFolder(ComposePlanRequest request, ComposePlan plan)
    {
        if (store is null || request.Path.Trim().Length > 0 || request.Folder.Trim().Length > 0)
        {
            return null;
        }

        try
        {
            var kept = store.Read(plan.Name);
            var folder = kept is null ? ""
                : kept.Folder.Length > 0 ? kept.Folder
                : kept.File.Length > 0 ? Path.GetDirectoryName(kept.File) ?? ""
                : "";
            return folder.Length > 0 && Directory.Exists(folder) ? folder : null;
        }
        catch (ArgumentException)
        {
            // A name no project is kept under.
            return null;
        }
    }

    /// <summary>
    /// The build contexts the request names, each as the file writes it with
    /// where its list is kept, or will be: a context named by its id is read
    /// the same before it is sent and after, and the build itself says so if
    /// it finds none. An empty path for one named with no id, which the
    /// client only says it will send.
    /// </summary>
    private Dictionary<string, string>? Sent(ComposePlanRequest request) =>
        request.Contexts is not { Count: > 0 } named || contexts is null
            ? null
            : named.ToDictionary(context => context.Key, context => contexts.PathFor(context.Value ?? ""), StringComparer.Ordinal);

    /// <summary>The networks and the volumes on the machine, by name; null when they cannot be asked for (no services given, <c>wslc</c> not there, its session stopped): the file is still read, without that check.</summary>
    private async Task<Machine?> ThereAsync(CancellationToken cancellationToken)
    {
        if (networks is null || volumes is null)
        {
            return null;
        }

        try
        {
            return new Machine(
                (await networks.ListAsync(cancellationToken)).Networks.Select(network => network.Name).ToHashSet(StringComparer.Ordinal),
                (await volumes.ListAsync(cancellationToken)).Volumes.Select(volume => volume.Name).ToHashSet(StringComparer.Ordinal));
        }
        catch (Exception ex) when (ex is WslcException or WslcNotFoundException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>What the machine has that a file may name as external.</summary>
    private sealed record Machine(HashSet<string> Networks, HashSet<string> Volumes);

    private static ComposePlan Plan(ComposePlanRequest request, Machine? there, Dictionary<string, string>? sent)
    {
        var path = request.Path.Trim();
        var context = Context(request.Folder);
        var notes = new List<string>();

        // Not an error: a project brought to a machine for the first time names the folder it
        // will live in before anything is there. What it mounts is made when its containers start.
        if (context.Length > 0 && !Directory.Exists(context))
        {
            notes.Add($"The context {context} is not on this machine yet: the folders the file mounts under it are made when its containers start; its .env, its env_file and a build from a folder of it have nothing to read there.");
        }

        if (path.Length == 0)
        {
            return request.Yaml.Trim().Length > 0
                ? Noted(ComposeReader.Read(Whole(request.Yaml, (request.ClientFolder ?? "").Trim() is { Length: > 0 } written ? written : context, request), Source(request, context, there, sent)), notes)
                : throw new ArgumentException("A Compose file is required: its path on this machine, or its text.");
        }

        var file = Find(path);
        var beside = Path.GetDirectoryName(file) ?? "";
        var folder = context.Length > 0 ? context : beside;
        var name = Path.GetFileName(file);
        var plan = ComposeReader.Read(Whole(File.ReadAllText(file), beside, request), Source(request, folder, there, sent), file);

        // Read over the file only when it is asked for, as wslc-compose does when it is given no file: otherwise the plan says whose it is.
        var overriding = Path.Combine(beside, Path.GetFileNameWithoutExtension(name) + ".override" + Path.GetExtension(name));
        if (File.Exists(overriding) && !(request.Others ?? []).Any(other => string.Equals(other.Path, overriding, StringComparison.OrdinalIgnoreCase)))
        {
            notes.Add($"{Path.GetFileName(overriding)} is beside the file and is not read yet: this is the plan of {name} alone.");
        }

        // A folder was given and it holds more than the file taken: said, so another can be asked for.
        var others = Directory.Exists(Path.GetFullPath(path))
            ? Candidates(beside).Where(other => other != file).Select(other => Path.GetFileName(other)).ToList()
            : new List<string>();
        if (others.Count > 0)
        {
            notes.Add($"This folder holds other Compose files too: {string.Join(", ", others)}. {name} was read; give a file's own path to read another.");
        }

        return Noted(plan, notes);
    }

    /// <summary>The file with the others over it, and with what they include and extend: files of the caller's, sent with it, or of this machine.</summary>
    private static string Whole(string text, string folder, ComposePlanRequest request) =>
        ComposeFiles.Whole(
        [
            new ComposeFiles.Written(text, folder),
            .. (request.Others ?? []).Select(other => other.Path.Trim() is { Length: > 0 } path
                ? new ComposeFiles.Written(ReadFile(path) ?? throw new ArgumentException($"Not a file on this machine: {path}"), Path.GetDirectoryName(Path.GetFullPath(path)) ?? folder)
                : new ComposeFiles.Written(other.Yaml, folder)),
        ], path => request.Files?.FirstOrDefault(file => string.Equals(file.Key, path, StringComparison.OrdinalIgnoreCase)).Value ?? ReadFile(path));

    /// <summary>The plan with what is to be said of the file as a whole, among its warnings and above its lines.</summary>
    private static ComposePlan Noted(ComposePlan plan, List<string> notes) =>
        notes.Count == 0 ? plan : plan with { Warnings = [.. plan.Warnings, .. notes], Notes = [.. plan.Notes, .. notes] };

    /// <summary>The context asked for, as a full path of this machine: everything relative is read from it. It may not be there yet (<see cref="Plan"/> says so).</summary>
    private static string Context(string folder)
    {
        var text = folder.Trim();
        return text.Length == 0 ? "" : Path.GetFullPath(text);
    }

    /// <summary>
    /// The Compose file a path names: the file itself, or the one in that
    /// folder. In a folder the standard name wins, as with Compose; with none
    /// of them there, a single Compose file is taken and several are a
    /// question only the user can answer.
    /// </summary>
    private static string Find(string path)
    {
        var full = Path.GetFullPath(path);
        if (File.Exists(full))
        {
            return full;
        }

        if (!Directory.Exists(full))
        {
            throw new ArgumentException($"Not a file or a folder on this machine: {path}");
        }

        var candidates = Candidates(full);
        if (candidates.FirstOrDefault(IsStandardName) is { } standard)
        {
            return standard;
        }

        return candidates.Count switch
        {
            1 => candidates[0],
            0 => throw new ArgumentException($"No Compose file in {path}: no .yaml or .yml there names any services."),
            _ => throw new ArgumentException($"{path} holds several Compose files and none has a standard name ({string.Join(", ", FileNames)}): {string.Join(", ", candidates.Select(candidate => Path.GetFileName(candidate)))}. Give the path of the one to read."),
        };
    }

    /// <summary>
    /// The Compose files of a folder, by their full paths: those with a
    /// standard name first, in the order Compose looks for them, then the
    /// others by name. An override is not one: it is read with its file.
    /// </summary>
    private static List<string> Candidates(string folder) =>
        Directory.EnumerateFiles(folder)
            .Where(file => Path.GetExtension(file).ToLowerInvariant() is ".yaml" or ".yml")
            .Where(file => !Path.GetFileNameWithoutExtension(file).EndsWith(".override", StringComparison.OrdinalIgnoreCase))
            .Where(NamesServices)
            .OrderBy(StandardRank)
            .ThenBy(file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static bool IsStandardName(string file) => StandardRank(file) < FileNames.Length;

    /// <summary>Where a file's name stands among the standard ones; past them all when it is not one.</summary>
    private static int StandardRank(string file)
    {
        var rank = Array.IndexOf(FileNames, Path.GetFileName(file).ToLowerInvariant());
        return rank < 0 ? FileNames.Length : rank;
    }

    /// <summary>A Compose file names its services at the top: what tells it from the other YAML files a folder holds.</summary>
    private static bool NamesServices(string file)
    {
        try
        {
            return new FileInfo(file).Length <= LargestFile && ServicesKey().IsMatch(File.ReadAllText(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"^services\s*:", RegexOptions.Multiline)]
    private static partial Regex ServicesKey();

    /// <summary>
    /// What the file's <c>${NAME}</c> are read with, in Compose's own order:
    /// the folder's <c>.env</c>, the environment over it (the agent's, which
    /// is the user's session), and the variables given with the request over
    /// both.
    /// </summary>
    private static ComposeSource Source(ComposePlanRequest request, string folder, Machine? there, Dictionary<string, string>? sent)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        if (folder.Length > 0 && ReadFile(Path.Combine(folder, ".env")) is { } env)
        {
            foreach (var pair in ComposeReader.ParseEnvFile(env))
            {
                variables[pair.Key] = pair.Value;
            }
        }

        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && entry.Value is string value)
            {
                variables[key] = value;
            }
        }

        foreach (var pair in request.Variables ?? [])
        {
            var equals = pair.IndexOf('=');
            if (equals > 0)
            {
                variables[pair[..equals].Trim()] = pair[(equals + 1)..];
            }
        }

        var services = (request.Services ?? []).Select(name => name.Trim()).Where(name => name.Length > 0).ToHashSet(StringComparer.Ordinal);
        return new ComposeSource(request.Name, folder, variables, (request.Profiles ?? []).ToHashSet(StringComparer.Ordinal), ReadFile, ListFolder, services, there?.Networks, there?.Volumes, sent, request.NoDependencies, request.Model);
    }

    private static string? ReadFile(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    /// <summary>A folder's entries, each with where it leads when it is a link (a junction, a symbolic link); null when it is not a folder, or cannot be read.</summary>
    private static IReadOnlyList<HostEntry>? ListFolder(string path)
    {
        try
        {
            return Directory.Exists(path)
                ? [.. new DirectoryInfo(path).EnumerateFileSystemInfos().Select(entry => new HostEntry(entry.Name, entry.LinkTarget is { } link ? Path.GetFullPath(link, path) : ""))]
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
