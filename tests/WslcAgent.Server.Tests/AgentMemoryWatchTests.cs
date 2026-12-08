using System.Text.Json;
using WslcAgent.ApiClient.Contracts;
using WslcAgent.Server.Notifications;

namespace WslcAgent.Server.Tests;

/// <summary>The agent's own memory watched: its defaults, a settings file saved before it, and the minutes that restart the agent.</summary>
public sealed class AgentMemoryWatchTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_settings_file_saved_before_it_watches_with_the_defaults()
    {
        var saved = JsonSerializer.Serialize(NotificationSettings.Defaults with { AgentMemory = null }, JsonSerializerOptions.Web);

        var read = JsonSerializer.Deserialize<NotificationSettings>(saved, JsonSerializerOptions.Web)!;

        Assert.Null(read.AgentMemory);
        Assert.Equal(new AgentMemoryWatch(true, 1024, 5, true, 5, 15), read.AgentMemoryOrDefault());
        Assert.True(read.Allows(NotificationKind.AgentMemory));
        Assert.False((read with { AgentMemory = read.AgentMemoryOrDefault() with { On = false } }).Allows(NotificationKind.AgentMemory));
    }

    [Fact]
    public void It_restarts_when_past_in_enough_of_the_last_minutes()
    {
        var minutes = new PastMinutes();
        bool[] past = [true, false, true, true, false, true];
        var due = past.Select((isPast, minute) => minutes.Record(Start.AddMinutes(minute), isPast, past: 4, within: 15)).ToList();

        Assert.Equal([false, false, false, false, false, true], due);
    }

    [Fact]
    public void A_minute_counts_once_and_old_minutes_drop_out()
    {
        var minutes = new PastMinutes();

        // Twelve readings past the limit in one minute are one minute past it.
        for (var second = 0; second < 60; second += 5)
        {
            Assert.False(minutes.Record(Start.AddSeconds(second), true, past: 2, within: 3));
        }

        Assert.True(minutes.Record(Start.AddMinutes(1), true, past: 2, within: 3));
        // Two minutes under the limit push the two past ones out of the last three.
        Assert.True(minutes.Record(Start.AddMinutes(2), false, past: 2, within: 3));
        Assert.False(minutes.Record(Start.AddMinutes(3), false, past: 2, within: 3));

        // Cleared, the minute being read is not counted again: the next reading seconds later is not a new minute.
        minutes.Clear();
        Assert.False(minutes.Record(Start.AddMinutes(3).AddSeconds(5), true, past: 1, within: 3));
        Assert.True(minutes.Record(Start.AddMinutes(4), true, past: 1, within: 3));
    }
}
