using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.AgentLog;

/// <summary>
/// The agent's own log on disk, in this format
/// (<c>yyyy-MM-dd HH:mm:ss.fff | LEVEL    | source - message</c>, further lines
/// of a message below it). One file per process, so an agent restarting while
/// the old one still exits never shares a file; a file that would pass
/// <see cref="MaxBytes"/> is followed by the next part of it
/// (<c>wslc-ai-agent.PID.2.log</c>…), so an agent that runs for weeks does not
/// grow one file without end. Each time a file is opened or a part begun, the
/// other files older than a week go, and then the oldest until all of them
/// fit in <see cref="MaxTotalBytes"/>. Lines are queued and written by one
/// background writer that holds <see cref="Gate"/>, which the Logs page's
/// delete takes too.
/// </summary>
public sealed class AgentLogFile : IDisposable
{
    public const string FilePrefix = "wslc-ai-agent";

    /// <summary>The size a file is not let past: the batch that would go over it begins the next part.</summary>
    public const long MaxBytes = 20L * 1024 * 1024;

    /// <summary>What every file together may hold.</summary>
    public const long MaxTotalBytes = 5 * MaxBytes;

    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _writer;
    private int _part = 1;

    public AgentLogFile(IOptions<WslcOptions> options)
    {
        Directory = options.Value.EffectiveLogDirectory;
        CurrentPath = PartPath(_part);
        System.IO.Directory.CreateDirectory(Directory);
        Prune();
        _writer = Task.Run(WriteAsync);
    }

    public string Directory { get; }

    /// <summary>The file being written now: this process's latest part.</summary>
    public string CurrentPath { get; private set; }

    /// <summary>Held while lines are appended and while a delete rewrites the files.</summary>
    public Lock Gate { get; } = new();

    /// <summary>Every log file of the agent, current one included.</summary>
    public IReadOnlyList<string> Files() =>
        System.IO.Directory.Exists(Directory)
            ? System.IO.Directory.GetFiles(Directory, $"{FilePrefix}*.log")
            : [];

    public void Append(string entry) => _lines.Writer.TryWrite(entry);

    private async Task WriteAsync()
    {
        var reader = _lines.Reader;
        while (await reader.WaitToReadAsync())
        {
            var batch = new StringBuilder();
            while (reader.TryRead(out var line))
            {
                batch.Append(line);
            }

            try
            {
                lock (Gate)
                {
                    Write(Utf8.GetBytes(batch.ToString()));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A log line is not worth failing the agent for; the next batch tries again.
            }
        }
    }

    /// <summary>Appends a batch, first beginning the next part when it would take the file past <see cref="MaxBytes"/>. Called under <see cref="Gate"/>.</summary>
    private void Write(byte[] bytes)
    {
        var stream = Open();
        try
        {
            if (stream.Length > 0 && stream.Length + bytes.Length > MaxBytes)
            {
                stream.Dispose();
                CurrentPath = PartPath(++_part);
                Prune();
                stream = Open();
            }

            stream.Write(bytes);
        }
        finally
        {
            stream.Dispose();
        }
    }

    private FileStream Open() => new(CurrentPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);

    private string PartPath(int part) =>
        Path.Combine(Directory, part == 1 ? $"{FilePrefix}.{Environment.ProcessId}.log" : $"{FilePrefix}.{Environment.ProcessId}.{part}.log");

    /// <summary>Drops, of the files other than the current one, those older than <see cref="MaxAge"/>, then the oldest until every file fits in <see cref="MaxTotalBytes"/>.</summary>
    private void Prune()
    {
        var current = new FileInfo(CurrentPath);
        var total = current.Exists ? current.Length : 0;
        var others = Files()
            .Where(path => !path.Equals(CurrentPath, StringComparison.OrdinalIgnoreCase))
            .Select(path => new FileInfo(path))
            .OrderByDescending(file => file.LastWriteTimeUtc);
        foreach (var file in others)
        {
            try
            {
                if (DateTime.UtcNow - file.LastWriteTimeUtc > MaxAge || total + file.Length > MaxTotalBytes)
                {
                    file.Delete();
                }
                else
                {
                    total += file.Length;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still open in an exiting agent, or not ours to delete: it waits for the next part or the next start.
            }
        }
    }

    public void Dispose()
    {
        _lines.Writer.TryComplete();
        _writer.Wait(TimeSpan.FromSeconds(2));
    }
}
