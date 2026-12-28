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

    /// <summary>
    /// The container's whole filesystem, without what is mounted in it.
    /// <c>wslc</c> exports only one that is stopped: of one that runs, it is
    /// packed from the session, through any of its processes.
    /// </summary>
    public Task<Stream> ExportAsync(string container, CancellationToken cancellationToken) =>
        StagedAsync(async folder =>
        {
            var archive = Path.Combine(folder, "export.tar");
            var id = WslcArgs.Require(container, "container");
            var inspected = ContainerInspection.Parse(await wslc.RunAsync(["container", "inspect", id, "--format", "json"], cancellationToken: cancellationToken));
            if (inspected.IsRunning)
            {
                await PackRunningAsync(inspected.Id, archive, cancellationToken);
            }
            else
            {
                await wslc.RunAsync(["container", "export", "--output", archive, id], CopyTime, cancellationToken);
            }

            return archive;
        });

    private async Task PackRunningAsync(string id, string archive, CancellationToken cancellationToken)
    {
        // A process says its container in its control group, and has its filesystem under /proc.
        var script = $"p=$(grep -ls {id} /proc/[0-9]*/cgroup | cut -d/ -f3 | head -1); [ -n \"$p\" ] && exec tar -C /proc/$p/root --one-file-system -cf - .";
        using var session = wslc.StartAttached(["system", "session", "run", "sh", "-c", script], terminal: false);
        using var stop = cancellationToken.Register(session.Kill);
        session.RawInput.Dispose();
        var errors = session.RawError is { } raw ? new StreamReader(raw).ReadToEndAsync(cancellationToken) : Task.FromResult("");
        await using (var file = File.Create(archive))
        {
            await session.RawOutput.CopyToAsync(file, cancellationToken);
        }

        await session.WaitForExitAsync(cancellationToken);

        // 1 is a file that changed while it was read, which a container that runs has.
        if (session.ExitCode > 1 || new FileInfo(archive).Length == 0)
        {
            throw new InvalidOperationException($"The filesystem of the container could not be packed: {(await errors).Trim()}");
        }
    }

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
