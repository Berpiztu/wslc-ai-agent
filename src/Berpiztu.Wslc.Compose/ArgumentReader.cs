namespace Berpiztu.Wslc.Compose;

/// <summary>
/// Reads a command line as Compose reads it. Before the command stand the
/// options of every command, and after it its own; those of every command
/// are taken there too, which Compose does not do. Letters are read joined
/// (<c>-it</c>) and with their value stuck to them (<c>-t5</c>,
/// <c>-t=5</c>); <c>--</c> ends the options; and what follows the service of
/// a <c>run</c> or an <c>exec</c> is the container's, and is not read.
/// </summary>
internal sealed class ArgumentReader(IReadOnlyList<string> args)
{
    private readonly Dictionary<string, List<string>> _values = new(StringComparer.Ordinal);
    private readonly HashSet<string> _switches = new(StringComparer.Ordinal);
    private readonly List<string> _words = [];

    /// <summary>The switches written as false: some of Compose's are on until told otherwise.</summary>
    private readonly HashSet<string> _off = new(StringComparer.Ordinal);

    /// <summary>The command, once it has been read, and its options.</summary>
    private string _command = "";
    private ComposeOptions? _options;

    /// <summary>The argument to read next.</summary>
    private int _next;

    public Arguments Read()
    {
        while (_next < args.Count)
        {
            var arg = args[_next++];
            if (arg == "--")
            {
                TakeRest();
            }
            else if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                Name(arg);
            }
            else if (arg.Length > 1 && arg[0] == '-')
            {
                Letters(arg);
            }
            else
            {
                Word(arg);
            }
        }

        return new Arguments(_command, _values, _switches, _off, _words);
    }

    /// <summary>The command, or a word after it: a service's name, as a rule.</summary>
    private void Word(string word)
    {
        if (_command.Length > 0)
        {
            _words.Add(word);
            if (Arguments.RunsInside(_command))
            {
                TakeRest();
            }

            return;
        }

        _command = word;
        _options = ComposeOptions.Of(word);
        if (_options is null)
        {
            // Nothing is known of what follows it. That the command is not there is what has to be
            // said, not that one of its options is not.
            TakeRest();
        }
    }

    /// <summary>What is left, as it is written.</summary>
    private void TakeRest()
    {
        _words.AddRange(args.Skip(_next));
        _next = args.Count;
    }

    /// <summary><c>--name</c>, <c>--name value</c> or <c>--name=value</c>.</summary>
    private void Name(string arg)
    {
        var at = arg.IndexOf('=');
        var written = at < 0 ? arg : arg[..at];
        var name = written[2..];
        if (_options?.Has(name) != true)
        {
            // The older name of the project's folder; in run and exec it is the folder inside the container.
            name = name == "workdir" ? Arguments.DirectoryOption : name;
            if (!IsEverywhere(name))
            {
                throw Refused(written, name);
            }
        }

        Set(name, written, at < 0 ? null : arg[(at + 1)..]);
    }

    /// <summary>One letter or several together: all are switches but the last, which may take a value.</summary>
    private void Letters(string arg)
    {
        for (var index = 1; index < arg.Length; index++)
        {
            var written = $"-{arg[index]}";
            var name = _options?.Letters.GetValueOrDefault(arg[index]) ?? ComposeOptions.Everywhere.Letters.GetValueOrDefault(arg[index]) ?? "";
            if (_options?.Has(name) != true && !IsEverywhere(name))
            {
                throw Refused(written, arg[index].ToString());
            }

            var rest = arg[(index + 1)..];
            if (rest.StartsWith('='))
            {
                Set(name, written, rest[1..]);
                return;
            }

            if (ComposeOptions.TakesValue(name, _command))
            {
                Set(name, written, rest.Length > 0 ? rest : null);
                return;
            }

            Set(name, written, null);
        }
    }

    /// <summary>An option of every command. The version is asked for before one, or with none.</summary>
    private bool IsEverywhere(string name) =>
        ComposeOptions.Everywhere.Has(name) && (name != Arguments.VersionFlag || _command.Length == 0);

    private void Set(string name, string written, string? value)
    {
        if (ComposeOptions.TakesValue(name, _command))
        {
            value ??= _next < args.Count ? args[_next++] : throw new UsageException($"{written} needs a value.");
            if (!_values.TryGetValue(name, out var given))
            {
                _values[name] = given = [];
            }

            given.Add(value);
        }
        else if (IsOn(written, value))
        {
            _switches.Add(name);
            _off.Remove(name);
        }
        else
        {
            _switches.Remove(name);
            _off.Add(name);
        }
    }

    /// <summary>A switch written alone is on; one with a value, what the value says, in the words Compose takes.</summary>
    private static bool IsOn(string written, string? value) => value switch
    {
        null or "1" or "t" or "T" or "true" or "True" or "TRUE" => true,
        "0" or "f" or "F" or "false" or "False" or "FALSE" => false,
        _ => throw new UsageException($"{written} is true or false, not '{value}'."),
    };

    /// <summary>
    /// What begins as an option and is none here: it is a slip of the hand,
    /// and going on without it would do something other than what was asked.
    /// </summary>
    private UsageException Refused(string written, string option) => new(
        !ComposeOptions.IsKnown(option) ? $"Unknown option: {written}"
        : _command.Length == 0 ? $"{written} is an option of a command: it goes after it."
        : $"'{_command}' does not take {written}.");
}
