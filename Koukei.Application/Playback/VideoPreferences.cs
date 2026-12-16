using Koukei.Video;

namespace Koukei.Application.Playback;

public sealed record VideoPreferences(int? AudioIndex = null, string? AudioPath = null,
    int? SubtitleIndex = null, string? SubtitlePath = null, bool SubtitlesOff = false,
    double AudioDelay = 0, double SubtitleDelay = 0);

public interface IVideoPreferences
{
    VideoPreferences Read(string file);
    void Save(string file, VideoPreferences preferences);
}

internal static class TrackLanguage
{
    private static string Normalize(string? lang) => lang?.Split('-', '_')[0].ToLowerInvariant() switch
    {
        "zh" or "zho" or "chi" or "cmn" or "chs" or "cht" or "hans" or "hant" => "zh",
        "en" or "eng" => "en",
        "ja" or "jpn" => "ja",
        "ko" or "kor" => "ko",
        "fr" or "fre" or "fra" => "fr",
        "de" or "ger" or "deu" => "de",
        "es" or "spa" => "es",
        _ => ""
    };

    internal static VideoTrackInfo? Find(IEnumerable<VideoTrackInfo> tracks, VideoTrackType type, string language)
    {
        if (string.IsNullOrEmpty(language)) return null;
        return tracks.FirstOrDefault(t => t.Type == type && (Normalize(t.Language) == language ||
            (string.IsNullOrWhiteSpace(t.Language) || t.Language == "und") && t.ExternalPath is { } path &&
            Path.GetFileNameWithoutExtension(path).Split('.').Skip(1).Any(tag => Normalize(tag) == language)));
    }
}
