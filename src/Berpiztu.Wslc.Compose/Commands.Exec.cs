using WslcAgent.ApiClient.Contracts;

namespace Berpiztu.Wslc.Compose;

/// <summary><c>exec</c>: a command inside the container of a service that is running.</summary>
internal sealed partial class Commands
{
    /// <summary>The level from which the agent runs a command with its caller's terminal or streams.</summary>
    private const int AttachesCommands = 63;

    private async Task<int> ExecAsync()
    {
        if (agent.ApiLevel < AttachesCommands)
        {
            throw new CommandFailed($"The agent at {agent.Address} is older than this wslc-compose and has no exec. Update the agent.");
        }

        var service = arguments.Services[0];
        var project = await _file.ProjectNameAsync(Stop);
        if (arguments.Number(Arguments.IndexOption) is > 1 and var index)
        {
            // A service has one container here.
            throw new CommandFailed($"service \"{service}\" is not running container #{index}");
        }

        if ((await Api.GetProjectContainersAsync(project, Stop)).FirstOrDefault(member => member.Service == service && member.Running) is not { } container)
        {
            throw new CommandFailed($"service \"{service}\" is not running");
        }

        if (DryRun([$"would run in container {container.Name}: {string.Join(' ', arguments.Inside)}"]))
        {
            return Program.Ok;
        }

        var detached = arguments.Has(Arguments.Detach);
        return await new AttachedCommand(Stop).RunAsync(Api.ContainerExecAttachUrl(container.Id), new AttachedStart(
            arguments.Inside,
            Assigned(Arguments.Env),
            arguments.Last(Arguments.User),
            arguments.Last(Arguments.WorkingFolder),
            Terminal: !detached && HasTerminal,
            Detach: detached));
    }

    /// <summary>A terminal is given unless told not to, or when either end of this command is not one: a file, or another program.</summary>
    private bool HasTerminal => !arguments.Has(Arguments.NoTty) && !Console.IsInputRedirected && !Console.IsOutputRedirected;

    /// <summary>An option's <c>NAME=value</c> pairs: one written by its name alone takes the value this terminal has for it, and is left out when it has none, as Compose does.</summary>
    private List<string> Assigned(string option) =>
    [
        .. arguments.Values(option)
            .Select(pair => pair.Contains('=') ? pair : Environment.GetEnvironmentVariable(pair) is { } value ? $"{pair}={value}" : "")
            .Where(pair => pair.Length > 0),
    ];
}
