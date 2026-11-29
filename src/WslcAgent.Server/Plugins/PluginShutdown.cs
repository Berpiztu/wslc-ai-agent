namespace WslcAgent.Server.Plugins;

/// <summary>
/// When the agent stops, every plugin is unloaded first, its background
/// services stopped: what a plugin started (a process, a connection) is ended
/// by the plugin itself, not left behind. Windows does not end a process's
/// children with it, and a plugin's <c>ssh</c> left running held its tunnel's
/// port on the VPS against the agent's next start (2026-11-28).
/// </summary>
public sealed class PluginShutdown(PluginHost host) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => host.UnloadAllAsync();
}
