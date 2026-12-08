using Microsoft.Extensions.Options;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Updates;

/// <summary>
/// Hands the installer over and steps aside. The agent cannot run its own
/// installer: the installer replaces the agent's files, and they are in use
/// while it runs. So the installer and the logon script are copied out of the
/// install folder, the script schedules a one-off task that runs the update in
/// the user's session (AgentLogonTask.ps1 -ScheduleUpdate), and the agent stops.
/// The task waits for the port to be free, runs the installer quietly with the
/// agent's own address, and the installer's last step starts the new agent —
/// or, when it fails, the task starts the old one again.
/// <para>
/// A task and not a child process: the agent lives inside its logon task, and
/// the installer re-registers that task, which would take a child of the agent
/// down with it halfway through the install.
/// </para>
/// </summary>
public sealed class AgentUpdateLauncher(IOptions<WslcOptions> options, IHostApplicationLifetime lifetime, ILogger<AgentUpdateLauncher> logger)
{
    /// <summary>Time for the notice that the agent is installing to reach the clients before it goes.</summary>
    private static readonly TimeSpan Farewell = TimeSpan.FromSeconds(1);

    /// <summary>Where the updater leaves how the install went.</summary>
    public string ResultPath => Path.Combine(options.Value.DataDirectory, "agent-update.result");

    /// <summary>Schedules the update of <paramref name="installer"/> (version <paramref name="version"/>) and stops the agent; throws when the task could not be scheduled, and the agent goes on.</summary>
    public void Launch(string installer, string version)
    {
        var folder = Path.Combine(Path.GetTempPath(), "wslc-ai-agent-update");
        Directory.CreateDirectory(folder);

        // Copies, not the originals: the package folder may be written again
        // while the installer runs, and the install folder is what it replaces.
        var staged = Path.Combine(folder, $"wslc-ai-agent-{version}.msi");
        File.Copy(installer, staged, overwrite: true);
        var script = Path.Combine(folder, LogonTaskScript.FileName);
        File.Copy(Path.Combine(AppContext.BaseDirectory, LogonTaskScript.FileName), script, overwrite: true);
        File.Delete(ResultPath);

        LogonTaskScript.Run(script, folder, ["-ScheduleUpdate", "-Msi", staged, "-Version", version, "-Result", ResultPath], "update");
        logger.LogWarning(AgentUpdater.LogPrefix + "The agent stops to update itself to {Version}: the task WSLC-AI-Agent-Update installs {Installer} and starts it again", version, staged);
        _ = StopAsync();
    }

    private async Task StopAsync()
    {
        await Task.Delay(Farewell);
        lifetime.StopApplication();
    }
}
