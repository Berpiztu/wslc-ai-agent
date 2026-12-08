namespace WslcAgent.Server.Notifications;

/// <summary>
/// Whether a reading was past its limit, once a minute, for the last minutes
/// asked about: the agent's memory restarts it when it was past in so many of
/// them. A minute is counted from its first reading; the readings after it in
/// the same minute change nothing. A pause of the readings does not count as
/// minutes under the limit: only minutes read are counted.
/// </summary>
public sealed class PastMinutes
{
    private readonly Queue<bool> _minutes = new();
    private DateTimeOffset? _counted;

    /// <summary>
    /// Records a reading; whether it was past its limit in at least
    /// <paramref name="past"/> of the last <paramref name="within"/> minutes.
    /// </summary>
    public bool Record(DateTimeOffset at, bool isPast, int past, int within)
    {
        if (_counted is null || at - _counted >= TimeSpan.FromMinutes(1))
        {
            _counted = at;
            _minutes.Enqueue(isPast);
        }

        while (_minutes.Count > Math.Max(within, 1))
        {
            _minutes.Dequeue();
        }

        return _minutes.Count(minute => minute) >= Math.Max(past, 1);
    }

    /// <summary>
    /// Starts counting afresh: after a restart that could not be made, the
    /// minutes are counted again before the next. The minute being read stays
    /// counted, so the reading after this one, seconds later, is not a new
    /// minute: a restart asked for in vain is asked again a minute later at
    /// the soonest, never every reading.
    /// </summary>
    public void Clear() => _minutes.Clear();
}
