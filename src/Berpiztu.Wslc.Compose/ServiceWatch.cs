using System.Collections.Concurrent;
using System.Formats.Tar;
using System.IO.Enumeration;
using WslcAgent.ApiClient;
using WslcAgent.ApiClient.Contracts;

namespace Berpiztu.Wslc.Compose;

/// <summary>
/// <c>watch</c>: what each service's <c>develop.watch</c> asks for as the
/// files here change. Copied into its containers (<c>sync</c>), copied and
/// the service started again (<c>sync+restart</c>), started again, or its
/// image built and its container made again (<c>rebuild</c>, which is an
/// <paramref name="rebuild"/> of the service). The changes of a moment are
/// taken together, so a save of many files is one work.
/// </summary>
internal sealed class ServiceWatch(WslcAgentApi api, string project, string folder, Func<string, Task> rebuild, CancellationToken stop)
{
    private static readonly TimeSpan Settled = TimeSpan.FromMilliseconds(500);

    private readonly ConcurrentQueue<(ComposeService Service, ComposeWatch Rule, string File)> _changes = new();

    public async Task FollowAsync(IReadOnlyList<ComposeService> services)
    {
        var watchers = new List<FileSystemWatcher>();
        try
        {
            foreach (var (service, rule) in services.SelectMany(service => (service.Watch ?? []).Select(rule => (service, rule))))
            {
                watchers.Add(Watcher(service, rule));
                if (rule.InitialSync && rule.Action.StartsWith("sync", StringComparison.Ordinal))
                {
                    await SyncAllAsync(service, rule);
                }
            }

            Terminal.Aside("Watch enabled. Ctrl+C ends it.");
            while (true)
            {
                await Task.Delay(Settled, stop);
                var changes = new HashSet<(ComposeService Service, ComposeWatch Rule, string File)>();
                while (_changes.TryDequeue(out var change))
                {
                    changes.Add(change);
                }

                foreach (var of in changes.GroupBy(change => change.Service.Name, StringComparer.Ordinal))
                {
                    await AnswerAsync(of.Key, [.. of]);
                }
            }
        }
        finally
        {
            watchers.ForEach(watcher => watcher.Dispose());
        }
    }

    private FileSystemWatcher Watcher(ComposeService service, ComposeWatch rule)
    {
        var path = Path.GetFullPath(rule.Path, folder);
        var isFile = File.Exists(path);
        if (!isFile && !Directory.Exists(path))
        {
            throw new CommandFailed($"{service.Name}: there is no {path} to watch.");
        }

        var watcher = isFile ? new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path)) : new FileSystemWatcher(path) { IncludeSubdirectories = true };
        void Note(string file)
        {
            if (!Directory.Exists(file) && !IsIgnored(isFile ? Path.GetFileName(file) : Path.GetRelativePath(path, file), rule.Ignore) && IsIncluded(isFile ? Path.GetFileName(file) : Path.GetRelativePath(path, file), rule.Include))
            {
                _changes.Enqueue((service, rule, file));
            }
        }

        watcher.Changed += (_, change) => Note(change.FullPath);
        watcher.Created += (_, change) => Note(change.FullPath);
        watcher.Deleted += (_, change) => Note(change.FullPath);
        watcher.Renamed += (_, change) =>
        {
            Note(change.OldFullPath);
            Note(change.FullPath);
        };
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    /// <summary>Git's own folder, and what the rule leaves out: a name anywhere, or a path from the one watched.</summary>
    internal static bool IsIgnored(string relative, IReadOnlyList<string> ignore)
    {
        var path = relative.Replace('\\', '/');
        return path.Split('/').Contains(".git") || Matches(path, ignore);
    }

    /// <summary>Everything, when the rule names nothing of its own.</summary>
    internal static bool IsIncluded(string relative, IReadOnlyList<string>? include) => include is not { Count: > 0 } || Matches(relative.Replace('\\', '/'), include);

    private static bool Matches(string path, IReadOnlyList<string> patterns)
    {
        var parts = path.Split('/');
        return patterns.Select(pattern => pattern.Trim().TrimEnd('/')).Where(pattern => pattern.Length > 0).Any(pattern =>
            FileSystemName.MatchesSimpleExpression(pattern, path) || path.StartsWith($"{pattern.TrimStart('.', '/')}/", StringComparison.Ordinal)
            || (!pattern.Contains('/') && parts.Any(part => FileSystemName.MatchesSimpleExpression(pattern, part))));
    }

    private async Task AnswerAsync(string service, IReadOnlyList<(ComposeService Service, ComposeWatch Rule, string File)> changes)
    {
        try
        {
            if (changes.Any(change => change.Rule.Action == "rebuild"))
            {
                Terminal.Step($"{service}: rebuilding, {changes.Count} change(s)");
                await rebuild(service);
                return;
            }

            var containers = (await api.GetProjectContainersAsync(project, stop)).Where(member => member.Service == service && member.Running).ToList();
            foreach (var (_, rule, file) in changes.Where(change => change.Rule.Action.StartsWith("sync", StringComparison.Ordinal)))
            {
                var root = Path.GetFullPath(rule.Path, folder);
                var target = File.Exists(root) || root == file ? rule.Target : $"{rule.Target.TrimEnd('/')}/{Path.GetRelativePath(root, file).Replace('\\', '/')}";
                foreach (var container in containers)
                {
                    await SyncAsync(container.Id, file, target);
                }

                Terminal.Done($"{service}: {(File.Exists(file) ? "synced" : "removed")} {target}");
            }

            if (changes.Any(change => change.Rule.Action.EndsWith("restart", StringComparison.Ordinal)))
            {
                foreach (var container in containers)
                {
                    await api.RestartContainerAsync(container.Id, stop);
                }

                Terminal.Done($"{service}: restarted");
            }

            // Once for each command, however many files it was for.
            foreach (var exec in changes.Where(change => change.Rule.Action == "sync+exec").Select(change => change.Rule.Exec).OfType<AttachedStart>().Distinct())
            {
                foreach (var container in containers)
                {
                    var code = await new AttachedCommand(stop, reads: false).RunAsync(api.ContainerExecAttachUrl(container.Id), exec);
                    Terminal.Done($"{service}: ran {string.Join(' ', exec.Command)}{(code == 0 ? "" : $", which ended with code {code}")}");
                }
            }
        }
        catch (Exception ex) when (ex is AgentApiException or IOException or CommandFailed)
        {
            // The next change is another try: a file half written, a build that fails while it is being edited.
            Terminal.Error($"{service}: {ex.Message}");
        }
    }

    /// <summary>What there is of a rule as the watch begins, in one archive.</summary>
    private async Task SyncAllAsync(ComposeService service, ComposeWatch rule)
    {
        var root = Path.GetFullPath(rule.Path, folder);
        var files = File.Exists(root) ? [root] : Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(file => Path.GetRelativePath(root, file) is var relative && !IsIgnored(relative, rule.Ignore) && IsIncluded(relative, rule.Include)).ToList();
        var packed = Path.GetTempFileName();
        try
        {
            await using (var file = File.Create(packed))
            await using (var writer = new TarWriter(file))
            {
                foreach (var one in files)
                {
                    var target = File.Exists(root) ? rule.Target : $"{rule.Target.TrimEnd('/')}/{Path.GetRelativePath(root, one).Replace('\\', '/')}";
                    await writer.WriteEntryAsync(one, target.TrimStart('/'), stop);
                }
            }

            foreach (var container in (await api.GetProjectContainersAsync(project, stop)).Where(member => member.Service == service.Name && member.Running))
            {
                await using var archive = File.OpenRead(packed);
                await api.WriteContainerArchiveAsync(container.Id, "/", "", archive, stop);
            }

            Terminal.Done($"{service.Name}: {files.Count} file(s) synced to {rule.Target}");
        }
        finally
        {
            File.Delete(packed);
        }
    }

    /// <summary>One file as it is now: into its folder in the container, or gone from it.</summary>
    private async Task SyncAsync(string container, string file, string target)
    {
        if (!File.Exists(file))
        {
            await api.ExecInContainerAsync(container, $"rm -rf -- '{target.Replace("'", "'\\''")}'", stop);
            return;
        }

        var at = target.LastIndexOf('/');
        await api.ExecInContainerAsync(container, $"mkdir -p -- '{(at > 0 ? target[..at] : "/").Replace("'", "'\\''")}'", stop);
        using var archive = new MemoryStream();
        await using (var writer = new TarWriter(archive, leaveOpen: true))
        {
            await writer.WriteEntryAsync(file, target[(at + 1)..], stop);
        }

        archive.Position = 0;
        await api.WriteContainerArchiveAsync(container, at > 0 ? target[..at] : "/", "", archive, stop);
    }
}
