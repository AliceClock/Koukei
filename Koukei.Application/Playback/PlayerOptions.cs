using Koukei.Application.Models;

namespace Koukei.Application.Playback;

public readonly record struct TransportOptions(double Volume, bool Muted, double Speed)
{
    public static TransportOptions Default => new(100, false, 1);
    public TransportOptions ForStartup(PlayerOptions options) => new(
        options.RememberVolume ? Math.Clamp(Volume, 0, 100) : 100,
        options.RememberVolume && Muted,
        options.RememberSpeed && Speed is >= .25 and <= 4 ? Speed : 1);
}

public sealed record PlayerOptions
{
    public bool ResumeAudio { get; init; } = true;
    public bool ResumeVideo { get; init; } = true;
    public bool RememberVolume { get; init; } = true;
    public bool RememberSpeed { get; init; }
    public bool RecordHistory { get; init; } = true;
    public bool RestoreQueue { get; init; }
    public bool RememberWindow { get; init; } = true;
    public bool MinimizeOnClose { get; init; }
    public bool MiniOnBack { get; init; } = true;
    public int SeekSeconds { get; init; }
    public bool NextEpisode { get; init; }
    public bool AutoSubtitles { get; init; } = true;
    public string AudioLanguage { get; init; } = "";
    public string SubtitleLanguage { get; init; } = "";
    public int SubtitleMode { get; init; }
    public int SubtitleSize { get; init; } = 55;
    public int SubtitlePosition { get; init; } = 100;
    public int SubtitleOutline { get; init; } = 3;
    public int SubtitleBackground { get; init; }
    public int Aspect { get; init; }
    public int LyricSize { get; init; }
    public int LyricAlignment { get; init; }
    public bool Gapless { get; init; }
    public bool FixedExclusiveRate { get; init; }
    public bool ShowTranslation { get; init; } = true;
    public int ReplayGain { get; init; }
    public int Bass { get; init; }
    public int Mid { get; init; }
    public int Treble { get; init; }
    public string VideoDevice { get; init; } = "auto";
    public string Language { get; init; } = "";
    public TransportOptions Audio { get; init; } = TransportOptions.Default;
    public TransportOptions Video { get; init; } = TransportOptions.Default;
    public Koukei.Video.VideoDisplayOptions DisplayOptions() =>
        new(Aspect, SubtitleSize, SubtitlePosition, SubtitleOutline, SubtitleBackground, VideoDevice);

    public Koukei.Audio.AudioEffects AudioEffects() => new(ReplayGain, Bass, Mid, Treble);

    public bool Resume(MediaLibraryItemKind kind) => kind == MediaLibraryItemKind.Audio ? ResumeAudio : ResumeVideo;
}

public interface IPlayerOptions
{
    PlayerOptions Current { get; }
}
