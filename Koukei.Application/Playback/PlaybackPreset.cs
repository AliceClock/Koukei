using System.Text.Json;

namespace Koukei.Application.Playback;

// Portable playback preferences. Do not move device identifiers, per-user privacy
// choices, window state or the live volume/speed between machines.
internal sealed record PlaybackPreset(string Format, PlayerOptions Options)
{
    private const string Version = "Koukei.Playback/1";
    internal const int MaximumBytes = 256 * 1024;

    internal static byte[] Export(PlayerOptions source) =>
        JsonSerializer.SerializeToUtf8Bytes(new PlaybackPreset(Version, Copy(source, new())));

    internal static PlaybackPreset Read(byte[] bytes)
    {
        if (bytes.Length > MaximumBytes) throw new InvalidDataException();
        var preset = JsonSerializer.Deserialize<PlaybackPreset>(bytes);
        if (preset is not { Format: Version, Options: { } o } ||
            o.SeekSeconds is not (0 or 5 or 10 or 15 or 30 or 60) || o.Aspect is < 0 or > 4 ||
            o.AudioLanguage is not { Length: <= 32 } || o.SubtitleLanguage is not { Length: <= 32 } ||
            o.SubtitleMode is < 0 or > 2 || o.SubtitleAppearance is null || o.SubtitleSize is < 1 or > 200 ||
            o.SubtitlePosition is < 0 or > 100 || o.SubtitleBackground is < 0 or > 100 || o.SubtitleOutline is < 0 or > 20 ||
            o.LyricSize is not (0 or 18 or 20 or 22 or 24 or 28 or 32) || o.LyricAlignment is < 0 or > 2 ||
            o.ReplayGain is < 0 or > 2 || o.Bass is < -12 or > 12 || o.Mid is < -12 or > 12 || o.Treble is < -12 or > 12)
            throw new InvalidDataException();
        return preset;
    }

    internal PlayerOptions Apply(PlayerOptions current) => Copy(Options, current);

    private static PlayerOptions Copy(PlayerOptions source, PlayerOptions target) => target with
    {
        ResumeAudio = source.ResumeAudio,
        ResumeVideo = source.ResumeVideo,
        RememberVolume = source.RememberVolume,
        RememberSpeed = source.RememberSpeed,
        SeekSeconds = source.SeekSeconds,
        MiniOnBack = source.MiniOnBack,
        NextEpisode = source.NextEpisode,
        VideoColor = source.VideoColor with { Displays = target.VideoColor.Displays },
        Aspect = source.Aspect,
        VideoBehavior = source.VideoBehavior,
        VideoInteraction = source.VideoInteraction,
        Rendering = source.Rendering,
        TrackSelection = source.TrackSelection,
        AudioLanguage = source.AudioLanguage,
        SubtitleLanguage = source.SubtitleLanguage,
        SubtitleMode = source.SubtitleMode,
        AutoSubtitles = source.AutoSubtitles,
        SubtitleAppearance = source.SubtitleAppearance,
        SubtitleSize = source.SubtitleSize,
        SubtitleOutline = source.SubtitleOutline,
        SubtitlePosition = source.SubtitlePosition,
        SubtitleBackground = source.SubtitleBackground,
        LyricSize = source.LyricSize,
        LyricAlignment = source.LyricAlignment,
        ShowTranslation = source.ShowTranslation,
        ShowRomanization = source.ShowRomanization,
        HighlightLyricWords = source.HighlightLyricWords,
        SmoothLyricScrolling = source.SmoothLyricScrolling,
        LyricCountdown = source.LyricCountdown,
        LyricFollowPosition = source.LyricFollowPosition,
        LyricSpacing = source.LyricSpacing,
        LyricWeight = source.LyricWeight,
        LyricOpacity = source.LyricOpacity,
        Gapless = source.Gapless,
        ReplayGain = source.ReplayGain,
        Bass = source.Bass,
        Mid = source.Mid,
        Treble = source.Treble
    };
}
