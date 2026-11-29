using System.Reflection;

namespace WslcAgent.Server.Plugins;

/// <summary>What a plugin's assembly says of itself: its name, its version, what it is, its hosting startups, and its own page, when it has one (<c>[assembly: AssemblyMetadata("PluginPage", "/plugins/…")]</c>).</summary>
internal sealed record PluginAssembly(string Name, string Version, string Description, IReadOnlyList<Type> Startups, string Page)
{
    /// <summary>The metadata a plugin names its page with: a path of the agent's, beginning with <c>/</c>.</summary>
    public const string PageKey = "PluginPage";

    public static PluginAssembly Of(Assembly assembly)
    {
        var name = assembly.GetName().Name ?? throw new ArgumentException("The assembly has no name.");
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? assembly.GetName().Version?.ToString()
            ?? "";
        var description = assembly.GetCustomAttribute<AssemblyDescriptionAttribute>()?.Description is { Length: > 0 } said ? said
            : assembly.GetCustomAttribute<AssemblyTitleAttribute>()?.Title ?? "";
        var startups = assembly.GetCustomAttributes<HostingStartupAttribute>().Select(startup => startup.HostingStartupType).ToList();
        var page = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(said => said.Key == PageKey)?.Value ?? "";
        return new PluginAssembly(name, version, description, startups, page.StartsWith('/') ? page : "");
    }
}
