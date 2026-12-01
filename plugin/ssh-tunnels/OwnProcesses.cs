using System.Diagnostics;

namespace Berpiztu.SshTunnels;

/// <summary>
/// The <c>ssh</c> processes this plugin started, kept in <c>processes.json</c>
/// beside its settings: their id and when each started. Windows does not end a
/// process's children with it, so an agent that ended without unloading the
/// plugin (killed, a crash, the machine cut) left its ssh running, holding the
/// tunnel's port on the VPS, and every new start failed with
/// <c>remote port forwarding failed</c> (2026-11-28). At the plugin's start each
/// one recorded that still runs is ended: by its id, and only when it is still
/// that same process, ssh started at that same moment, never another that took
/// its id since.
/// </summary>
public sealed class OwnProcesses(ILogger<OwnProcesses> log)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _path = Path.Combine(TunnelStore.Folder, "processes.json");
    private readonly Lock _gate = new();

    private sealed record Started(int Id, DateTime At);

    /// <summary>An ssh just started: put in the job that ends it with the agent (<see cref="SshJob"/>), and recorded.</summary>
    public void Add(Process ssh)
    {
        if (SshJob.Hold(ssh) is var refused and not 0)
        {
            log.LogWarning("ssh {Id} could not be tied to the agent (Windows error {Error}): if the agent is killed, it is ended at the plugin's next start", ssh.Id, refused);
        }

        lock (_gate)
        {
            Save([.. Load().Where(kept => kept.Id != ssh.Id), new Started(ssh.Id, ssh.StartTime)]);
        }
    }

    public void Remove(int id)
    {
        lock (_gate)
        {
            Save([.. Load().Where(kept => kept.Id != id)]);
        }
    }

    /// <summary>Every ssh an earlier run of the plugin left running, ended.</summary>
    public void EndLeftOver()
    {
        lock (_gate)
        {
            foreach (var started in Load())
            {
                try
                {
                    using var process = Process.GetProcessById(started.Id);
                    if (process.ProcessName.Equals("ssh", StringComparison.OrdinalIgnoreCase) && Math.Abs((process.StartTime - started.At).TotalSeconds) < 1)
                    {
                        process.Kill(entireProcessTree: true);
                        log.LogWarning("Ended ssh {Id}, started {At:yyyy-MM-dd HH:mm:ss} by an earlier run and left running", started.Id, started.At);
                    }
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
                {
                    // Gone already, or not ours to end: nothing left to do.
                }
            }

            Save([]);
        }
    }

    private List<Started> Load()
    {
        try
        {
            return File.Exists(_path) ? JsonSerializer.Deserialize<List<Started>>(File.ReadAllText(_path), Json) ?? [] : [];
        }
        catch (Exception error) when (error is IOException or JsonException)
        {
            return [];
        }
    }

    private void Save(List<Started> started)
    {
        Directory.CreateDirectory(TunnelStore.Folder);
        File.WriteAllText(_path, JsonSerializer.Serialize(started, Json));
    }
}
