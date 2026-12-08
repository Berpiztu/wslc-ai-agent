using System.Diagnostics;

namespace WslcAgent.Server.Updates;

/// <summary>
/// Runs <c>AgentLogonTask.ps1</c>, the script installed beside the agent that
/// keeps its logon task, to schedule a one-off task that outlives the agent:
/// the update that replaces it, or the restart that starts it again. A task
/// and not a child process: the agent lives inside its logon task, and what
/// it starts itself ends with it.
/// </summary>
internal static class LogonTaskScript
{
    public const string FileName = "AgentLogonTask.ps1";

    /// <summary>Long enough for PowerShell to start and register a task on a busy machine.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>The installed script; null when the agent runs from a build, where there is no logon task.</summary>
    public static string? Installed()
    {
        var path = Path.Combine(AppContext.BaseDirectory, FileName);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Runs <paramref name="script"/> with <paramref name="arguments"/>; throws, naming <paramref name="what"/> is scheduled, when it does not end well in time.</summary>
    public static void Run(string script, string folder, IReadOnlyList<string> arguments, string what)
    {
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(powershell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            WorkingDirectory = folder,
        };
        foreach (var argument in (string[])["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"PowerShell did not start, so the {what} could not be scheduled.");
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(Timeout))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException($"Scheduling the {what} did not finish in time.");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Scheduling the {what} failed ({process.ExitCode}): {errors.Result.Trim()}");
        }
    }
}
