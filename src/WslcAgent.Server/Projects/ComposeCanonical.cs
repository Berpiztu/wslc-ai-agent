using System.Globalization;
using System.Text.RegularExpressions;
using WslcAgent.ApiClient;

namespace WslcAgent.Server.Projects;

/// <summary>
/// The file's values in the one form Compose gives them whatever way they were
/// written, which is what its <c>config</c> prints: ports and mounts in their
/// long form, lists of <c>NAME=value</c> as maps, commands in words, paths in
/// full, sizes in bytes, and every network and volume with its real name. A
/// value with a variable left in it is not taken apart.
/// </summary>
internal static partial class ComposeCanonical
{
    /// <summary>What of it is left as written: Compose's <c>--no-path-resolution</c> and <c>--no-env-resolution</c>.</summary>
    /// <param name="Folder">Where relative paths start; empty to leave them.</param>
    /// <param name="EnvFile">An <c>env_file</c> read into its pairs, null when it is not there; null itself, to leave them named.</param>
    /// <param name="Variable">The value of a variable a service names with none of its own.</param>
    public sealed record Ways(string Folder, Func<string, IReadOnlyDictionary<string, string>?>? EnvFile, Func<string, string?> Variable);

    public static void Apply(Dictionary<string, object?> root, string project, Ways ways)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in Map(root, "services").Keys.ToList())
        {
            var service = Map(root, "services")[name] as Dictionary<string, object?> ?? new Dictionary<string, object?>(StringComparer.Ordinal);
            Service(service, ways);
            Map(root, "services")[name] = service;
            used.UnionWith((service.GetValueOrDefault("networks") as Dictionary<string, object?>)?.Keys.AsEnumerable() ?? []);
        }

        if (used.Contains("default") && Map(root, "networks") is var networks && !networks.ContainsKey("default"))
        {
            root["networks"] = networks.Prepend(new KeyValuePair<string, object?>("default", null)).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        }

        foreach (var kind in new[] { "networks", "volumes", "secrets", "configs" }.Where(root.ContainsKey))
        {
            root[kind] = Map(root, kind).Where(entry => kind != "networks" || used.Contains(entry.Key)).ToDictionary(entry => entry.Key, entry =>
            {
                var own = entry.Value as Dictionary<string, object?> ?? [];
                var named = new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = own.GetValueOrDefault("name") ?? (own.GetValueOrDefault("external") is true ? entry.Key : $"{project}_{entry.Key}") };
                foreach (var (key, value) in own)
                {
                    named[key] = kind is "secrets" or "configs" && key == "file" ? Full(Text(value), ways, always: true) : value;
                }

                Texts(named, "driver_opts");
                Texts(named, "labels");
                return (object?)named;
            }, StringComparer.Ordinal);
            if (Map(root, kind).Count == 0)
            {
                root.Remove(kind);
            }
        }
    }

    private static void Service(Dictionary<string, object?> service, Ways ways)
    {
        foreach (var key in new[] { "command", "entrypoint" }.Where(key => service.GetValueOrDefault(key) is not null))
        {
            service[key] = service[key] is List<object?> words ? words.Select(word => (object?)Text(word)).ToList() : ShellWords.Split(Text(service[key])).Select(word => (object?)word).ToList();
        }

        foreach (var key in new[] { "dns", "dns_search", "tmpfs", "env_file", "expose", "cap_add", "cap_drop", "profiles", "security_opt" }.Where(service.ContainsKey))
        {
            service[key] = List(service[key]).Select(item => item is Dictionary<string, object?> ? item : Text(item)).ToList();
        }

        Environment(service, ways);
        foreach (var key in new[] { "labels", "annotations", "sysctls" })
        {
            Texts(service, key);
        }

        if (service.GetValueOrDefault("build") is { } build)
        {
            var map = build as Dictionary<string, object?> ?? new Dictionary<string, object?>(StringComparer.Ordinal) { ["context"] = Text(build) };
            map["context"] = Full(map.GetValueOrDefault("context") is { } context ? Text(context) : ".", ways, always: true);
            if (!map.ContainsKey("dockerfile_inline"))
            {
                map.TryAdd("dockerfile", "Dockerfile");
            }

            Texts(map, "args");
            Texts(map, "labels");
            service["build"] = map;
        }

        if (service.GetValueOrDefault("depends_on") is { } needs)
        {
            var waited = needs as Dictionary<string, object?> ?? List(needs).ToDictionary(name => Text(name), _ => (object?)null, StringComparer.Ordinal);
            service["depends_on"] = waited.ToDictionary(need => need.Key, need =>
            {
                var how = need.Value as Dictionary<string, object?> ?? new Dictionary<string, object?>(StringComparer.Ordinal);
                how.TryAdd("condition", "service_started");
                how.TryAdd("required", true);
                return (object?)how;
            }, StringComparer.Ordinal);
        }

        if (service.GetValueOrDefault("networks") is List<object?> joined)
        {
            service["networks"] = joined.ToDictionary(name => Text(name), _ => (object?)null, StringComparer.Ordinal);
        }
        else if (service.GetValueOrDefault("networks") is null && !service.ContainsKey("network_mode"))
        {
            service["networks"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["default"] = null };
        }

        if (service.GetValueOrDefault("extra_hosts") is { } hosts)
        {
            service["extra_hosts"] = hosts is Dictionary<string, object?> map
                ? map.SelectMany(host => List(host.Value).Select(address => (object?)$"{host.Key}={Text(address)}")).ToList()
                : List(hosts).Select(host => (object?)(Text(host) is var text && text.Contains('=') ? text : ReplaceFirst(text, ':', '='))).ToList();
        }

        foreach (var key in new[] { "mem_limit", "mem_reservation", "memswap_limit", "shm_size" }.Where(service.ContainsKey))
        {
            service[key] = Bytes(Text(service[key]));
        }

        foreach (var limits in new[] { "limits", "reservations" }.Select(kind => Under(service, "deploy", "resources", kind)).OfType<Dictionary<string, object?>>().Where(limits => limits.ContainsKey("memory")))
        {
            limits["memory"] = Bytes(Text(limits["memory"]));
        }

        if (service.ContainsKey("stop_grace_period"))
        {
            service["stop_grace_period"] = Duration(Text(service["stop_grace_period"]));
        }

        if (service.GetValueOrDefault("healthcheck") is Dictionary<string, object?> health)
        {
            if (health.GetValueOrDefault("test") is { } test and not List<object?>)
            {
                health["test"] = new List<object?> { "CMD-SHELL", Text(test) };
            }

            foreach (var key in new[] { "interval", "timeout", "start_period", "start_interval" }.Where(health.ContainsKey))
            {
                health[key] = Duration(Text(health[key]));
            }
        }

        if (service.GetValueOrDefault("ports") is { } ports)
        {
            service["ports"] = List(ports).SelectMany(Port).ToList();
        }

        if (service.GetValueOrDefault("volumes") is { } mounts)
        {
            service["volumes"] = List(mounts).Select(mount => Mount(mount, ways)).ToList();
        }

        foreach (var rule in List(Under(service, "develop", "watch")).OfType<Dictionary<string, object?>>().Where(rule => rule.ContainsKey("path")))
        {
            rule["path"] = Full(Text(rule["path"]), ways, always: true);
        }
    }

    /// <summary>The variables as a map, over the ones of the files it names; one with no value of its own takes the one there is, or none.</summary>
    private static void Environment(Dictionary<string, object?> service, Ways ways)
    {
        var whole = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (service.GetValueOrDefault("env_file") is { } named)
        {
            var left = new List<object?>();
            foreach (var entry in List(named))
            {
                var path = Full(Text(entry is Dictionary<string, object?> map ? map.GetValueOrDefault("path") : entry), ways, always: true);
                if (ways.EnvFile is null)
                {
                    left.Add(new Dictionary<string, object?>(StringComparer.Ordinal) { ["path"] = path });
                }

                foreach (var (name, value) in ways.EnvFile?.Invoke(path) ?? new Dictionary<string, string>())
                {
                    whole[name] = value;
                }
            }

            service.Remove("env_file");
            if (left.Count > 0)
            {
                service["env_file"] = left;
            }
        }

        foreach (var (name, value) in Pairs(service.GetValueOrDefault("environment")))
        {
            whole[name] = value ?? ways.Variable(name);
        }

        service.Remove("environment");
        if (whole.Count > 0)
        {
            service["environment"] = whole;
        }
    }

    private static IEnumerable<object?> Port(object? port)
    {
        if (port is Dictionary<string, object?> map)
        {
            var written = new Dictionary<string, object?>(StringComparer.Ordinal) { ["mode"] = "ingress" };
            foreach (var (key, value) in map)
            {
                written[key] = key == "published" ? Text(value) : value;
            }

            written.TryAdd("protocol", "tcp");
            return [written];
        }

        var match = PortText().Match(Text(port));
        if (!match.Success)
        {
            return [port];
        }

        var inside = Range(match.Groups["target"].Value);
        var outside = match.Groups["published"].Value;
        var each = outside.Length > 0 && Range(outside) is var published && published.Count == inside.Count ? published.Select(number => $"{number}").ToList() : null;
        return inside.Select((target, index) =>
        {
            var one = new Dictionary<string, object?>(StringComparer.Ordinal) { ["mode"] = "ingress" };
            if (match.Groups["ip"].Value.Trim('[', ']') is { Length: > 0 } address)
            {
                one["host_ip"] = address;
            }

            one["target"] = target;
            if (outside.Length > 0)
            {
                one["published"] = each?[index] ?? outside;
            }

            one["protocol"] = match.Groups["protocol"] is { Success: true, Value: var protocol } ? protocol : "tcp";
            return (object?)one;
        });
    }

    private static List<long> Range(string text)
    {
        var ends = text.Split('-').Select(end => long.Parse(end, CultureInfo.InvariantCulture)).ToList();
        return [.. Enumerable.Range(0, (int)(ends[^1] - ends[0]) + 1).Select(step => ends[0] + step)];
    }

    private static object? Mount(object? mount, Ways ways)
    {
        var written = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (mount is Dictionary<string, object?> map)
        {
            foreach (var (key, value) in map)
            {
                written[key] = key == "source" && Text(map.GetValueOrDefault("type")) == "bind" ? Full(Text(value), ways, always: true) : value;
            }

            written.TryAdd("type", "volume");
        }
        else
        {
            var text = Text(mount);
            if (text.Contains('$'))
            {
                return mount;
            }

            // A drive's letter is not what comes before the first colon.
            var start = text.Length > 2 && char.IsLetter(text[0]) && text[1] == ':' && text[2] is '\\' or '/' ? 2 : 0;
            var colon = text.IndexOf(':', start);
            var source = colon < 0 ? "" : text[..colon];
            var rest = (colon < 0 ? text : text[(colon + 1)..]).Split(':', 2);
            var isPath = source.Length > 0 && (source[0] is '.' or '/' or '~' or '\\' || start > 0);
            written["type"] = isPath ? "bind" : "volume";
            if (source.Length > 0)
            {
                written["source"] = isPath ? Full(source, ways, always: false) : source;
            }

            written["target"] = rest[0];
            if (rest.Length > 1 && rest[1].Split(',').Contains("ro"))
            {
                written["read_only"] = true;
            }
        }

        if (Text(written["type"]) is ("bind" or "volume") and var type)
        {
            written.TryAdd(type, new Dictionary<string, object?>());
        }

        return written;
    }

    /// <summary>A relative path in full; as it is, one that begins with a variable, an address, and every one when paths are left.</summary>
    private static string Full(string path, Ways ways, bool always) =>
        ways.Folder.Length == 0 || path.StartsWith('$') || path.StartsWith('/') || path.StartsWith('~') || path.Contains("://", StringComparison.Ordinal) || path.StartsWith("git@", StringComparison.Ordinal)
        || (!always && !path.StartsWith('.') && !Path.IsPathFullyQualified(path))
            ? path
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, ways.Folder));

    /// <summary>A list or a map of names under a key, as a map of texts.</summary>
    private static void Texts(Dictionary<string, object?> map, string key)
    {
        if (map.GetValueOrDefault(key) is { } value)
        {
            map[key] = Pairs(value).ToDictionary(pair => pair.Key, pair => (object?)(pair.Value ?? ""), StringComparer.Ordinal);
        }
    }

    private static Dictionary<string, string?> Pairs(object? value)
    {
        var pairs = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (name, text) in value is Dictionary<string, object?> map
            ? map.Select(pair => (pair.Key, pair.Value is null ? null : Text(pair.Value)))
            : List(value).Select(Text).Select(pair => pair.IndexOf('=') is >= 0 and var at ? (pair[..at], pair[(at + 1)..]) : (pair, (string?)null)))
        {
            pairs[name] = text;
        }

        return pairs;
    }

    private static object? Under(object? value, params string[] keys) =>
        keys.Aggregate(value, (inside, key) => (inside as Dictionary<string, object?>)?.GetValueOrDefault(key));

    private static Dictionary<string, object?> Map(Dictionary<string, object?> root, string key) => root.GetValueOrDefault(key) as Dictionary<string, object?> ?? [];

    private static List<object?> List(object? value) => value switch { null => [], List<object?> list => list, _ => [value] };

    private static string Text(object? value) => value switch
    {
        null => "",
        string text => text,
        bool on => on ? "true" : "false",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    private static string ReplaceFirst(string text, char what, char with) =>
        text.IndexOf(what) is >= 0 and var at ? $"{text[..at]}{with}{text[(at + 1)..]}" : text;

    /// <summary><c>512m</c> in bytes, as a text, which is how Compose writes it.</summary>
    private static string Bytes(string size)
    {
        var match = SizeText().Match(size.Trim());
        return !match.Success ? size : ((long)(double.Parse(match.Groups["number"].Value, CultureInfo.InvariantCulture) * (match.Groups["unit"].Value.ToLowerInvariant() switch
        {
            "k" => 1L << 10,
            "m" => 1L << 20,
            "g" => 1L << 30,
            "t" => 1L << 40,
            _ => 1L,
        }))).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary><c>90s</c> as Compose writes a time: <c>1m30s</c>.</summary>
    private static string Duration(string text)
    {
        var parts = DurationText().Matches(text);
        if (parts.Count == 0 || string.Concat(parts.Select(part => part.Value)) != text)
        {
            return text;
        }

        var time = TimeSpan.FromMilliseconds(parts.Sum(part => double.Parse(part.Groups["number"].Value, CultureInfo.InvariantCulture) * (part.Groups["unit"].Value switch
        {
            "h" => 3_600_000,
            "m" => 60_000,
            "s" => 1000,
            "ms" => 1,
            _ => 0.001,
        })));
        if (time < TimeSpan.FromSeconds(1))
        {
            return time == TimeSpan.Zero ? "0s" : $"{time.TotalMilliseconds.ToString(CultureInfo.InvariantCulture)}ms";
        }

        var hours = (long)time.TotalHours;
        var seconds = (time.TotalSeconds % 60).ToString("0.###", CultureInfo.InvariantCulture);
        return hours > 0 ? $"{hours}h{time.Minutes}m{seconds}s" : time.Minutes > 0 ? $"{time.Minutes}m{seconds}s" : $"{seconds}s";
    }

    [GeneratedRegex(@"^(?:(?<ip>\[[^\]]+\]|[\d.]+):(?=[^:]*:))?(?:(?<published>\d+(?:-\d+)?)?:)?(?<target>\d+(?:-\d+)?)(?:/(?<protocol>\w+))?$")]
    private static partial Regex PortText();

    [GeneratedRegex(@"^(?<number>\d+(?:\.\d+)?)\s*(?<unit>[kmgtKMGT])?i?[bB]?$")]
    private static partial Regex SizeText();

    [GeneratedRegex(@"(?<number>\d+(?:\.\d+)?)(?<unit>ms|us|h|m|s)")]
    private static partial Regex DurationText();
}
