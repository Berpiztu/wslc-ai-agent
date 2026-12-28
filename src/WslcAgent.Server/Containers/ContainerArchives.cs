using System.Formats.Tar;
using Microsoft.Extensions.Options;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Containers;

/// <summary>
/// What a container holds as a tar archive, and an archive into a container:
/// how a caller on any machine copies files and folders (<c>wslc-compose cp</c>)
/// or takes the whole of it (<c>export</c>). <c>wslc</c> copies between a
/// container and a path of this machine, so each passes through a folder of
/// the agent's, which goes as soon as it is over.
/// </summary>
public sealed class ContainerArchives(IWslcRunner wslc, IOptions<WslcOptions> options)
{
    private static readonly TimeSpan CopyTime = TimeSpan.FromHours(2);

    /// <summary>A path of the container as an archive: one entry of its name, with what is under it when it is a folder.</summary>
    public async Task<Stream> ReadAsync(string container, string path, bool followLink, CancellationToken cancellationToken)
    {
        var from = path.TrimEnd('/') is { Length: > 0 } trimmed ? trimmed : "/";
        return await StagedAsync(async folder =>
        {
            var staged = Directory.CreateDirectory(Path.Combine(folder, "files")).FullName;
            var args = new List<string> { "container", "cp" }.Flag("--follow-link", followLink);
            args.AddRange([$"{WslcArgs.Require(container, "container")}:{from}", staged]);
            await wslc.RunAsync(args, CopyTime, cancellationToken);
            var archive = Path.Combine(folder, "files.tar");
            await TarFile.CreateFromDirectoryAsync(staged, archive, includeBaseDirectory: false, cancellationToken);
            return archive;
        });
    }

    /// <summary>The container's whole filesystem.</summary>
    public Task<Stream> ExportAsync(string container, CancellationToken cancellationToken) =>
        StagedAsync(async folder =>
        {
            var archive = Path.Combine(folder, "export.tar");
            await wslc.RunAsync(["container", "export", "--output", archive, WslcArgs.Require(container, "container")], CopyTime, cancellationToken);
            return archive;
        });

    /// <summary>
    /// An archive into a container. With a <paramref name="name"/>, the one
    /// entry of that name is copied to <paramref name="path"/> as a file or a
    /// folder is (into it when it is a folder that is there, or under that
    /// name); with none, the archive is unpacked in the folder <paramref name="path"/>.
    /// </summary>
    public async Task WriteAsync(string container, string path, string name, Stream archive, CancellationToken cancellationToken)
    {
        var id = WslcArgs.Require(container, "container");
        if (name.Length == 0)
        {
            await wslc.StreamAsync(["container", "cp", "-", $"{id}:{path}"], _ => { }, cancellationToken, archive);
            return;
        }

        if (name is "." or ".." || name.AsSpan().IndexOfAny('/', '\\') >= 0)
        {
            throw new ArgumentException($"Not the name of a file or a folder: {name}");
        }

        await using var nothing = await StagedAsync(async folder =>
        {
            var staged = Directory.CreateDirectory(Path.Combine(folder, "files")).FullName;
            await TarFile.ExtractToDirectoryAsync(archive, staged, overwriteFiles: true, cancellationToken);
            await wslc.RunAsync(["container", "cp", Path.Combine(staged, name), $"{id}:{path}"], CopyTime, cancellationToken);
            var done = Path.Combine(folder, "done");
            await File.WriteAllBytesAsync(done, [], cancellationToken);
            return done;
        });
    }

    /// <summary>A file made in a folder of its own, open to be read; the folder goes when it is closed, or when it could not be made.</summary>
    private async Task<Stream> StagedAsync(Func<string, Task<string>> make)
    {
        var folder = Directory.CreateDirectory(Path.Combine(options.Value.DataDirectory, "copies", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            return new StagedFile(await make(folder), folder);
        }
        catch
        {
            Remove(folder);
            throw;
        }
    }

    private static void Remove(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Held by another program for a moment: a folder left over is only room taken.
        }
    }

    private sealed class StagedFile(string path, string folder) : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            Remove(folder);
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            Remove(folder);
        }
    }
}
