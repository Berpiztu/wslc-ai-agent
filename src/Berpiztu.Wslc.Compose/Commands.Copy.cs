using System.Formats.Tar;
using System.Text.RegularExpressions;
using WslcAgent.ApiClient.Contracts;

namespace Berpiztu.Wslc.Compose;

/// <summary><c>cp</c> and <c>export</c>: what goes between a container and this machine, wherever the agent is, as a tar archive.</summary>
internal sealed partial class Commands
{
    private async Task<int> CopyAsync()
    {
        var (from, to) = (arguments.Services[0], arguments.Services[1]);
        var (source, target) = (InContainer(from), InContainer(to));
        if ((source is null) == (target is null))
        {
            throw new UsageException("cp copies between a service and this machine: SERVICE:PATH on one side, and a path or - on the other.");
        }

        var (service, path) = source ?? target!.Value;
        var project = await _file.ProjectNameAsync(Stop);
        var index = arguments.Number(Arguments.IndexOption);
        var containers = (await Api.GetContainersAsync(cancellationToken: Stop, stats: false)).Containers
            .Where(container => container.Project == project && (container.Service == service || (arguments.Has(Arguments.All) && container.OneOff == service)))
            .Where(container => index is null || container.Number == index)
            .OrderBy(container => container.Number).ToList();
        if (containers.Count == 0)
        {
            throw new CommandFailed($"no container found for service \"{service}\"");
        }

        if (DryRun(containers.Take(source is null ? containers.Count : 1).Select(container => $"would copy {from} to {to} (container {container.Name})")))
        {
            return Program.Ok;
        }

        if (source is not null)
        {
            await using var archive = await Api.ReadContainerArchiveAsync(containers[0].Id, path.EndsWith("/.", StringComparison.Ordinal) ? path[..^2] : path, arguments.Has(Arguments.FollowLink), Stop);
            if (to == "-")
            {
                await using var output = Console.OpenStandardOutput();
                await archive.CopyToAsync(output, Stop);
                return Program.Ok;
            }

            await UnpackAsync(archive, Path.GetFullPath(to), contents: path.EndsWith("/.", StringComparison.Ordinal));
        }
        else
        {
            await SendAsync(from, path, containers);
        }

        Terminal.Aside($"Copied {from} to {to}");
        return Program.Ok;
    }

    private async Task<int> ExportAsync()
    {
        var project = await _file.ProjectNameAsync(Stop);
        var index = arguments.Number(Arguments.IndexOption) ?? 1;
        var container = (await Api.GetProjectContainersAsync(project, Stop)).FirstOrDefault(member => member.Service == arguments.Services[0] && member.Number == index)
            ?? throw new CommandFailed($"no container found for service \"{arguments.Services[0]}\"");
        var file = arguments.Last(Arguments.Output);
        if (file.Length == 0 && !Console.IsOutputRedirected)
        {
            throw new CommandFailed("The export is a tar archive, which a terminal cannot show: name a file with -o, or send the output to one.");
        }

        if (DryRun([$"would export container {container.Name}"]))
        {
            return Program.Ok;
        }

        await using var archive = await Api.ExportContainerFilesystemAsync(container.Id, Stop);
        await using var output = file.Length > 0 ? File.Create(Path.GetFullPath(file)) : Console.OpenStandardOutput();
        await archive.CopyToAsync(output, Stop);
        return Program.Ok;
    }

    /// <summary><c>SERVICE:PATH</c> in its two parts; null for a path of this machine, a drive's letter included.</summary>
    internal static (string Service, string Path)? InContainer(string text) =>
        Placed().Match(text) is { Success: true } placed ? (placed.Groups["service"].Value, placed.Groups["path"].Value) : null;

    [GeneratedRegex(@"^(?<service>[A-Za-z0-9][A-Za-z0-9_.-]+):(?<path>.*)$")]
    private static partial Regex Placed();

    /// <summary>A file, a folder, a folder's contents (<c>dir/.</c>) or an archive read from the input, into each container.</summary>
    private async Task SendAsync(string from, string path, IReadOnlyList<ContainerSummary> containers)
    {
        var packed = Path.GetTempFileName();
        try
        {
            var name = "";
            await using (var file = File.Create(packed))
            {
                if (from == "-")
                {
                    await using var input = Console.OpenStandardInput();
                    await input.CopyToAsync(file, Stop);
                }
                else
                {
                    var contents = from.EndsWith("/.", StringComparison.Ordinal) || from.EndsWith("\\.", StringComparison.Ordinal) || from == ".";
                    var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(from));
                    name = contents ? "" : Path.GetFileName(full);
                    if (Directory.Exists(full))
                    {
                        await TarFile.CreateFromDirectoryAsync(full, file, includeBaseDirectory: !contents, Stop);
                    }
                    else if (File.Exists(full))
                    {
                        await using var writer = new TarWriter(file, leaveOpen: true);
                        await writer.WriteEntryAsync(full, name, Stop);
                    }
                    else
                    {
                        throw new CommandFailed($"No such file or folder: {full}");
                    }
                }
            }

            foreach (var container in containers)
            {
                await using var archive = File.OpenRead(packed);
                await Api.WriteContainerArchiveAsync(container.Id, path, name, archive, Stop);
            }
        }
        finally
        {
            File.Delete(packed);
        }
    }

    /// <summary>
    /// The archive into <paramref name="target"/>, as a copy goes: under its
    /// own name in a folder that is there, or under the new name when there is
    /// none; and what is in it alone when the contents were asked for. Nothing
    /// is written outside the target, whatever a name in the archive says.
    /// </summary>
    internal static async Task UnpackAsync(Stream archive, string target, bool contents)
    {
        var root = contents || Directory.Exists(target) ? target : null;
        await using var reader = new TarReader(archive);
        while (await reader.GetNextEntryAsync() is { } entry)
        {
            var parts = entry.Name.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(part => part != ".").ToList();
            if (parts.Count == 0 || (contents && parts.Count == 1 && entry.EntryType == TarEntryType.Directory))
            {
                continue;
            }

            var beneath = root is not null && !contents ? parts : parts.Skip(1).ToList();
            var place = Path.GetFullPath(Path.Combine([root ?? target, .. beneath]));
            if (place != (root ?? target) && !place.StartsWith(Path.TrimEndingDirectorySeparator(root ?? target) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new CommandFailed($"Not copied: {entry.Name} would be written outside {target}.");
            }

            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(place);
            }
            else if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(place)!);
                await entry.ExtractToFileAsync(place, overwrite: true);
            }
            else
            {
                Terminal.Warning($"Not copied, neither a file nor a folder: {entry.Name}");
            }
        }
    }
}
