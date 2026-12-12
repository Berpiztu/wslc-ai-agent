namespace WslcAgent.ApiClient.Contracts;

/// <summary>
/// What the agent sends over <c>/api/v1/events/stream</c>: the kinds of thing
/// that changed since the last notice, so a screen listing one of them reads it
/// again. Never the objects themselves — an event says a list is stale, and the
/// list is where the data comes from.
/// </summary>
/// <param name="Kinds">
/// The kinds, as <c>wslc</c> names them: <c>container</c>, <c>network</c>,
/// <c>image</c>, <c>volume</c> (wslc 3.0.4 on) — and <c>session</c>, the agent's own: a
/// session was started, stopped or chosen, from any client, or its event
/// stream died with it — and <c>agent-update</c>:
/// the agent's own update changed state (announced, cancelled, installing),
/// so every client reads it and shows or takes down its countdown — and
/// <c>notification</c>: the agent raised a notification, and whoever shows
/// them reads <c>GET /api/v1/notifications</c> after the last it saw.
/// </param>
/// <param name="Complete">
/// Everything is stale, not only the kinds named: the agent has just started
/// listening, or it lost the stream and what happened in between happened in
/// silence. A stopped session takes its containers down without one word of
/// warning on the way out, so a lost stream is never a quiet moment.
/// </param>
/// <param name="Reported">
/// On a complete notice, the kinds the agent's <c>wslc</c> reports at all, so
/// a list of one it does not report keeps reading on its own clock; null on
/// every other notice, and on any from an agent too old to say, which leaves
/// a client with <see cref="AlwaysReported"/>.
/// </param>
public sealed record ChangeNotice(IReadOnlyList<string> Kinds, bool Complete = false, IReadOnlyList<string>? Reported = null)
{
    /// <summary>Every kind at once: what a listener is told when it cannot trust what it has.</summary>
    public static readonly ChangeNotice Everything = new([Container, Network, Image, Volume, Session], Complete: true);

    /// <summary>The session alone changed: every client reads it again, so a stop made on one reaches the others without any of them polling.</summary>
    public static readonly ChangeNotice SessionChanged = new([Session]);

    public const string Container = "container";
    public const string Network = "network";
    public const string Image = "image";
    public const string Volume = "volume";
    public const string Session = "session";
    public const string AgentUpdate = "agent-update";
    public const string Notification = "notification";

    /// <summary>True when a screen listing <paramref name="kind"/> has to read it again.</summary>
    public bool Touches(string kind) => Complete || Kinds.Contains(kind);

    /// <summary>
    /// The kinds every <c>wslc</c> 3.0 reports: containers and networks.
    /// Volumes join them from 3.0.4 and images only from 3.1.0 (WSL #42116):
    /// 3.0.5's <c>DockerEventTracker.cpp</c> routes container, volume and
    /// network events and drops every other, so an image pulled or removed
    /// from a terminal was never heard before.
    /// </summary>
    public static readonly IReadOnlyList<string> AlwaysReported = [Container, Network];
}
