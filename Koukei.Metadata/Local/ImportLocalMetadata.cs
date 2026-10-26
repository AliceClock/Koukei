using System.Globalization;
using System.Text.RegularExpressions;

namespace Koukei.Metadata.Local;

public sealed record ImportLocalValue(string Value, string Source);
public sealed record ImportLocalIssue(string Path, string Detail);

/// <summary>Offline evidence, including separate parent records for category changes.</summary>
public sealed class ImportLocalMetadata
{
    public string? PrimaryCategory { get; set; }
    public string? ContentForm { get; set; }
    public Dictionary<string, ImportLocalValue> Item { get; set; } = new();
    public Dictionary<string, Dictionary<string, ImportLocalValue>> Parents { get; set; } = new();
    public List<ImportLocalIssue> Issues { get; set; } = [];
    public string AlbumDirectory { get; set; } = string.Empty;

    public Dictionary<string, ImportLocalValue> ForCategory(string category)
    {
        var fields = new Dictionary<string, ImportLocalValue>(Item);
        void Parent(string kind)
        {
            if (!Parents.TryGetValue(kind, out var values)) return;
            foreach (var pair in values)
                if (pair.Key != "Artist") fields.TryAdd(pair.Key, pair.Value);
        }
        if (category == "Movie" && Parents.TryGetValue("movie", out var movie))
            foreach (var pair in movie)
                if (!fields.TryGetValue(pair.Key, out var item) || item.Source == "embedded") fields[pair.Key] = pair.Value;
        if (category == "Music") Parent("album");
        if (category == "TvEpisode") { Parent("season"); Parent("tvshow"); }
        if (category == "AudioBook") Parent("series");
        if (category == "RadioEpisode") Parent("podcast");
        return fields;
    }
}

public static class ImportLocalMetadataReader
{
    private static readonly Dictionary<string, string[]> Aliases = new()
    {
        ["Title"] = ["title"], ["Artist"] = ["artist", "author", "performer"],
        ["Album"] = ["album"], ["AlbumArtist"] = ["albumartist", "album_artist", "album artist", "aart"],
        ["ProductionYear"] = ["year", "date", "release_date", "releasedate", "originaldate"],
        ["Track"] = ["track", "tracknumber", "track_number"],
        ["Disc"] = ["disc", "discnumber", "disc_number", "disk", "disknumber"],
        ["CollectionName"] = ["showtitle", "show", "tvshow", "series", "seriesname", "podcast", "set"],
        ["SeasonName"] = ["seasonname", "season_name"],
        ["Season"] = ["season", "season_number", "seasonnumber"],
        ["Episode"] = ["episode", "episode_id", "episode_sort", "episodenumber"],
        ["Volume"] = ["volume", "volumenumber", "part_number"],
        ["EpisodeNumberText"] = ["episodenumbertext"],
        ["EpisodeType"] = ["episodetype"],
        ["AirsBeforeSeasonNumber"] = ["airsbefore_season"],
        ["AirsBeforeEpisodeNumber"] = ["airsbefore_episode"],
        ["AirsAfterSeasonNumber"] = ["airsafter_season"],
        ["AirsAfterEpisodeNumber"] = ["airsafter_episode"]
    };

    public static async Task<ImportLocalMetadata> ReadAsync(string path, IReadOnlyDictionary<string, string> tags,
        CancellationToken token = default)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var albumDirectory = Regex.IsMatch(Path.GetFileName(directory), @"^(?:cd|disc|disk)[ ._-]*\d+$", RegexOptions.IgnoreCase)
            ? Path.GetDirectoryName(directory) ?? directory : directory;
        var result = new ImportLocalMetadata { AlbumDirectory = albumDirectory };
        var reader = new NfoMetadataProvider();
        async Task<Dictionary<string, ImportLocalValue>?> Read(string nfo, string? parent = null)
        {
            if (!File.Exists(nfo)) return null;
            try
            {
                var root = await reader.ReadRootAsync(nfo, token).ConfigureAwait(false);
                var rootName = root.Name.LocalName.ToLowerInvariant();
                if (parent is not null && rootName != parent &&
                    !(parent == "series" && rootName is "audiobookseries" or "media") &&
                    !(parent == "podcast" && rootName is "radio" or "media")) return null;
                var values = root.Elements().GroupBy(e => e.Name.LocalName, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g =>
                    {
                        var texts = g.Select(e => e.HasElements ? e.Elements().FirstOrDefault(child => child.Name.LocalName.Equals("name", StringComparison.OrdinalIgnoreCase))?.Value : e.Value)
                            .Where(v => !string.IsNullOrWhiteSpace(v)).Distinct().ToArray();
                        return NormalizeKey(g.Key) is "artist" or "albumartist" or "author" ? string.Join("; ", texts) : texts.FirstOrDefault() ?? "";
                    },
                        StringComparer.OrdinalIgnoreCase);
                if (parent is null)
                {
                    (result.PrimaryCategory, result.ContentForm) = rootName switch
                    {
                        "movie" => ("film_tv", "movie"), "episodedetails" => ("film_tv", "episode"),
                        "musicvideo" => ("music", "music_video"), "song" => ("music", "music_track"),
                        "audiobook" => ("voice_sound", "audiobook"), "podcastepisode" => ("radio_podcasts", "podcast_episode"),
                        _ => (result.PrimaryCategory, result.ContentForm)
                    };
                }
                var fields = Parse(values, nfo);
                // Structure NFO files are never item metadata, even when the file happens to share their name.
                if (parent is null && (rootName is "album" or "tvshow" or "season" or "series" or "audiobookseries" or "podcast" or "radio" ||
                    rootName == "media" && Path.GetFileNameWithoutExtension(nfo).ToLowerInvariant() is "series" or "podcast")) return null;
                if (parent is "album" or "tvshow" or "season" or "series" or "podcast")
                {
                    if (fields.Remove("Title", out var title)) fields[parent == "album" ? "Album" : parent == "season" ? "SeasonName" : "CollectionName"] = title;
                    if (parent == "album" && fields.Remove("Artist", out var artist)) fields.TryAdd("AlbumArtist", artist);
                    fields.Remove("Track"); fields.Remove("Disc"); fields.Remove("Episode"); fields.Remove("Volume");
                }
                return fields;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            { result.Issues.Add(new(nfo, ex.Message)); return null; }
        }
        result.Item = await Read(Path.ChangeExtension(path, ".nfo")) ?? new();
        foreach (var field in Parse(tags, "embedded")) result.Item.TryAdd(field.Key, field.Value);
        foreach (var kind in new[] { "movie", "album", "tvshow", "season", "series", "podcast" })
        {
            var current = directory;
            for (var level = 0; level <= (kind is "movie" ? 0 : kind == "album" ? (albumDirectory == directory ? 0 : 1) : 2); level++)
            {
                var fields = await Read(Path.Combine(current, kind + ".nfo"), kind);
                if (fields is { Count: > 0 }) { result.Parents[kind] = fields; break; }
                if (Path.GetDirectoryName(current) is not { } parent) break;
                current = parent;
            }
        }
        return result;
    }

    public static Dictionary<string, ImportLocalValue> Parse(IReadOnlyDictionary<string, string> tags, string source)
    {
        var normalized = tags.GroupBy(t => NormalizeKey(t.Key)).ToDictionary(g => g.Key, g => g.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v.Value)).Value);
        var result = new Dictionary<string, ImportLocalValue>();
        foreach (var field in Aliases)
        foreach (var alias in field.Value)
        {
            if (!normalized.TryGetValue(NormalizeKey(alias), out var value) || string.IsNullOrWhiteSpace(value)) continue;
            value = value.Trim();
            if (field.Key == "ProductionYear")
            {
                if (!int.TryParse(value, out var year))
                {
                    if (!Regex.IsMatch(value, @"^\d{4}-\d{2}-\d{2}(?:T.*)?$") || !DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
                    year = date.Year;
                }
                if (year is < 1 or > 9999) continue;
                value = year.ToString(CultureInfo.InvariantCulture);
            }
            if (field.Key is "Track" or "Disc" or "Season" or "Episode" or "Volume")
            {
                var parts = value.Split('/');
                if (parts.Length > 2 || !int.TryParse(parts[0], out var number) || number < (field.Key is "Season" or "Episode" ? 0 : 1) || number > 99999 ||
                    (parts.Length == 2 && (!int.TryParse(parts[1], out var total) || total < number))) continue;
                value = number.ToString(CultureInfo.InvariantCulture);
            }
            result[field.Key] = new(value, source); break;
        }
        if (!result.ContainsKey("EpisodeNumberText") && normalized.TryGetValue("episode", out var label) &&
            !string.IsNullOrWhiteSpace(label) && !int.TryParse(label, out _))
            result["EpisodeNumberText"] = new(label.Trim(), source);
        return result;
    }
    private static string NormalizeKey(string key) => key.Replace("_", "").Replace(" ", "").ToLowerInvariant();
}
