using System.Globalization;
using System.Text.RegularExpressions;

namespace Koukei.Application.Playback;

public static partial class LocalMediaFiles
{
    public static string[] InFolder(string folder, Func<string, bool> supported) =>
        Directory.EnumerateFiles(folder).Where(supported)
            .OrderBy(path => Path.GetFileName(path), StringComparer.Create(CultureInfo.CurrentCulture,
                CompareOptions.NumericOrdering | CompareOptions.IgnoreCase)).ToArray();

    // Prefer explicit episode markers even when the title or season contains an earlier number.
    [GeneratedRegex(@"^(.*?(?:S\d{1,2}E|(?<![a-z])EP?|(?-i:EP)|第(?!\d{1,3}\s*[季部卷])))(\d{1,3})(?:\D.*|)$", RegexOptions.IgnoreCase)]
    private static partial Regex EpisodePattern();

    [GeneratedRegex(@"^(.*?(?:[ ._\-\[]|^))(\d{1,3})(\D.*|)$")]
    private static partial Regex NumberPattern();

    private static (string Series, int Number)? ParseEpisode(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var match = EpisodePattern().Match(name);
        var suffix = "";
        if (!match.Success)
        {
            // A bare number is ambiguous. Require everything else in the filename to match.
            match = NumberPattern().Match(name);
            if (!match.Success) return null;
            suffix = match.Groups[3].Value;
        }
        if (!int.TryParse(match.Groups[2].Value, out var number)) return null;
        return (match.Groups[1].Value + "{episode}" + suffix, number);
    }

    internal static string? SeriesKey(string path)
    {
        if (ParseEpisode(path) is not { } episode || Path.GetDirectoryName(path) is not { Length: > 0 } directory) return null;
        return Path.Combine(directory, episode.Series);
    }

    public static bool LaterEpisode(string path, string candidate)
    {
        return ParseEpisode(path) is { } first && ParseEpisode(candidate) is { } next &&
            next.Number > first.Number && first.Series.Equals(next.Series, StringComparison.OrdinalIgnoreCase);
    }
}
