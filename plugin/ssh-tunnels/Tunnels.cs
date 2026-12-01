namespace Berpiztu.SshTunnels;

/// <summary>One reverse tunnel: <c>ssh -N -R FORWARD -p PORT DESTINATION</c>.</summary>
/// <param name="Name">What it is called on the page and in the log; one a tunnel.</param>
/// <param name="Destination">The VPS's account, <c>user@vps.example.com</c>.</param>
/// <param name="Port">The VPS's SSH port.</param>
/// <param name="Forward">What the VPS listens on and where it goes on this machine, as <c>-R</c> takes it: <c>8070:127.0.0.1:8070</c>.</param>
/// <param name="Enabled">Kept up; off, stopped and left down.</param>
/// <param name="Key">The private key ssh enters with (<c>-i</c>, and no other key tried), as <c>~/.ssh/id_tunnel</c>; empty, ssh's own choice.</param>
public sealed partial record Tunnel(string Name, string Destination, int Port, string Forward, bool Enabled, string? Key = null)
{
    /// <summary>Why the tunnel cannot be run as it is written; null when it can. Nothing of it reaches a shell: each value is one argument of ssh.</summary>
    public string? Invalid() =>
        !NameShape().IsMatch(Name) ? "The name is letters, digits, spaces, dots, dashes and underscores, up to 40."
        : !DestinationShape().IsMatch(Destination) ? "The destination is user@host, as user@vps.example.com."
        : Port is < 1 or > 65535 ? "The port is 1 to 65535."
        : !ForwardShape().IsMatch(Forward) ? "The forward is [address:]port:host:port, as 8070:127.0.0.1:8070."
        : !string.IsNullOrWhiteSpace(Key) && !KeyShape().IsMatch(Key) ? "The key is a file's path, as ~/.ssh/id_tunnel, up to 260 characters."
        : null;

    /// <summary>The key's file as ssh gets it: <c>~</c> and <c>%VARIABLES%</c> made this user's own; null when there is none.</summary>
    public string? KeyFile()
    {
        if (string.IsNullOrWhiteSpace(Key))
        {
            return null;
        }

        var path = Environment.ExpandEnvironmentVariables(Key.Trim());
        return path is ['~', '/' or '\\', ..]
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..])
            : path;
    }

    [GeneratedRegex(@"^[^\x00-\x1F""<>|?*]{1,260}$")]
    private static partial Regex KeyShape();

    [GeneratedRegex(@"^[\w .\-]{1,40}$")]
    private static partial Regex NameShape();

    [GeneratedRegex(@"^[A-Za-z0-9._\-]+@[A-Za-z0-9.\-:\[\]]+$")]
    private static partial Regex DestinationShape();

    [GeneratedRegex(@"^(?:[A-Za-z0-9.\-]+:|\[[0-9a-fA-F:]+\]:)?\d{1,5}:[A-Za-z0-9.\-]+:\d{1,5}$")]
    private static partial Regex ForwardShape();
}

/// <summary>
/// The tunnels, in <c>tunnels.json</c> of the plugin's own folder,
/// <c>%LOCALAPPDATA%\Berpiztu\SSH Tunnels</c>: written by its page, read at its
/// start. The agent's data folder is the agent's; the plugin keeps its own.
/// </summary>
public sealed class TunnelStore
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Berpiztu", "SSH Tunnels");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path = Path.Combine(Folder, "tunnels.json");
    private readonly Lock _gate = new();
    private List<Tunnel>? _tunnels;

    public IReadOnlyList<Tunnel> All()
    {
        lock (_gate)
        {
            _tunnels ??= File.Exists(_path) ? JsonSerializer.Deserialize<List<Tunnel>>(File.ReadAllText(_path), Json) ?? [] : [];
            return [.. _tunnels];
        }
    }

    /// <summary>The tunnel of that name put in place of the one there, or added; <paramref name="formerName"/> when it was renamed.</summary>
    public void Put(Tunnel tunnel, string? formerName = null)
    {
        lock (_gate)
        {
            var tunnels = All().Where(kept => !Same(kept.Name, formerName ?? tunnel.Name) && !Same(kept.Name, tunnel.Name)).ToList();
            tunnels.Add(tunnel);
            Save(tunnels);
        }
    }

    /// <summary>Every tunnel replaced by these: a config loaded whole.</summary>
    public void ReplaceAll(IEnumerable<Tunnel> tunnels)
    {
        lock (_gate)
        {
            Save([.. tunnels]);
        }
    }

    public bool Remove(string name)
    {
        lock (_gate)
        {
            var tunnels = All().ToList();
            var removed = tunnels.RemoveAll(kept => Same(kept.Name, name)) > 0;
            Save(tunnels);
            return removed;
        }
    }

    private void Save(List<Tunnel> tunnels)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(_path, JsonSerializer.Serialize(tunnels.OrderBy(tunnel => tunnel.Name, StringComparer.OrdinalIgnoreCase), Json));
        _tunnels = tunnels;
    }

    public static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
