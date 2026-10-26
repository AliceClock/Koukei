using System.Globalization;
using System.Text.RegularExpressions;

namespace Koukei.Metadata.Local;

public sealed record ParsedEpisodeNumber(string SeriesName, int Season, int? Episode,
    string? NumberText, string? EpisodeType, int? AfterEpisode = null);

/// <summary>Conservative filename evidence. Provider identity is never inferred from a fractional label.</summary>
public static partial class EpisodeNumberParser
{
    [GeneratedRegex(@"(?ix)(?:^|[\s._\-\[\(])S(?<season>\d{1,3})[ ._-]*E(?<number>\d{1,4}(?:\.\d{1,3}|[a-z])?)(?=$|[\s._\-\]\)])")]
    private static partial Regex SeasonEpisode();

    [GeneratedRegex(@"(?ix)(?:^|[\s._\-\[\(])(?<type>OVA|OAD|SP|SPECIAL|RECAP)(?:[ ._-]*(?<number>\d{1,3}(?:\.\d{1,3}|[a-z])?))?(?=$|[\s._\-\]\)])")]
    private static partial Regex Special();

    [GeneratedRegex(@"(?ix)[\[\(](?<number>\d{1,3}(?:\.\d{1,3}|[a-z])?)[\]\)]")]
    private static partial Regex Bracket();

    [GeneratedRegex(@"[\s._-]+")]
    private static partial Regex Separators();

    public static ParsedEpisodeNumber? ParseFileName(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var match = SeasonEpisode().Match(name);
        var special = false;
        var season = 1;
        if (match.Success) season = int.Parse(match.Groups["season"].Value, CultureInfo.InvariantCulture);
        else
        {
            match = Special().Match(name);
            special = match.Success;
            if (special) season = 0;
            else match = Bracket().Match(name);
        }
        if (!match.Success) return null;
        var series = Separators().Replace(name[..match.Index], " ").Trim();
        if (series.Length == 0) return null;
        var token = match.Groups["number"].Value;
        if (!special && !match.Groups["season"].Success &&
            token.ToLowerInvariant() is "360p" or "480p" or "540p" or "576p" or "720p" or "1080p" or "1440p" or "2160p" or "4320p")
            return null;
        var typeToken = special ? match.Groups["type"].Value.ToLowerInvariant() : null;
        var type = typeToken switch { "sp" or "special" => "special", null => season == 0 ? "special" : null, _ => typeToken };
        int? episode = int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var integer) ? integer : null;
        var text = special ? match.Groups["type"].Value.ToUpperInvariant() + token : episode is null ? token : null;
        int? after = null;
        if (!special && episode is null)
        {
            var digits = new string(token.TakeWhile(char.IsAsciiDigit).ToArray());
            if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var anchor)) after = anchor;
        }
        return new(series, season, episode, text, type ?? (episode is null ? "special" : null), after);
    }
}
