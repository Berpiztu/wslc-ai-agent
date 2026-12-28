using System.Globalization;
using System.Text.RegularExpressions;

namespace Berpiztu.Wslc.Compose;

/// <summary>A moment as Compose takes one: a date (<c>2026-12-28T10:00:00Z</c>), seconds since 1970, or how long ago (<c>42m</c>, <c>1h30m</c>).</summary>
internal static partial class Moment
{
    public static DateTimeOffset Of(string text)
    {
        if (Ago().Match(text) is { Success: true } ago && text.Length > 0)
        {
            double Part(string name) => ago.Groups[name] is { Success: true, Value: var value } ? double.Parse(value, CultureInfo.InvariantCulture) : 0;
            return DateTimeOffset.UtcNow - TimeSpan.FromSeconds((Part("d") * 86400) + (Part("h") * 3600) + (Part("m") * 60) + Part("s"));
        }

        if (double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds))
        {
            return DateTimeOffset.UnixEpoch.AddSeconds(seconds);
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var moment)
            ? moment
            : throw new UsageException($"Not a moment: '{text}'. A date (2026-12-28T10:00:00Z), seconds since 1970, or how long ago (42m).");
    }

    /// <summary>As <c>wslc</c> stamps a line, which is what the agent compares it with.</summary>
    public static string Stamp(string text) =>
        text.Length == 0 ? "" : Of(text).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffff00Z", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^(?=\d)(?:(?<d>\d+(?:\.\d+)?)d)?(?:(?<h>\d+(?:\.\d+)?)h)?(?:(?<m>\d+(?:\.\d+)?)m)?(?:(?<s>\d+(?:\.\d+)?)s)?$")]
    private static partial Regex Ago();
}
