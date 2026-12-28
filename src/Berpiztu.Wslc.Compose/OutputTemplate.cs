using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Berpiztu.Wslc.Compose;

/// <summary>
/// The templates of <c>--format</c>, as Compose takes them: <c>{{.Name}}</c>,
/// <c>{{json .}}</c>, <c>{{if eq .State "running"}}…{{else}}…{{end}}</c>, with
/// <c>table</c> before for columns under a head. What it has of Go's
/// templates is what a list is printed with: fields, <c>if</c>, pipes and the
/// functions below; anything else is refused by its name.
/// </summary>
internal static partial class OutputTemplate
{
    /// <summary>The titles that are not their field's name in capitals.</summary>
    private static readonly Dictionary<string, string> Titles = new(StringComparer.Ordinal)
    {
        ["ID"] = "CONTAINER ID", ["CPUPerc"] = "CPU %", ["MemPerc"] = "MEM %", ["MemUsage"] = "MEM USAGE / LIMIT", ["NetIO"] = "NET I/O", ["BlockIO"] = "BLOCK I/O",
        ["RunningFor"] = "CREATED", ["CreatedAt"] = "CREATED AT", ["ExitCode"] = "EXIT CODE",
    };

    public static bool Is(string format) => format.Contains("{{", StringComparison.Ordinal);

    /// <summary>Prints the rows by the template: a line each, or a table when it begins with <c>table</c>.</summary>
    public static void Write(string format, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
    {
        // As typed in a terminal: \t and \n are a tab and a new line.
        var text = format.Replace("\\t", "\t", StringComparison.Ordinal).Replace("\\n", "\n", StringComparison.Ordinal);
        if (!text.StartsWith("table ", StringComparison.Ordinal))
        {
            foreach (var row in rows)
            {
                Terminal.Line(Render(text, row));
            }

            return;
        }

        var columns = text["table ".Length..].Trim(' ').Split('\t');
        Table.Write([.. columns.Select(Title)], [.. rows.Select(row => columns.Select(column => Render(column, row)).ToArray())]);
    }

    /// <summary>A column's title: its fields', with what is written between them.</summary>
    private static string Title(string column) =>
        Piece().Replace(column, piece => FieldName().Match(piece.Groups["code"].Value) is { Success: true } field
            ? Titles.GetValueOrDefault(field.Groups["name"].Value) ?? field.Groups["name"].Value.ToUpperInvariant()
            : "").Trim();

    internal static string Render(string template, IReadOnlyDictionary<string, object?> row)
    {
        var output = new StringBuilder();
        // Of each if that is open: whether what surrounds it is printed, whether a branch of it was taken, and whether this one is.
        var open = new Stack<(bool Around, bool Taken, bool On)>();
        var at = 0;
        bool Printing() => open.Count == 0 || (open.Peek().Around && open.Peek().On);
        void Written(string text)
        {
            if (Printing())
            {
                output.Append(text);
            }
        }

        foreach (Match piece in Piece().Matches(template))
        {
            var before = template[at..piece.Index];
            Written(piece.Groups["left"].Success ? before.TrimEnd() : before);
            at = piece.Index + piece.Length;
            if (piece.Groups["right"].Success)
            {
                while (at < template.Length && char.IsWhiteSpace(template[at]))
                {
                    at++;
                }
            }

            var code = piece.Groups["code"].Value.Trim();
            if (code.StartsWith("if ", StringComparison.Ordinal))
            {
                var on = Printing() && Holds(Value(code[3..], row));
                open.Push((Printing(), on, on));
            }
            else if (code == "else" || code.StartsWith("else if ", StringComparison.Ordinal))
            {
                var (around, taken, _) = open.Count > 0 ? open.Pop() : throw Wrong(code, "there is no if before it");
                var on = around && !taken && (code == "else" || Holds(Value(code["else if ".Length..], row)));
                open.Push((around, taken || on, on));
            }
            else if (code == "end")
            {
                _ = open.Count > 0 ? open.Pop() : throw Wrong(code, "there is no if before it");
            }
            else if (!code.StartsWith("/*", StringComparison.Ordinal) && Printing())
            {
                output.Append(Text(Value(code, row)));
            }
        }

        Written(template[at..]);
        return open.Count == 0 ? output.ToString() : throw Wrong("if", "it has no end");
    }

    /// <summary>What a piece says: a function with its arguments, or one of them alone, each pipe giving what came before it to the next as its last.</summary>
    private static object? Value(string code, IReadOnlyDictionary<string, object?> row)
    {
        object? value = null;
        var first = true;
        foreach (var part in Split(code, '|'))
        {
            var words = Split(part, ' ');
            var arguments = words.Skip(1).Select(word => Argument(word, row)).ToList();
            if (!first)
            {
                arguments.Add(value);
            }

            value = words.Count == 0 ? throw Wrong(code, "it is empty") : first && words.Count == 1 ? Argument(words[0], row) : Call(words[0], arguments);
            first = false;
        }

        return value;
    }

    /// <summary>Divided where the separator is in no quotes and no parentheses.</summary>
    private static List<string> Split(string code, char separator)
    {
        var (parts, part, quoted, depth) = (new List<string>(), new StringBuilder(), false, 0);
        foreach (var character in code)
        {
            quoted ^= character == '"';
            depth += quoted ? 0 : character == '(' ? 1 : character == ')' ? -1 : 0;
            if (character == separator && !quoted && depth == 0)
            {
                parts.Add(part.ToString().Trim());
                part.Clear();
            }
            else
            {
                part.Append(character);
            }
        }

        parts.Add(part.ToString().Trim());
        return [.. parts.Where(one => one.Length > 0)];
    }

    private static object? Argument(string word, IReadOnlyDictionary<string, object?> row) => word switch
    {
        "." => row,
        "true" => true,
        "false" => false,
        ['"', .. var text, '"'] => text,
        ['(', .. var inside, ')'] => Value(inside, row),
        ['.', .. var name] => row.TryGetValue(name, out var value) ? value : throw Wrong(word, $"there is no such field. The fields: {string.Join(", ", row.Keys)}"),
        _ when long.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) => number,
        _ => throw Wrong(word, "it is not known"),
    };

    private static object? Call(string function, List<object?> given)
    {
        object? At(int index) => index < given.Count ? given[index] : throw Wrong(function, "it lacks an argument");
        return function switch
        {
            "json" => JsonSerializer.Serialize(At(0)),
            "lower" => Text(At(0)).ToLowerInvariant(),
            "upper" => Text(At(0)).ToUpperInvariant(),
            "len" => (long)Text(At(0)).Length,
            "print" => string.Concat(given.Select(Text)),
            "println" => string.Join(' ', given.Select(Text)) + "\n",
            "join" => Text(At(0)),
            "truncate" => Text(At(0)) is var text && At(1) is long most && text.Length > most ? text[..(int)most] : Text(At(0)),
            "not" => !Holds(At(0)),
            "and" => given.FirstOrDefault(value => !Holds(value)) ?? given[^1],
            "or" => given.FirstOrDefault(Holds) ?? given[^1],
            "eq" => given.Skip(1).Any(value => Text(value) == Text(At(0))),
            "ne" => Text(At(0)) != Text(At(1)),
            _ => throw Wrong(function, "it is not known"),
        };
    }

    private static bool Holds(object? value) => value is not (null or false or "" or 0L or 0);

    private static string Text(object? value) => value switch
    {
        null => "",
        string text => text,
        bool on => on ? "true" : "false",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => JsonSerializer.Serialize(value),
    };

    private static UsageException Wrong(string what, string why) => new($"In --format, '{what}': {why}.");

    [GeneratedRegex(@"\{\{(?<left>-\s)?(?<code>.*?)(?<right>\s-)?\}\}", RegexOptions.Singleline)]
    private static partial Regex Piece();

    [GeneratedRegex(@"\.(?<name>\w+)")]
    private static partial Regex FieldName();
}
