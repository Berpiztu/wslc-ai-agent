namespace Berpiztu.SshTunnels;

/// <summary>What happened to a tunnel, and when.</summary>
/// <param name="At">When.</param>
/// <param name="Tunnel">Its name.</param>
/// <param name="Kind"><c>start</c>: ssh started; <c>up</c>: the VPS took the forward; <c>dropped</c>: it ended after being up; <c>failed</c>: it ended before; <c>stopped</c>: switched off, removed or unloaded.</param>
/// <param name="Reason">What ssh said last, for an end: <c>Connection timed out</c>, <c>remote port forwarding failed</c>, <c>Permission denied</c>.</param>
/// <param name="ExitCode">ssh's exit code, for an end.</param>
/// <param name="Seconds">How long that ssh ran, for an end.</param>
public sealed record TunnelEvent(DateTimeOffset At, string Tunnel, string Kind, string? Reason = null, int? ExitCode = null, double? Seconds = null)
{
    public const string Start = "start";
    public const string Up = "up";
    public const string Dropped = "dropped";
    public const string Failed = "failed";
    public const string Stopped = "stopped";
}

/// <summary>
/// Every tunnel's history, kept in <c>events.jsonl</c> beside its settings so
/// how many times one fell and why outlives a new start of the agent: the
/// last <see cref="Kept"/> events, the oldest dropped first. Each one is also a
/// line of the agent's log.
/// </summary>
public sealed class TunnelEvents(ILogger<TunnelEvents> log)
{
    private const int Kept = 2000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _path = Path.Combine(TunnelStore.Folder, "events.jsonl");
    private readonly Lock _gate = new();
    private List<TunnelEvent>? _events;

    public void Add(TunnelEvent happened)
    {
        lock (_gate)
        {
            var events = Load();
            events.Add(happened);
            Directory.CreateDirectory(TunnelStore.Folder);
            if (events.Count > Kept * 5 / 4)
            {
                events.RemoveRange(0, events.Count - Kept);
                File.WriteAllLines(_path, events.Select(kept => JsonSerializer.Serialize(kept, Json)));
            }
            else
            {
                File.AppendAllLines(_path, [JsonSerializer.Serialize(happened, Json)]);
            }
        }

        var level = happened.Kind is TunnelEvent.Dropped or TunnelEvent.Failed ? LogLevel.Warning : LogLevel.Information;
        log.Log(level, "{Tunnel}: {Kind}{Reason}", happened.Tunnel, happened.Kind,
            happened.Kind is TunnelEvent.Dropped or TunnelEvent.Failed ? $" after {happened.Seconds:0} s, exit code {happened.ExitCode}: {happened.Reason}" : "");
    }

    /// <summary>The events, the newest first; of one tunnel when it is named.</summary>
    public IReadOnlyList<TunnelEvent> Newest(int count, string? tunnel = null)
    {
        lock (_gate)
        {
            return [.. Load().AsEnumerable().Reverse().Where(happened => tunnel is null || TunnelStore.Same(happened.Tunnel, tunnel)).Take(count)];
        }
    }

    /// <summary>A tunnel's counts: since its history begins, and in the last day.</summary>
    public TunnelCounts Counts(string tunnel)
    {
        lock (_gate)
        {
            var day = DateTimeOffset.Now.AddDays(-1);
            var own = Load().Where(happened => TunnelStore.Same(happened.Tunnel, tunnel)).ToList();
            int Count(string kind, bool lastDay = false) => own.Count(happened => happened.Kind == kind && (!lastDay || happened.At >= day));
            return new TunnelCounts(Count(TunnelEvent.Start), Count(TunnelEvent.Dropped), Count(TunnelEvent.Failed), Count(TunnelEvent.Dropped, true), Count(TunnelEvent.Failed, true),
                own.LastOrDefault(happened => happened.Kind is TunnelEvent.Dropped or TunnelEvent.Failed));
        }
    }

    private List<TunnelEvent> Load()
    {
        if (_events is null)
        {
            _events = [];
            if (File.Exists(_path))
            {
                foreach (var line in File.ReadLines(_path))
                {
                    try
                    {
                        if (JsonSerializer.Deserialize<TunnelEvent>(line, Json) is { } read)
                        {
                            _events.Add(read);
                        }
                    }
                    catch (JsonException)
                    {
                        // A line cut short when the machine went down: the others stand.
                    }
                }
            }
        }

        return _events;
    }
}

/// <summary>How many times a tunnel was started, fell after being up and failed before, in all and in the last day, and its last end.</summary>
public sealed record TunnelCounts(int Starts, int Drops, int Failures, int DropsToday, int FailuresToday, TunnelEvent? LastEnd);
