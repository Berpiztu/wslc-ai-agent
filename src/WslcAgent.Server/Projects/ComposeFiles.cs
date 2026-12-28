using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace WslcAgent.Server.Projects;

/// <summary>
/// Several Compose files as the one Compose makes of them: the ones given
/// (<c>-f a -f b</c>, an override), what each brings in with <c>include</c>,
/// and what a service takes from another with <c>extends</c>. A later file wins
/// over an earlier one: maps are merged key by key, lists of what is known by
/// a name (variables, labels, mounts) by that name, the other lists added,
/// and a command replaced. The whole is written as one file again, which is
/// then read, kept and shown as any other. A file with none of it stays
/// as it is, comments included.
/// </summary>
public static partial class ComposeFiles
{
    /// <summary>The lists that are maps written as <c>NAME=value</c>, or as names alone.</summary>
    private static readonly HashSet<string> Named = ["environment", "labels", "args", "annotations", "sysctls", "extra_hosts"];

    /// <summary>What a later file replaces whole.</summary>
    private static readonly HashSet<string> Replaced = ["command", "entrypoint", "test"];

    /// <summary>The keys whose list may be written as one text.</summary>
    private static readonly HashSet<string> Lists = ["env_file", "dns", "dns_search", "dns_opt", "tmpfs", "profiles", "ports", "volumes", "cap_add", "cap_drop"];

    /// <summary>One file: its text, and the folder its relative paths start from.</summary>
    public sealed record Written(string Text, string Folder);

    /// <summary>The files as one text. <paramref name="read"/> gives the text of a file by its full path, null when there is none.</summary>
    public static string Whole(IReadOnlyList<Written> files, Func<string, string?> read)
    {
        if (files.Count == 1 && !BringsOthers().IsMatch(files[0].Text))
        {
            return files[0].Text;
        }

        var reading = new Reading(read, files[0].Folder);
        YamlMappingNode? whole = null;
        foreach (var file in files)
        {
            // Compose takes every path from the first file's folder, whichever of the files names it.
            var root = reading.File(file.Text, file.Folder, ownPaths: false);
            whole = whole is null ? root : (YamlMappingNode)Merge("", whole, root)!;
        }

        using var text = new StringWriter();
        new YamlStream(new YamlDocument(whole!)).Save(text, assignAnchors: false);
        // The writer ends a document with its mark, which a Compose file does not carry.
        var written = text.ToString().TrimEnd();
        return (written.EndsWith("\n...", StringComparison.Ordinal) ? written[..^4].TrimEnd() : written) + "\n";
    }

    [GeneratedRegex(@"^\s*(?:include|extends)\s*:", RegexOptions.Multiline)]
    private static partial Regex BringsOthers();

    /// <summary>The two values of a key as one; null when the later one takes the key away (<c>!reset</c>).</summary>
    private static YamlNode? Merge(string key, YamlNode before, YamlNode after)
    {
        switch (Tag(after))
        {
            case "!reset":
                return null;
            case "!override":
                return Untagged(after);
        }

        if (Named.Contains(key))
        {
            return MergeMaps(AsMap(before, "="), AsMap(after, "="));
        }

        if (key is "depends_on" or "networks")
        {
            (before, after) = (AsMap(before, null), AsMap(after, null));
        }

        if (key == "build")
        {
            (before, after) = (AsBuild(before), AsBuild(after));
        }

        if (before is YamlMappingNode one && after is YamlMappingNode other)
        {
            return MergeMaps(one, other);
        }

        if (Replaced.Contains(key) || !(Lists.Contains(key) || (before is YamlSequenceNode && after is YamlSequenceNode)))
        {
            return after;
        }

        var (first, second) = (AsList(before), AsList(after));
        if (key is "volumes" or "secrets" or "configs")
        {
            // Known by where it is in the container: the later one takes the place of the earlier.
            var targets = second.Select(Target).ToHashSet(StringComparer.Ordinal);
            return new YamlSequenceNode([.. first.Where(item => !targets.Contains(Target(item))), .. second]);
        }

        return new YamlSequenceNode([.. first, .. second.Where(item => !first.Contains(item))]);
    }

    private static YamlMappingNode MergeMaps(YamlMappingNode before, YamlMappingNode after)
    {
        var whole = new YamlMappingNode();
        foreach (var pair in before.Children)
        {
            var name = Text(pair.Key);
            var over = Of(after, name);
            if ((over is null ? pair.Value : Merge(name, pair.Value, over)) is { } value)
            {
                whole.Add(name, value);
            }
        }

        foreach (var pair in after.Children.Where(pair => Of(before, Text(pair.Key)) is null && Tag(pair.Value) != "!reset"))
        {
            whole.Add(Text(pair.Key), Untagged(pair.Value));
        }

        return whole;
    }

    private static string Tag(YamlNode node) => node.Tag.IsEmpty ? "" : node.Tag.Value;

    /// <summary>Of a node's tags, the two that say how it is merged; any other is the library's own note of how it was written.</summary>
    private static TagName Kept(YamlNode node) => Tag(node) is "!reset" or "!override" ? node.Tag : TagName.Empty;

    private static YamlNode Untagged(YamlNode node)
    {
        if (Tag(node) is "!override" or "!reset")
        {
            node.Tag = TagName.Empty;
        }

        return node;
    }

    /// <summary>A list as a map: <c>NAME=value</c> each, or the names alone with nothing under them.</summary>
    private static YamlMappingNode AsMap(YamlNode node, string? separator)
    {
        if (node is YamlMappingNode map)
        {
            return map;
        }

        var named = new YamlMappingNode();
        foreach (var item in AsList(node).Select(Text))
        {
            var at = separator is null ? -1 : item.IndexOf(separator, StringComparison.Ordinal);
            // extra_hosts are written name:address too.
            at = at < 0 && separator is not null ? item.IndexOf(':') : at;
            var name = at < 0 ? item : item[..at];
            named.Children[new YamlScalarNode(name)] = at < 0 ? Nothing() : Quoted(item[(at + 1)..]);
        }

        return named;
    }

    private static YamlNode AsBuild(YamlNode node) =>
        node is YamlScalarNode context ? new YamlMappingNode { { "context", context } } : node;

    private static IList<YamlNode> AsList(YamlNode node) =>
        node is YamlSequenceNode list ? list.Children : IsNothing(node) ? [] : [node];

    /// <summary>Where a mount, a secret or a config is inside the container.</summary>
    private static string Target(YamlNode item)
    {
        if (item is YamlMappingNode map)
        {
            return Text(Of(map, "target") ?? Of(map, "source") ?? item);
        }

        var text = Text(item);
        return text.Contains(':') ? Containers.LaunchArgs.MountTarget(text) : text;
    }

    private static YamlScalarNode Nothing() => new("null") { Style = ScalarStyle.Plain };

    private static YamlScalarNode Quoted(string text) => new(text) { Style = ScalarStyle.DoubleQuoted };

    private static bool IsNothing(YamlNode node) =>
        node is YamlScalarNode { Style: ScalarStyle.Plain } scalar && scalar.Value is null or "" or "~" or "null";

    private static string Text(YamlNode node) => (node as YamlScalarNode)?.Value ?? "";

    private static YamlNode? Of(YamlMappingNode map, string key) =>
        map.Children.FirstOrDefault(pair => Text(pair.Key) == key).Value;

    /// <summary>One reading of the files, with what it is in the middle of, so one that brings itself in is said and not read for ever.</summary>
    private sealed class Reading(Func<string, string?> read, string main)
    {
        private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _services = new(StringComparer.Ordinal);
        private readonly HashSet<YamlNode> _open = new(ReferenceEqualityComparer.Instance);

        /// <summary>A file with what it includes and extends already in it. With <paramref name="ownPaths"/>, its relative paths start from its own folder and are written as they are from the main one.</summary>
        public YamlMappingNode File(string text, string folder, bool ownPaths)
        {
            var root = Root(text);
            var services = Of(root, "services") as YamlMappingNode;
            foreach (var name in services?.Children.Keys.Select(Text).ToList() ?? [])
            {
                services!.Children[new YamlScalarNode(name)] = Extended(services, name, folder);
            }

            if (ownPaths)
            {
                Rebase(root, folder);
            }

            return Included(root, folder);
        }

        private static bool Same(string one, string other) => string.Equals(Path.TrimEndingDirectorySeparator(one), Path.TrimEndingDirectorySeparator(other), StringComparison.OrdinalIgnoreCase);

        private YamlMappingNode Root(string text)
        {
            var stream = new YamlStream();
            try
            {
                stream.Load(new StringReader(text));
            }
            catch (YamlException ex)
            {
                throw new ArgumentException($"The file is not valid YAML: {ex.Message}");
            }

            return stream.Documents.Count > 0 && Copy(stream.Documents[0].RootNode) is YamlMappingNode root
                ? root
                : throw new ArgumentException("The file is not a Compose file: it has no services.");
        }

        /// <summary>The node on its own: its anchors written out, since two files may give one name to two things, and what it merges in (<c>&lt;&lt;</c>) under its own keys.</summary>
        private YamlNode Copy(YamlNode node)
        {
            if (!_open.Add(node))
            {
                throw new ArgumentException($"The file is not valid YAML: the value that begins at line {node.Start.Line} contains itself.");
            }

            YamlNode copy;
            switch (node)
            {
                case YamlSequenceNode list:
                    copy = new YamlSequenceNode(list.Children.Select(Copy)) { Tag = Kept(list) };
                    break;
                case YamlMappingNode map:
                    var own = new YamlMappingNode { Tag = Kept(map) };
                    foreach (var pair in map.Children.Where(pair => Text(pair.Key) != "<<"))
                    {
                        own.Children[new YamlScalarNode(Text(pair.Key))] = Copy(pair.Value);
                    }

                    foreach (var pair in map.Children.Where(pair => Text(pair.Key) == "<<"))
                    {
                        foreach (var poured in AsList(pair.Value).Select(Copy).OfType<YamlMappingNode>().SelectMany(one => one.Children))
                        {
                            own.Children.TryAdd(poured.Key, poured.Value);
                        }
                    }

                    copy = own;
                    break;
                default:
                    var scalar = (YamlScalarNode)node;
                    copy = IsNothing(scalar) ? Nothing() : new YamlScalarNode(scalar.Value) { Style = scalar.Style, Tag = Kept(scalar) };
                    break;
            }

            _open.Remove(node);
            return copy;
        }

        /// <summary>The file with the ones it includes under it. A service in two of them is refused, as Compose refuses it.</summary>
        private YamlMappingNode Included(YamlMappingNode root, string folder)
        {
            if (Of(root, "include") is not { } include)
            {
                return root;
            }

            root.Children.Remove(new YamlScalarNode("include"));
            var whole = new YamlMappingNode();
            foreach (var entry in AsList(include))
            {
                var paths = entry is YamlMappingNode map ? AsList(Of(map, "path") ?? Nothing()).Select(Text) : [Text(entry)];
                var place = entry is YamlMappingNode detailed && Of(detailed, "project_directory") is { } directory ? Full(folder, Text(directory)) : "";
                YamlMappingNode? brought = null;
                foreach (var path in paths.Select(path => Full(folder, path)))
                {
                    var one = Read(path, "include");
                    var own = File(one, place.Length > 0 ? place : Path.GetDirectoryName(path) ?? folder, ownPaths: true);
                    brought = brought is null ? own : (YamlMappingNode)Merge("", brought, own)!;
                    _files.Remove(path);
                }

                if (brought is null)
                {
                    continue;
                }

                foreach (var name in Names(brought).Where(name => Names(root).Contains(name) || Names(whole).Contains(name)))
                {
                    throw new ArgumentException($"The service {name} is in an included file and in the one that includes it.");
                }

                whole = MergeMaps(whole, brought);
            }

            // Its own name is the project's, not the one of a file it includes.
            return MergeMaps(whole, root);
        }

        private static List<string> Names(YamlMappingNode root) =>
            (Of(root, "services") as YamlMappingNode)?.Children.Keys.Select(Text).ToList() ?? [];

        /// <summary>A service over the one it extends, and that one over its own.</summary>
        private YamlNode Extended(YamlMappingNode services, string name, string folder)
        {
            if (Of(services, name) is not YamlMappingNode service)
            {
                return Of(services, name) ?? Nothing();
            }

            var id = $"{folder}|{name}";
            if (_services.Contains(id))
            {
                throw new ArgumentException($"The service {name} extends itself.");
            }

            if (Of(service, "extends") is not { } extends)
            {
                return service;
            }

            _services.Add(id);
            service.Children.Remove(new YamlScalarNode("extends"));
            var other = extends is YamlMappingNode map ? Text(Of(map, "service") ?? Nothing()) : Text(extends);
            var file = extends is YamlMappingNode detailed && Of(detailed, "file") is { } written ? Full(folder, Text(written)) : "";
            var (among, place) = (services, folder);
            if (file.Length > 0)
            {
                (among, place) = (Of(Root(Read(file, "extends")), "services") as YamlMappingNode ?? new YamlMappingNode(), Path.GetDirectoryName(file) ?? folder);
                _files.Remove(file);
            }

            if (Of(among, other) is null)
            {
                throw new ArgumentException($"The service {name} extends {other}, which {(file.Length > 0 ? file : "the file")} does not have.");
            }

            // On a copy: the other service stays as it is in its own place.
            var beneath = (YamlMappingNode)Copy(Extended(among, other, place));
            if (!Same(place, folder))
            {
                RebaseService(beneath, place);
            }

            _services.Remove(id);
            return MergeMaps(beneath, service);
        }

        private string Read(string path, string how)
        {
            if (!_files.Add(path))
            {
                throw new ArgumentException($"{path} brings itself in ({how}).");
            }

            return read(path) ?? throw new ArgumentException($"{WslcAgent.ApiClient.Contracts.ComposePlanRequest.NeedsFile}{path}");
        }

        private static string Full(string folder, string path) => Path.GetFullPath(path, Path.IsPathFullyQualified(folder) ? folder : Environment.CurrentDirectory);

        private void Rebase(YamlMappingNode root, string folder)
        {
            foreach (var service in (Of(root, "services") as YamlMappingNode)?.Children.Values.OfType<YamlMappingNode>() ?? [])
            {
                RebaseService(service, folder);
            }
        }

        /// <summary>The paths of a service that start from its own file's folder, as they are from the main one.</summary>
        private void RebaseService(YamlMappingNode service, string folder)
        {
            if (Of(service, "build") is YamlScalarNode build)
            {
                build.Value = Placed(build.Value ?? "", folder, always: true);
            }
            else if (Of(service, "build") is YamlMappingNode map && Of(map, "context") is YamlScalarNode context)
            {
                context.Value = Placed(context.Value ?? "", folder, always: true);
            }

            foreach (var file in AsList(Of(service, "env_file") ?? Nothing()))
            {
                if ((file is YamlMappingNode entry ? Of(entry, "path") : file) is YamlScalarNode path)
                {
                    path.Value = Placed(path.Value ?? "", folder, always: true);
                }
            }

            foreach (var mount in AsList(Of(service, "volumes") ?? Nothing()))
            {
                if (mount is YamlScalarNode text && text.Value is { } spec && spec.StartsWith('.') && spec.IndexOf(':') is > 0 and var at)
                {
                    text.Value = Placed(spec[..at], folder, always: false) + spec[at..];
                }
                else if (mount is YamlMappingNode entry && Text(Of(entry, "type") ?? Nothing()) == "bind" && Of(entry, "source") is YamlScalarNode source)
                {
                    source.Value = Placed(source.Value ?? "", folder, always: false);
                }
            }
        }

        /// <summary>A relative path of a file in another folder as it is from the main one, which is where all of them are read from in the end, here or on another machine; an address, a path already full, and one that begins with a variable stay.</summary>
        private string Placed(string path, string folder, bool always) =>
            path.Contains("://", StringComparison.Ordinal) || path.StartsWith("git@", StringComparison.Ordinal) || path.StartsWith('$') || path.StartsWith('~') || path.StartsWith('/')
            || Path.IsPathFullyQualified(path) || (!always && !path.StartsWith('.'))
                ? path
                : FromMain(Full(folder, path));

        private string FromMain(string path)
        {
            var relative = Path.GetRelativePath(Full(main, "."), path).Replace('\\', '/');
            return Path.IsPathFullyQualified(relative) || relative.StartsWith('.') ? relative : $"./{relative}";
        }
    }
}
