using System.Text.Json;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Containers;

/// <summary>
/// The rows of <c>container stats --format json</c>, fetched once and joined to
/// list rows: the containers list draws its CPU, memory, disk and network from
/// them, and the usage scanner sums the disk and network of the containers on
/// each volume and network. Stats that fail leave no rows rather than hiding a
/// list, and a row that cannot be read leaves only its container without figures.
/// </summary>
public static class StatsRows
{
    /// <summary>The rows, or none when the stats failed or took too long.</summary>
    public static async Task<IReadOnlyList<JsonElement>> FetchAsync(IWslcRunner wslc, bool all, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadAsync(wslc, all, cancellationToken);
        }
        catch (Exception ex) when (ex is WslcException or TimeoutException)
        {
            logger.LogWarning("container stats unavailable: {Message}", ex.Message);
            return [];
        }
    }

    /// <summary>
    /// The rows that can be read, for a caller that tells stats that failed
    /// from no containers: a failure is thrown, and so is an output with no
    /// readable row in it. What was cut is in the log (<see cref="CliActivity"/>).
    /// </summary>
    public static async Task<IReadOnlyList<JsonElement>> ReadAsync(IWslcRunner wslc, bool all, CancellationToken cancellationToken)
    {
        var args = all ? new[] { "container", "stats", "--all", "--format", "json" } : ["container", "stats", "--format", "json"];
        var result = await wslc.RunAsync(args, cancellationToken: cancellationToken);
        if (WslcJson.IsWhole(result.Stdout))
        {
            return WslcJson.ParseRows(result.Stdout);
        }

        var rows = result.Stdout.Split('\n').Where(WslcJson.IsWhole).SelectMany(WslcJson.ParseRows).ToList();
        return rows.Count > 0 ? rows : throw new WslcException("wslc container stats: no row of it could be read", result);
    }

    /// <summary>The stats row whose full id starts with a list row's short id, or the same name; <c>default</c> when there is none.</summary>
    public static JsonElement Find(IReadOnlyList<JsonElement> stats, string id, string name) =>
        stats.FirstOrDefault(s =>
            (id.Length > 0 && s.GetString("ID").StartsWith(id, StringComparison.OrdinalIgnoreCase))
            || (name.Length > 0 && s.GetString("Name") == name));
}
