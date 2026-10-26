namespace Koukei.Data.Enums;

/// <summary>Content identity, independent of playback medium and storage.</summary>
public static class PrimaryMediaCategories
{
    public const string FilmTv = "film_tv";
    public const string Sports = "sports";
    public const string Performances = "performances";
    public const string Music = "music";
    public const string RadioPodcasts = "radio_podcasts";
    public const string VoiceSound = "voice_sound";
    public const string Learning = "learning";
    public const string General = "general";
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(new[]
        { FilmTv, Sports, Performances, Music, RadioPodcasts, VoiceSound, Learning, General });
    public static void Validate(string? value)
    {
        if (value is not null && !All.Contains(value)) throw new ArgumentException("Unknown primary category.", nameof(value));
    }
}

public enum PrimaryCategoryOrigin { User = 0, Metadata = 1 }

public static class MediaContentForms
{
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(new[]
    {
        "movie", "episode", "program", "sports_event", "sports_highlights", "stage_performance",
        "music_track", "music_video", "music_performance", "podcast_episode", "radio_episode",
        "audiobook", "audio_drama", "voice_work", "reading", "soundscape",
        // Library tabs added with the learning category. "stage_performance" and "reading" stay valid
        // for existing data; no tab lists them, so they show under a category's "other" tab.
        "theatre", "dance", "gala", "course", "lecture", "tutorial", "vlog", "review", "gameplay", "personal_record"
    });
    public static void Validate(string? value)
    {
        if (value is not null && !All.Contains(value)) throw new ArgumentException("Unknown content form.", nameof(value));
    }
}
