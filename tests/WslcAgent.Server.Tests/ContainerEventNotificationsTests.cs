using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using WslcAgent.ApiClient.Contracts;
using WslcAgent.Server.Notifications;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Tests;

/// <summary>
/// The notifications <c>wslc events</c> raises, as each wslc reports an end:
/// up to 3.0.1 <c>kill</c> then <c>stop</c>; from 3.0.2 <c>kill</c>, <c>die</c>,
/// <c>stop</c>, and a container that ends on its own only <c>die</c>. A wslc
/// that changed its words silenced the notification once without anyone
/// noticing, which is why this is tested.
/// </summary>
public sealed class ContainerEventNotificationsTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Id = "8449a1cce27f93";

    [Theory]
    [InlineData("stop")]
    [InlineData("die")]
    public async Task An_end_nobody_asked_for_notifies_once_with_its_exit_code(string end)
    {
        var (stops, _, notifier) = Agent();

        stops.Heard(Event(end, exitCode: 1));
        if (end == "die")
        {
            // Docker may still follow it with a stop of its own: the same end.
            stops.Heard(Event("stop"));
        }

        var told = Assert.Single(await RaisedAsync(notifier, 1));
        Assert.Equal(NotificationKind.ContainerStopped, told.Kind);
        Assert.Contains("exit code 1", told.Text);
    }

    [Fact]
    public async Task A_stop_asked_for_says_nothing_in_either_shape()
    {
        var (stops, _, notifier) = Agent();

        // wslc 3.0.1, then wslc 3.0.2, then an end on its own to have something to wait for.
        stops.Heard(Event("kill"));
        stops.Heard(Event("stop", exitCode: 137));
        stops.Heard(Event("kill"));
        stops.Heard(Event("die", exitCode: 137));
        stops.Heard(Event("stop"));
        stops.Heard(Event("die", exitCode: 2));

        var told = Assert.Single(await RaisedAsync(notifier, 1));
        Assert.Contains("exit code 2", told.Text);
    }

    /// <summary>
    /// A container that ends with 0 did what it was made to do (a shell with no
    /// terminal, a one-off job), and a recreate's rehearsal is the agent's own:
    /// neither is said. The end after them is, to have something to wait for.
    /// </summary>
    [Fact]
    public async Task An_end_with_0_and_a_helper_s_end_say_nothing()
    {
        var (stops, _, notifier) = Agent();

        stops.Heard(Event("die", exitCode: 0));
        stops.Heard(Event("stop"));
        stops.Heard(new WslcEvent(DateTimeOffset.UtcNow, "container", "die", "5e7a1cce27f9", 3, "wslc-agent-rehearsal-e5353879bd69"));
        stops.Heard(Event("die", exitCode: 2));

        var told = Assert.Single(await RaisedAsync(notifier, 1));
        Assert.Contains("exit code 2", told.Text);
    }

    /// <summary>
    /// wslc's own restart policy waits longer each time before it starts a
    /// container again (26 s after nine restarts): whether the end is said is
    /// decided by wslc's rule, not by how long the start takes to come.
    /// </summary>
    [Fact]
    public void An_end_wslc_will_restart_is_not_said()
    {
        RestartPolicyInfo Native(string policy, int restarts) => new(policy, RestartPolicyInfo.Stopped, false, Native: true, RestartCount: restarts);

        Assert.True(ContainerStops.WslcRestarts(Native("always", 40), 0));
        Assert.True(ContainerStops.WslcRestarts(Native("unless-stopped", 0), 137));
        Assert.True(ContainerStops.WslcRestarts(Native("on-failure", 9), 3));
        Assert.True(ContainerStops.WslcRestarts(Native("on-failure:2", 1), 3));
        Assert.False(ContainerStops.WslcRestarts(Native("on-failure:2", 2), 3));
        Assert.False(ContainerStops.WslcRestarts(Native("on-failure", 0), 0));
        Assert.False(ContainerStops.WslcRestarts(RestartPolicyInfo.None, 3));
    }

    [Fact]
    public async Task Unhealthy_notifies_once_until_the_container_is_healthy_again()
    {
        var (_, health, notifier) = Agent();

        health.Heard(Event("health_status: unhealthy"));
        health.Heard(Event("health_status: unhealthy"));
        health.Heard(Event("health_status: healthy"));
        health.Heard(Event("health_status: unhealthy"));

        var told = await RaisedAsync(notifier, 2);
        Assert.Equal(2, told.Count);
        Assert.All(told, notification => Assert.Equal(NotificationKind.ContainerUnhealthy, notification.Kind));
        Assert.All(told, notification => Assert.Equal(NotificationSeverity.Warning, notification.Severity));
    }

    private (ContainerStops Stops, ContainerHealth Health, Notifier Notifier) Agent()
    {
        var services = factory.Agent(new FakeWslcRunner()).Services;
        return (services.GetRequiredService<ContainerStops>(), services.GetRequiredService<ContainerHealth>(), services.GetRequiredService<Notifier>());
    }

    private static WslcEvent Event(string action, int? exitCode = null) =>
        new(DateTimeOffset.UtcNow, "container", action, Id, exitCode);

    /// <summary>
    /// What was raised about containers, once at least <paramref name="expected"/>
    /// are: a notification looks up its container's name first, in the
    /// background. The host's own are left out: the agent under test watches
    /// the machine it runs on, and a disk past 90% there raised one of its own.
    /// </summary>
    private static async Task<IReadOnlyList<AgentNotification>> RaisedAsync(Notifier notifier, int expected)
    {
        for (var tries = 0; tries < 50 && Containers(notifier).Count < expected; tries++)
        {
            await Task.Delay(20);
        }

        // A moment more, so a notification that should not come has had its chance to.
        await Task.Delay(100);
        return Containers(notifier);
    }

    private static List<AgentNotification> Containers(Notifier notifier) =>
        [.. notifier.After(0).Notifications.Where(notification => notification.Kind.StartsWith("container-", StringComparison.Ordinal))];
}
