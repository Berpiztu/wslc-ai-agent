[assembly: HostingStartup(typeof(Berpiztu.SshTunnels.Startup))]

namespace Berpiztu.SshTunnels;

/// <summary>The plugin's start: its tunnels, kept up by a background service, and its page and API.</summary>
public sealed class Startup : IHostingStartup
{
    public void Configure(IWebHostBuilder builder) => builder.ConfigureServices(services =>
    {
        services.AddSingleton<TunnelStore>();
        services.AddSingleton<TunnelEvents>();
        services.AddSingleton<OwnProcesses>();
        services.AddSingleton<TunnelSupervisor>();
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<TunnelSupervisor>());
        services.AddTransient<IStartupFilter, Endpoints>();
    });
}
