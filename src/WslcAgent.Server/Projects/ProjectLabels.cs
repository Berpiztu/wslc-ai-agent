using System.Text.RegularExpressions;

namespace WslcAgent.Server.Projects;

/// <summary>
/// The labels a container of a project carries, which is how the project is
/// found again: by <c>wslc</c> itself, with no file of the agent's. The config
/// is the service as it was read when the container was made, so a later save
/// tells the services that changed from those that did not.
/// </summary>
public static partial class ProjectLabels
{
    public const string Project = "ai.berpiztu.wslc.project";
    public const string Service = "ai.berpiztu.wslc.service";
    public const string Config = "ai.berpiztu.wslc.config";

    /// <summary>On a container a <c>run</c> made: the service it was made from. It carries no service of its own, so nothing takes it for that one's.</summary>
    public const string OneOff = "ai.berpiztu.wslc.oneoff";

    /// <summary>Which of its service's containers it is, from the second on.</summary>
    public const string Number = "ai.berpiztu.wslc.number";

    /// <summary><c>project/service</c>, as a launch request carries it, in its two parts; both empty for a container on its own.</summary>
    public static (string Project, string Service) Split(string value)
    {
        var cut = value.IndexOf('/');
        return cut <= 0 ? ("", "") : (value[..cut], value[(cut + 1)..]);
    }

    /// <summary>
    /// What a container's labels say of its project, from the list's
    /// <c>Labels</c>: one text, <c>key=value</c> joined by commas. A value of
    /// ours has no comma in it. All empty for a container on its own.
    /// </summary>
    public static (string Project, string Service, string Config) Of(string labels) =>
        (Value(ProjectLabel(), labels), Value(ServiceLabel(), labels), Value(ConfigLabel(), labels));

    /// <summary>The service a one-off was made from; empty for any other container.</summary>
    public static string OneOffOf(string labels) => Value(OneOffLabel(), labels);

    /// <summary>Which of its service's containers it is: 1 unless it says another.</summary>
    public static int NumberOf(string labels) => int.TryParse(Value(NumberLabel(), labels), out var number) ? number : 1;

    [GeneratedRegex(@"(?:^|,)ai\.berpiztu\.wslc\.oneoff=(?<value>[^,]*)")]
    private static partial Regex OneOffLabel();

    [GeneratedRegex(@"(?:^|,)ai\.berpiztu\.wslc\.number=(?<value>[^,]*)")]
    private static partial Regex NumberLabel();

    private static string Value(Regex label, string labels) => label.Match(labels).Groups["value"].Value;

    [GeneratedRegex(@"(?:^|,)ai\.berpiztu\.wslc\.project=(?<value>[^,]*)")]
    private static partial Regex ProjectLabel();

    [GeneratedRegex(@"(?:^|,)ai\.berpiztu\.wslc\.service=(?<value>[^,]*)")]
    private static partial Regex ServiceLabel();

    [GeneratedRegex(@"(?:^|,)ai\.berpiztu\.wslc\.config=(?<value>[^,]*)")]
    private static partial Regex ConfigLabel();
}
