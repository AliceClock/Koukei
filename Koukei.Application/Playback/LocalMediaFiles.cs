using System.Globalization;
using System.Text.RegularExpressions;

namespace Koukei.Application.Playback;

public static partial class LocalMediaFiles
{
    public static string[] InFolder(string folder, Func<string, bool> supported) =>
        Directory.EnumerateFiles(folder).Where(supported)
            .OrderBy(path => Path.GetFileName(path), StringComparer.Create(CultureInfo.CurrentCulture,
                CompareOptions.NumericOrdering | CompareOptions.IgnoreCase)).ToArray();

    [GeneratedRegex(@"^(.*?(?:S\d{1,2}E|EP?|第|[ ._\-\[]|^))(\d{1,3})(\D.*|)$", RegexOptions.IgnoreCase)]
    private static partial Regex EpisodePattern();

    public static bool LaterEpisode(string path, string candidate)
    {
        var first = EpisodePattern().Match(Path.GetFileNameWithoutExtension(path));
        var next = EpisodePattern().Match(Path.GetFileNameWithoutExtension(candidate));
        return first.Success && next.Success &&
            first.Groups[1].Value.Equals(next.Groups[1].Value, StringComparison.OrdinalIgnoreCase) &&
            first.Groups[3].Value.Equals(next.Groups[3].Value, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(first.Groups[2].Value, out var a) && int.TryParse(next.Groups[2].Value, out var b) && b > a;
    }
}
