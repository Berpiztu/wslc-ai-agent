using System.Globalization;
using System.Text.Json;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;

namespace WslcAgent.Server.Projects;

/// <summary>
/// The file as values, for <c>config --format</c>: its variables given their
/// values, or left as they are written, and of its services only the ones
/// taken. The numbers and the switches of the file are numbers and switches
/// here, and texts stay texts.
/// </summary>
internal static class ComposeModel
{
    /// <param name="ways">How it is put in Compose's one form; null to leave each value as it is written.</param>
    public static (string Json, string Yaml) Of(string yaml, string project, ISet<string> services, Func<string, string> resolve, ComposeCanonical.Ways? ways)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        var root = (Dictionary<string, object?>)Value(stream.Documents[0].RootNode, resolve)!;
        root["name"] = project;
        if (root.GetValueOrDefault("services") is Dictionary<string, object?> all)
        {
            root["services"] = all.Where(service => services.Contains(service.Key)).ToDictionary(service => service.Key, service => service.Value);
        }

        if (ways is not null)
        {
            ComposeCanonical.Apply(root, project, ways);
        }

        return (JsonSerializer.Serialize(root, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }),
            new SerializerBuilder().WithQuotingNecessaryStrings().DisableAliases().Build().Serialize(root));
    }

    /// <summary>The file was read before, so it is known to end: nothing in it contains itself.</summary>
    private static object? Value(YamlNode node, Func<string, string> resolve)
    {
        switch (node)
        {
            case YamlSequenceNode list:
                return list.Children.Select(child => Value(child, resolve)).ToList();
            case YamlMappingNode map:
                var values = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var pair in map.Children.Where(pair => (pair.Key as YamlScalarNode)?.Value != "<<"))
                {
                    values[(pair.Key as YamlScalarNode)?.Value ?? ""] = Value(pair.Value, resolve);
                }

                foreach (var pair in map.Children.Where(pair => (pair.Key as YamlScalarNode)?.Value == "<<"))
                {
                    foreach (var merged in pair.Value is YamlSequenceNode several ? several.Children : [pair.Value])
                    {
                        foreach (var (key, value) in Value(merged, resolve) as Dictionary<string, object?> ?? [])
                        {
                            values.TryAdd(key, value);
                        }
                    }
                }

                return values;
        }

        var scalar = (YamlScalarNode)node;
        var text = scalar.Value ?? "";
        if (scalar.Style != ScalarStyle.Plain)
        {
            return resolve(text);
        }

        return text switch
        {
            "" or "~" or "null" or "Null" or "NULL" => null,
            "true" or "True" or "TRUE" => true,
            "false" or "False" or "FALSE" => false,
            // 010 and 0x10 are texts to whoever wrote them.
            _ when long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole) && whole.ToString(CultureInfo.InvariantCulture) == text => whole,
            _ when decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var part) && part.ToString(CultureInfo.InvariantCulture) == text => part,
            _ => resolve(text),
        };
    }
}
