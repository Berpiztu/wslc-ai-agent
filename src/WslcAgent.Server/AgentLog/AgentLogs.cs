using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using WslcAgent.ApiClient.Contracts;
using WslcAgent.Mcp;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.AgentLog;

/// <summary>
/// The Logs page's reading of <see cref="AgentLogFile"/>:
/// files parsed into entries (a line in the log format starts
/// one, the lines after it are its details), merged by timestamp, the last
/// <c>tail</c> kept; deleting rewrites each file without the chosen entries.
/// A tail is read from the end of each file, and everything else entry by
/// entry, so what is held does not grow with the files: reading every file
/// whole on each refresh of the page took gigabytes once a file was large,
/// and failed for want of memory.
/// A <c>wslc</c> command's entry is read back as the command it records
/// (<see cref="CliTraceBlock"/>), and the commands running at this moment,
/// which are not in any file yet, are listed after the last entry — so the
/// page shows what CLI Activity showed, and the <c>cli_activity</c> tool reads
/// its commands from the same place.
/// <para>
/// A list is abridged: a command's entry carries its outcome line and not its
/// output, which is read whole, by id, when a row is opened
/// (<see cref="Entries"/>). The whole list with every output inside was tens
/// of megabytes, deserialised in the browser every two seconds, and it left
/// the application slow long after the page was closed.
/// </para>
/// </summary>
public sealed partial class AgentLogs(AgentLogFile file, ICliActivity activity) : ICliActivityLog
{
    public const int DefaultTail = 500;
    public const int MaxTail = 5000;

    /// <summary>
    /// An entry's id is its file and its line: the file's ordinal (the order this
    /// process first saw it) times this, plus the line its entry starts on. It
    /// does not move when another process writes an older line in between, as a
    /// position in the merged stream did, so a page can ask for what comes after
    /// the last id it has, and delete by id, and be answered about the same entry.
    /// </summary>
    public const int IdsPerFile = 1 << 22;

    /// <summary>The level a running command is listed under: a state, not a severity, since nothing has been written yet.</summary>
    public const string RunningLevel = "RUNNING";

    private const string TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff";

    /// <summary>The end of a file read first for a tail: some five hundred entries, at the size a command's entry is written.</summary>
    private const long TailWindow = 256 * 1024;

    private const int ScanBuffer = 64 * 1024;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Dictionary<string, int> _ordinals = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The last <paramref name="tail"/> entries of the files, then the commands
    /// running right now — abridged. With <paramref name="after"/>, only the
    /// entries after that one among the last <see cref="MaxTail"/>: what a page
    /// that keeps refreshing asks for, so its list only grows at the end and what
    /// is being read never moves; an id that is no longer there (deleted, or
    /// further back) answers with the tail.
    /// </summary>
    public IReadOnlyList<AgentLogEntry> Read(int? tail, int? after = null)
    {
        var entries = Last(after is null ? NormalizeTail(tail) : MaxTail);
        var index = after is { } id ? entries.FindIndex(entry => entry.Id == id) : -1;
        var kept = index >= 0 ? entries.Skip(index + 1).ToList() : Tail(entries, tail);
        return [.. kept.Select(entry => ToContract(entry, whole: false)), .. activity.Running().Select(RunningEntry)];
    }

    /// <summary>The entries with these ids, whole: a command's output entire, never cut. Only the files they are in are read.</summary>
    public IReadOnlyList<AgentLogEntry> Entries(IReadOnlyCollection<int> entryIds)
    {
        var ids = entryIds.ToHashSet();
        var ordinals = ids.Select(id => id / IdsPerFile).ToHashSet();
        return Merge(file.Files().Where(path => ordinals.Contains(Ordinal(path)))
                .SelectMany(path => Numbered(AllOf(path), path).Where(entry => ids.Contains(entry.Id))))
            .Select(entry => ToContract(entry, whole: true)).ToList();
    }

    /// <summary>
    /// Every entry whose message begins with <paramref name="prefix"/>, of every
    /// file and not a tail, the oldest first, the prefix taken off: one kind of
    /// work's own lines followed through the whole log (a volume's backups,
    /// <see cref="Volumes.VolumeBackups.Prefix"/>).
    /// </summary>
    public IReadOnlyList<(string Timestamp, string Level, string Message)> Messages(string prefix) =>
        [.. Merge(file.Files().SelectMany(path => AllOf(path).Where(entry => entry.Message.StartsWith(prefix, StringComparison.Ordinal))))
            .Select(entry => (entry.Timestamp, entry.Level, entry.Message[prefix.Length..]))];

    /// <summary>The <c>wslc</c> commands, newest first: the ones running now, then the finished ones among the last <see cref="MaxTail"/> entries.</summary>
    public IReadOnlyList<CliTraceEntry> Recent(int max)
    {
        var running = Enumerable.Reverse(activity.Running());
        var finished = Enumerable.Reverse(Last(MaxTail)).Select(CommandOf).OfType<CliTraceEntry>();
        return [.. running.Concat(finished).Take(Math.Max(1, max))];
    }

    /// <summary>The same entries as plain text.</summary>
    public string Text(int? tail)
    {
        var kept = Last(NormalizeTail(tail));
        if (kept.Count == 0)
        {
            return "No logs yet.";
        }

        var text = new StringBuilder();
        foreach (var entry in kept)
        {
            text.Append(entry.Timestamp).Append(" | ").Append(entry.Level.PadRight(8)).Append(" | ")
                .Append(entry.Source).Append(" - ").Append(entry.Message).Append('\n');
            foreach (var detail in entry.Details)
            {
                text.Append(detail).Append('\n');
            }
        }

        return text.ToString().TrimEnd('\n');
    }

    /// <summary>Removes the entries with these ids from the files they came from; how many went.</summary>
    public int Delete(IReadOnlyCollection<int> entryIds)
    {
        if (entryIds.Count == 0)
        {
            return 0;
        }

        var ids = entryIds.ToHashSet();
        return Rewrite(entry => !ids.Contains(entry.Id));
    }

    /// <summary>Empties every file: the whole log goes, the entries past the tail included; how many went.</summary>
    public int Clear() => Rewrite(_ => false);

    /// <summary>
    /// Rewrites each file with the entries <paramref name="keep"/> keeps; how
    /// many were dropped. What is kept goes through a file beside it first, so
    /// a file is never held whole in memory.
    /// </summary>
    private int Rewrite(Func<Entry, bool> keep)
    {
        var deleted = 0;
        lock (file.Gate)
        {
            foreach (var path in file.Files())
            {
                var kept = path + ".rewrite";
                try
                {
                    var removed = 0;
                    using (var writer = new StreamWriter(kept, append: false, Utf8))
                    {
                        foreach (var entry in Numbered(AllOf(path), path))
                        {
                            if (!keep(entry))
                            {
                                removed++;
                                continue;
                            }

                            foreach (var line in entry.RawLines)
                            {
                                writer.Write(line);
                                writer.Write('\n');
                            }
                        }
                    }

                    if (removed > 0)
                    {
                        using var source = File.OpenRead(kept);
                        using var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                        source.CopyTo(target);
                        deleted += removed;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A file another process still holds keeps its entries; the others are rewritten.
                }
                finally
                {
                    File.Delete(kept);
                }
            }
        }

        return deleted;
    }

    internal static int NormalizeTail(int? tail) => tail is null or <= 0 ? DefaultTail : Math.Min(tail.Value, MaxTail);

    /// <summary>Entries of lines read in the order written, each knowing the line of its file it starts on (<paramref name="firstLine"/> for the first line given); lines before the first entry belong to one that began earlier, and are left out.</summary>
    internal static IEnumerable<Entry> Parse(IEnumerable<string> lines, string path, int firstLine = 0)
    {
        Entry? current = null;
        var number = firstLine;
        foreach (var line in lines)
        {
            var match = EntryLine().Match(line);
            if (match.Success)
            {
                if (current is not null)
                {
                    yield return current;
                }

                current = new Entry(path, number, match.Groups["timestamp"].Value, match.Groups["level"].Value,
                    match.Groups["source"].Value.Trim(), match.Groups["message"].Value, [], [line]);
            }
            else if (current is not null)
            {
                current.Details.Add(line);
                current.RawLines.Add(line);
            }

            number++;
        }

        if (current is not null)
        {
            yield return current;
        }
    }

    private static List<Entry> Tail(List<Entry> entries, int? tail) =>
        entries.Skip(Math.Max(0, entries.Count - NormalizeTail(tail))).ToList();

    /// <summary>
    /// The last <paramref name="count"/> entries of every file merged, exactly:
    /// each of them is among the last <paramref name="count"/> of its own file,
    /// so only the end of each file is read, however long it is.
    /// </summary>
    private List<Entry> Last(int count)
    {
        var merged = Merge(file.Files().SelectMany(path => Numbered(TailOf(path, count), path))).ToList();
        return merged.Count > count ? merged[^count..] : merged;
    }

    /// <summary>Entries of several files as one stream, by time; within a file, in the order written.</summary>
    private static IOrderedEnumerable<Entry> Merge(IEnumerable<Entry> entries) =>
        entries.OrderBy(entry => entry.Timestamp, StringComparer.Ordinal).ThenBy(entry => entry.File, StringComparer.Ordinal);

    /// <summary>Each entry with its id (<see cref="IdsPerFile"/>).</summary>
    private IEnumerable<Entry> Numbered(IEnumerable<Entry> entries, string path)
    {
        var first = Ordinal(path) * IdsPerFile;
        return entries.Select(entry => entry with { Id = first + entry.Line });
    }

    /// <summary>A file's number, given the first time this process sees it and kept for as long as the process runs.</summary>
    private int Ordinal(string path)
    {
        lock (_ordinals)
        {
            if (!_ordinals.TryGetValue(path, out var ordinal))
            {
                ordinal = _ordinals.Count;
                _ordinals[path] = ordinal;
            }

            return ordinal;
        }
    }

    /// <summary>
    /// The last <paramref name="count"/> entries of one file, read from its end:
    /// a window of <see cref="TailWindow"/> bytes, four times larger each time
    /// it holds fewer, until it does or reaches the start. The lines before the
    /// window are counted, not read, for the line each entry starts on.
    /// </summary>
    private static List<Entry> TailOf(string path, int count)
    {
        using var stream = TryOpen(path);
        if (stream is null)
        {
            return [];
        }

        var length = stream.Length;
        for (var window = TailWindow; ; window *= 4)
        {
            var from = LineStartFrom(stream, Math.Max(0, length - window));
            var firstLine = CountLines(stream, from);
            var entries = Parse(LinesFrom(stream, from), path, firstLine).ToList();
            if (entries.Count >= count || from == 0)
            {
                return entries.Count > count ? entries[^count..] : entries;
            }
        }
    }

    /// <summary>Every entry of one file, read as it goes: nothing but the entry at hand is held.</summary>
    private static IEnumerable<Entry> AllOf(string path)
    {
        using var stream = TryOpen(path);
        if (stream is null)
        {
            yield break;
        }

        foreach (var entry in Parse(LinesFrom(stream, 0), path))
        {
            yield return entry;
        }
    }

    /// <summary>A file the writer holds is opened through its share mode; a transient lock reads as empty.</summary>
    private static FileStream? TryOpen(string path)
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The lines from <paramref name="offset"/>, which starts one. The writer ends every line with a lone <c>\n</c>.</summary>
    private static IEnumerable<string> LinesFrom(FileStream stream, long offset)
    {
        stream.Position = offset;
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    /// <summary>Where the first line that starts at or after <paramref name="start"/> begins; the file's end when none does.</summary>
    private static long LineStartFrom(FileStream stream, long start)
    {
        if (start == 0)
        {
            return 0;
        }

        var buffer = new byte[ScanBuffer];
        stream.Position = start - 1;
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            var newline = buffer.AsSpan(0, read).IndexOf((byte)'\n');
            if (newline >= 0)
            {
                return stream.Position - read + newline + 1;
            }
        }

        return stream.Position;
    }

    /// <summary>How many lines end before <paramref name="end"/>.</summary>
    private static int CountLines(FileStream stream, long end)
    {
        var buffer = new byte[ScanBuffer];
        var lines = 0;
        stream.Position = 0;
        for (var left = end; left > 0;)
        {
            var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
            if (read == 0)
            {
                break;
            }

            lines += buffer.AsSpan(0, read).Count((byte)'\n');
            left -= read;
        }

        return lines;
    }

    /// <summary>
    /// The entry as the API hands it. Abridged, a command's entry keeps its
    /// outcome line and drops the output sections and the output itself; any
    /// other entry is small and travels whole either way.
    /// </summary>
    private static AgentLogEntry ToContract(Entry entry, bool whole)
    {
        var command = CommandOf(entry);
        var lines = whole || command is null ? entry.Details : entry.Details.TakeWhile(line => !CliTraceBlock.BeginsOutput(line)).ToList();
        var details = Header(entry.Timestamp.Length > 0 ? entry.Timestamp : "n/a", entry.Level, entry.Source, entry.Message);
        if (lines.Count > 0)
        {
            details.Add("");
            details.AddRange(lines);
        }

        if (!whole && command is not null)
        {
            command = command with { Stdout = "", Stderr = "" };
        }

        return new AgentLogEntry(entry.Id, entry.Timestamp, entry.Timestamp[..^2], LevelOf(entry, command), entry.Source, entry.Message, details,
            command?.Kind ?? (entry.Source.StartsWith(Plugins.PluginHost.LogPrefix, StringComparison.Ordinal) ? CliTraceDescription.Plugins : KindOf(entry.Message)), command);
    }

    /// <summary>
    /// A command that failed is an error, whatever its line says: files
    /// written by older versions say WARNING for one, and the page's Error filter
    /// has to find every failure in the file, not only those written since.
    /// </summary>
    private static string LevelOf(Entry entry, CliTraceEntry? command) =>
        command is { Status: "error" or "timeout" } ? "ERROR" : entry.Level;

    /// <summary>A command not yet in the file, as the row it will become: the same source, the same message, its start for a time.</summary>
    private static AgentLogEntry RunningEntry(CliTraceEntry command)
    {
        var timestamp = command.StartedAt.LocalDateTime.ToString(TimestampFormat, CultureInfo.InvariantCulture);
        var source = typeof(CliActivity).FullName!;
        return new AgentLogEntry(null, timestamp, timestamp[..^2], RunningLevel, source, command.CommandLine,
            Header(timestamp, RunningLevel, source, command.CommandLine), command.Kind, command);
    }

    private static List<string> Header(string timestamp, string level, string source, string message) =>
        [$"Timestamp: {timestamp}", $"Level: {level}", $"Source: {source}", $"Message: {message}"];

    private static CliTraceEntry? CommandOf(Entry entry) =>
        CliTraceBlock.Read(entry.Message, entry.Details, FinishedAt(entry.Timestamp));

    /// <summary>The entry's time as written: local, to the millisecond.</summary>
    private static DateTimeOffset FinishedAt(string timestamp) =>
        new(DateTime.SpecifyKind(DateTime.ParseExact(timestamp, TimestampFormat, CultureInfo.InvariantCulture), DateTimeKind.Local));

    /// <summary>The resource a logged <c>wslc</c> command line acts on, the group the type chips filter by; a step of a file transfer is a file transfer, and so is a step of the agent's own update, which waits for them; a line of a volume's or a container's backup or restore is a backup; a notification goes with what raised it, as its line names; any other message is general.</summary>
    internal static string KindOf(string message) =>
        Notifications.Notifier.AreaIn(message) is { } area ? area
        : message.StartsWith(Volumes.VolumeBackups.Prefix, StringComparison.Ordinal)
            || message.StartsWith(Containers.ContainerBackups.Prefix, StringComparison.Ordinal)
            || message.StartsWith(Projects.ProjectBackups.Prefix, StringComparison.Ordinal) ? CliTraceDescription.Backups
        : message.StartsWith("wslc ", StringComparison.Ordinal)
            ? CliTraceDescription.Describe(message[5..].Split(' ', StringSplitOptions.RemoveEmptyEntries)).Kind
        : message.StartsWith(CliTraceDescription.TransferProgram + " ", StringComparison.Ordinal)
            || message.StartsWith(Containers.ContainerTransfers.LogPrefix, StringComparison.Ordinal)
            || message.StartsWith(Updates.AgentUpdater.LogPrefix, StringComparison.Ordinal)
            ? CliTraceDescription.Transfers
        : CliTraceDescription.General;

    /// <summary>One parsed entry, the line of its file it starts on, and the raw lines it came from, for a rewrite.</summary>
    internal sealed record Entry(string File, int Line, string Timestamp, string Level, string Source, string Message, List<string> Details, List<string> RawLines)
    {
        public int Id { get; init; }
    }

    [GeneratedRegex(@"^(?<timestamp>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}) \| (?<level>[A-Z]+)\s*\| (?<source>[^-]+) - (?<message>.*)$")]
    private static partial Regex EntryLine();
}
