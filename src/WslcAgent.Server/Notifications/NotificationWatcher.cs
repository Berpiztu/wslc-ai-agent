using System.Globalization;
using WslcAgent.ApiClient;
using WslcAgent.ApiClient.Contracts;
using WslcAgent.Mcp;
using WslcAgent.Server.Updates;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Notifications;

/// <summary>
/// The readings Settings › Notifications watches,
/// read by the agent itself on its own beat, whether a client is open or not:
/// the drive and the agent's own memory always, and the host's and the containers' CPU and memory while
/// the session runs — known by the events stream being open, which asks
/// nothing of <c>wslc</c>, since a command naming a stopped session opens it
/// again. A reading notifies once when it has stayed past its threshold for
/// its minutes, and once more, if asked, when it is back under it; never on
/// every read while it stays up.
/// </summary>
public sealed class NotificationWatcher(
    NotificationSettingsStore settings,
    Notifier notifier,
    IHomeService home,
    IContainerService containers,
    WslcEvents events,
    AgentRestarter restarter,
    TimeProvider time,
    ILogger<NotificationWatcher> logger) : BackgroundService
{
    /// <summary>
    /// A screen's five seconds: at thirty, a
    /// container's burst at start-up, which the dashboard's dial showed at
    /// 100 %, fell between two reads and a threshold of 0 minutes never
    /// notified. With a screen open the runner answers from the read it just
    /// made; with none, it costs two lines in CLI Activity every beat.
    /// </summary>
    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(5);

    /// <summary>Each reading watched, by its key (<c>host-cpu</c>, <c>container-memory:&lt;id&gt;</c>): since when it is past its threshold, and whether that was said.</summary>
    private readonly Dictionary<string, Watch> _watches = [];

    /// <summary>The minutes the agent's memory was past its limit, for its restart.</summary>
    private readonly PastMinutes _agentMemoryPast = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Beat, time);
        try
        {
            do
            {
                try
                {
                    await LookAsync(stoppingToken);
                }
                catch (Exception failed) when (failed is not OperationCanceledException)
                {
                    // A read that fails is a missed beat, never the agent down:
                    // a background service that throws takes the host with it.
                    logger.LogDebug("notifications: a reading failed: {Message}", failed.Message);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // The agent is stopping.
        }
    }

    private async Task LookAsync(CancellationToken cancellationToken)
    {
        var now = settings.Get();
        var seen = new HashSet<string>();
        if (now.HostDisk.On)
        {
            Check(new(NotificationKind.HostDisk, NotificationKind.HostDisk, "Host", "Disk", NotificationLink.Dashboard), HostUsage.DiskPercent(home.Disk()), now.HostDisk, now.Recovered, seen);
        }

        CheckAgentMemory(now.AgentMemoryOrDefault(), now.Recovered, seen);

        if (events.Live && (now.HostCpu.On || now.HostMemory.On))
        {
            var runtime = await home.RuntimeAsync(cancellationToken);
            if (now.HostCpu.On)
            {
                Check(new(NotificationKind.HostCpu, NotificationKind.HostCpu, "Host", "CPU", NotificationLink.Dashboard), HostUsage.CpuPercent(runtime), now.HostCpu, now.Recovered, seen);
            }

            if (now.HostMemory.On)
            {
                Check(new(NotificationKind.HostMemory, NotificationKind.HostMemory, "Host", "Memory", NotificationLink.Dashboard), HostUsage.MemoryPercent(runtime), now.HostMemory, now.Recovered, seen);
            }
        }

        if (events.Live && (now.ContainerCpu.On || now.ContainerMemory.On))
        {
            foreach (var container in (await containers.ListAsync(all: false, cancellationToken: cancellationToken)).Containers.Where(c => c.IsRunning))
            {
                if (now.ContainerCpu.On)
                {
                    Check(new($"{NotificationKind.ContainerCpu}:{container.Id}", NotificationKind.ContainerCpu, container.Name, "CPU", NotificationLink.Containers), Percents.Parse(container.CpuPercent), now.ContainerCpu, now.Recovered, seen);
                }

                if (now.ContainerMemory.On)
                {
                    Check(new($"{NotificationKind.ContainerMemory}:{container.Id}", NotificationKind.ContainerMemory, container.Name, "Memory", NotificationLink.Containers), Percents.Parse(container.MemPercent), now.ContainerMemory, now.Recovered, seen);
                }
            }
        }

        // What was not read this beat — switched off, a container gone, the
        // session down — starts afresh when it is read again, without a word.
        foreach (var key in _watches.Keys.Where(key => !seen.Contains(key)).ToList())
        {
            _watches.Remove(key);
        }
    }

    /// <summary>
    /// The agent's working set against its limit: a notification, and a
    /// restart when it was past it in so many of the last minutes. When it
    /// notifies, the log says where the memory is, so a cause can be found
    /// from the log alone.
    /// </summary>
    private void CheckAgentMemory(AgentMemoryWatch limit, bool recovered, HashSet<string> seen)
    {
        var megabytes = Environment.WorkingSet / (1024.0 * 1024);
        RestartWhenPast(limit, megabytes);
        var reading = new Reading(NotificationKind.AgentMemory, NotificationKind.AgentMemory, "Agent", "Memory", NotificationLink.System);
        if (limit.On && Check(reading, megabytes, limit.Megabytes, limit.Minutes, Megabytes, recovered, seen))
        {
            var gc = GC.GetGCMemoryInfo();
            logger.LogWarning(
                "agent memory: working set {WorkingSet}, managed heap {Heap}, committed by the GC {Committed}, collections gen0 {Gen0} gen1 {Gen1} gen2 {Gen2}",
                Megabytes(megabytes), Megabytes(gc.HeapSizeBytes / (1024.0 * 1024)), Megabytes(gc.TotalCommittedBytes / (1024.0 * 1024)),
                GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
        }
    }

    /// <summary>
    /// Asks for the agent's restart once its memory was past its limit in
    /// <see cref="AgentMemoryWatch.RestartPast"/> of the last
    /// <see cref="AgentMemoryWatch.RestartWithin"/> minutes; the minutes are
    /// counted afresh after each request, so one that could not be made is
    /// asked again only when they are met again.
    /// </summary>
    private void RestartWhenPast(AgentMemoryWatch limit, double megabytes)
    {
        if (!limit.Restart)
        {
            _agentMemoryPast.Clear();
            return;
        }

        if (!_agentMemoryPast.Record(time.GetUtcNow(), megabytes > limit.Megabytes, limit.RestartPast, limit.RestartWithin) || restarter.Requested)
        {
            return;
        }

        _agentMemoryPast.Clear();
        restarter.Request($"Its memory was past {Megabytes(limit.Megabytes)} in {limit.RestartPast} of the last {limit.RestartWithin} minutes; it is {Megabytes(megabytes)} now.");
    }

    private static string Megabytes(double megabytes) => $"{Math.Round(megabytes).ToString("N0", CultureInfo.InvariantCulture)} MB";

    /// <summary>One reading against its threshold in percent; null, not known, says nothing.</summary>
    private void Check(Reading reading, double? value, NotificationThreshold threshold, bool recovered, HashSet<string> seen) =>
        Check(reading, value, threshold.Percent, threshold.Minutes, percent => Percents.Text(Math.Round(percent)), recovered, seen);

    /// <summary>
    /// One reading against a limit, written in its unit by <paramref name="text"/>;
    /// null, not known, says nothing. Whether it notified, at this reading, that it is past.
    /// </summary>
    private bool Check(Reading reading, double? value, int limit, int minutes, Func<double, string> text, bool recovered, HashSet<string> seen)
    {
        if (value is not { } amount)
        {
            return false;
        }

        seen.Add(reading.Key);
        var at = time.GetUtcNow();
        if (!_watches.TryGetValue(reading.Key, out var watch))
        {
            watch = new Watch();
            _watches[reading.Key] = watch;
        }

        if (amount > limit)
        {
            watch.Since ??= at;
            if (!watch.Said && at - watch.Since >= TimeSpan.FromMinutes(minutes))
            {
                watch.Said = true;
                var held = minutes > 0 ? $" for {minutes} min" : "";
                notifier.Raise(reading.Kind, NotificationSeverity.Warning,
                    $"{reading.Subject}: {reading.Measure} at {text(amount)}",
                    $"{reading.Measure} has been past {text(limit)}{held}.", reading.Link);
                return true;
            }

            return false;
        }

        if (watch.Said && recovered)
        {
            notifier.Raise(reading.Kind, NotificationSeverity.Info,
                $"{reading.Subject}: {reading.Measure} back to {text(amount)}",
                $"{reading.Measure} is under {text(limit)} again.", reading.Link);
        }

        watch.Since = null;
        watch.Said = false;
        return false;
    }

    /// <summary>What a reading is: its key, its notification's kind, what it is of, the measure, the page it opens.</summary>
    private sealed record Reading(string Key, string Kind, string Subject, string Measure, string Link);

    private sealed class Watch
    {
        public DateTimeOffset? Since { get; set; }

        public bool Said { get; set; }
    }
}
