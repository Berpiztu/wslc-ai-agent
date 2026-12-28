namespace WslcAgent.ApiClient.Contracts;

/// <summary>A command to run inside a container with the caller's own terminal, or its input and output: the first message of <c>/containers/{id}/exec/attach</c>.</summary>
/// <param name="Command">The command and its arguments, each as it is: nothing splits them again.</param>
/// <param name="Env">Environment variables for it, <c>KEY=value</c> each.</param>
/// <param name="User">Who runs it (<c>name|uid|uid:gid</c>); empty for the container's own.</param>
/// <param name="Workdir">The folder it starts in, inside the container; empty for the container's own.</param>
/// <param name="Terminal">Behind a terminal, as someone at one has it; false, its output and its errors apart and untouched.</param>
/// <param name="Detach">Left running in the background: it is over as soon as it has started.</param>
/// <param name="Columns">The terminal's width.</param>
/// <param name="Rows">The terminal's height.</param>
public sealed record AttachedStart(
    IReadOnlyList<string> Command,
    IReadOnlyList<string>? Env = null,
    string User = "",
    string Workdir = "",
    bool Terminal = false,
    bool Detach = false,
    int Columns = 120,
    int Rows = 30);

/// <summary>What the two ends of a command's connection say to each other, beside the bytes of its streams.</summary>
/// <param name="Type">One of the constants below.</param>
/// <param name="Start">With <see cref="Begin"/>, the command.</param>
/// <param name="Columns">With <see cref="Resize"/>, the terminal's new width.</param>
/// <param name="Rows">With <see cref="Resize"/>, its new height.</param>
/// <param name="Code">With <see cref="Exit"/>, the code the command ended with.</param>
/// <param name="Text">With <see cref="Failed"/>, why.</param>
public sealed record AttachedMessage(string Type, AttachedStart? Start = null, int Columns = 0, int Rows = 0, int Code = 0, string Text = "")
{
    /// <summary>Client: the command to run, once, first of all.</summary>
    public const string Begin = "start";

    /// <summary>Client: there is nothing more for the command to read.</summary>
    public const string EndOfInput = "eof";

    /// <summary>Client: its window changed size.</summary>
    public const string Resize = "resize";

    /// <summary>Agent: the command ended, everything it printed sent before.</summary>
    public const string Exit = "exit";

    /// <summary>Agent: the command could not be started.</summary>
    public const string Failed = "error";
}
