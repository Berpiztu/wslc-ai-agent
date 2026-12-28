using WslcAgent.ApiClient;
using WslcAgent.ApiClient.Contracts;

namespace Berpiztu.Wslc.Compose;

/// <summary>
/// A project's logs on the terminal, as Compose prints them: each line said
/// by its container, the names in a column and each in a colour of its own,
/// so several services writing at once can be told apart. Read once, or
/// followed: the agent is asked again every second for the lines after the
/// last one printed, by its stamp, so each line is printed once.
/// </summary>
/// <param name="services">The services to read; empty, the whole project; null, none of it: it is followed and nothing is shown.</param>
/// <param name="prefix">Each line said by its container; false prints the lines alone.</param>
/// <param name="shown">Which of the lines are printed; null for all of them.</param>
/// <param name="timestamps">Each line with the moment it was written.</param>
internal sealed class ProjectLogStream(WslcAgentApi api, string project, IReadOnlyList<string>? services, bool prefix, bool timestamps, Func<ProjectLogLine, bool>? shown = null)
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(1);

    /// <summary>How many times in a row the agent may fail to answer before the following is given up.</summary>
    private const int MaxFailures = 5;

    /// <summary>The colours the containers take in turn, as they first write.</summary>
    private static readonly string[] Colours = [Terminal.Cyan, Terminal.Yellow, Terminal.Green, Terminal.Magenta, Terminal.Blue];

    /// <summary>The containers that have written, in the order they first did: a container's place is its colour.</summary>
    private readonly List<string> _containers = [];

    /// <summary>The stamp of the last line printed: the next reading asks for what came after it.</summary>
    private string _last = "";

    /// <summary>How wide the names' column is: the longest name of the project, so the lines stand in one column from the first.</summary>
    private int _width;

    /// <summary>The names the lines will be said by, known before any is written: the column takes its width from them.</summary>
    public void Names(IEnumerable<string> containers) => _width = Math.Max(_width, containers.Select(name => name.Length).DefaultIfEmpty(0).Max());

    /// <summary>
    /// Prints what there is: the last <paramref name="tail"/> lines of each
    /// container (0: all), or, once something has been printed or with
    /// <paramref name="since"/>, the lines after that moment. True when any
    /// line was printed.
    /// </summary>
    public async Task<bool> ReadAsync(int tail, CancellationToken cancellationToken, string since = "")
    {
        if (services is null)
        {
            return false;
        }

        // Kept though nothing was written yet: the next reading starts from there too.
        _last = _last.Length > 0 ? _last : since;
        var logs = await api.GetProjectLogsAsync(project, _last.Length > 0 ? 0 : tail, _last, services, cancellationToken);
        foreach (var line in logs.Lines)
        {
            if (shown?.Invoke(line) != false)
            {
                Print(line);
            }

            _last = string.CompareOrdinal(line.Time, _last) > 0 ? line.Time : _last;
        }

        return logs.Lines.Count > 0;
    }

    /// <summary>
    /// Follows the logs until <paramref name="until"/> says to stop (asked
    /// after each reading) or the command is stopped. The containers go on
    /// whatever the agent answers, so one failed answer does not end it.
    /// </summary>
    public async Task FollowAsync(Func<Task<bool>> until, CancellationToken cancellationToken)
    {
        while (!await InsistAsync(until, cancellationToken))
        {
            await Task.Delay(Every, cancellationToken);
            await InsistAsync(() => ReadAsync(0, cancellationToken), cancellationToken);
        }

        // What was written between the last reading and the end.
        await InsistAsync(() => ReadAsync(0, cancellationToken), cancellationToken);
    }

    /// <summary>Asks the agent, again every second while it fails; the last failure is thrown, once it is said that the containers were left as they are.</summary>
    private static async Task<bool> InsistAsync(Func<Task<bool>> ask, CancellationToken cancellationToken)
    {
        for (var failures = 1; ; failures++)
        {
            try
            {
                return await ask();
            }
            catch (Exception ex) when (MayPass(ex, cancellationToken))
            {
                if (failures == MaxFailures)
                {
                    Terminal.Warning($"The logs are no longer followed: the agent failed {MaxFailures} times in a row. This stopped no container; wslc-compose logs -f goes back to them.");
                    throw;
                }
            }

            await Task.Delay(Every, cancellationToken);
        }
    }

    /// <summary>A failure the next try may not find: not a project that is gone, nor a sign-in that is missing, nor the command being stopped.</summary>
    private static bool MayPass(Exception ex, CancellationToken cancellationToken) => ex switch
    {
        _ when ex.IsSignInRequired() => false,
        AgentApiException api => api.StatusCode != 404,
        HttpRequestException => true,
        OperationCanceledException => !cancellationToken.IsCancellationRequested,
        _ => false,
    };

    private void Print(ProjectLogLine line)
    {
        if (!_containers.Contains(line.Container))
        {
            _containers.Add(line.Container);
            _width = Math.Max(_width, line.Container.Length);
        }

        var text = timestamps && line.Time.Length > 0 ? $"{line.Time} {line.Text}" : line.Text;
        Terminal.Line(prefix
            ? $"{Terminal.Tint($"{line.Container.PadRight(_width)}  |", Colours[_containers.IndexOf(line.Container) % Colours.Length])} {text}"
            : text);
    }
}
