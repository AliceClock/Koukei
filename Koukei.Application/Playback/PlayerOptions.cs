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

public enum VideoEndAction { KeepFrame, Home, Close }
public enum VideoClickAction { PlayPause, FullScreen, Mute, None }
public enum VideoWheelAction { Volume, Zoom, Seek, None }

public sealed record VideoBehaviorOptions
{
    public bool StartPaused { get; init; }
    public int ResumeRewind { get; init; } = 3;
    public VideoEndAction EndAction { get; init; }
    public bool PauseOnMinimize { get; init; }
    public bool ResumeOnRestore { get; init; }
    public bool PauseOnLock { get; init; } = true;
    public bool MinimizeOnDisplayLoss { get; init; } = true;
    public bool PauseOnDeviceLoss { get; init; } = true;

    internal VideoBehaviorOptions Normalize() => this with
    {
        ResumeRewind = ResumeRewind is 0 or 2 or 3 or 5 or 10 ? ResumeRewind : 3,
        EndAction = Enum.IsDefined(EndAction) ? EndAction : VideoEndAction.KeepFrame
    };
}

public sealed record VideoInteractionOptions
{
    public VideoClickAction Click { get; init; } = VideoClickAction.PlayPause;
    public VideoClickAction DoubleClick { get; init; } = VideoClickAction.FullScreen;
    public VideoClickAction MiddleClick { get; init; } = VideoClickAction.Mute;
    public VideoWheelAction Wheel { get; init; } = VideoWheelAction.Volume;
    public VideoWheelAction CtrlWheel { get; init; } = VideoWheelAction.Zoom;
    public VideoWheelAction ShiftWheel { get; init; } = VideoWheelAction.Seek;
    public int VolumeStep { get; init; } = 5;
    public int HideDelayMs { get; init; } = 2500;
    public bool HideCursor { get; init; } = true;
    public bool Preview { get; init; } = true;
    public bool PauseWhileSeeking { get; init; }

    internal VideoInteractionOptions Normalize() => this with
    {
        Click = Enum.IsDefined(Click) ? Click : VideoClickAction.PlayPause,
        DoubleClick = Enum.IsDefined(DoubleClick) ? DoubleClick : VideoClickAction.FullScreen,
        MiddleClick = Enum.IsDefined(MiddleClick) ? MiddleClick : VideoClickAction.Mute,
        Wheel = Enum.IsDefined(Wheel) ? Wheel : VideoWheelAction.Volume,
        CtrlWheel = Enum.IsDefined(CtrlWheel) ? CtrlWheel : VideoWheelAction.Zoom,
        ShiftWheel = Enum.IsDefined(ShiftWheel) ? ShiftWheel : VideoWheelAction.Seek,
        VolumeStep = VolumeStep is 1 or 2 or 5 or 10 ? VolumeStep : 5,
        HideDelayMs = HideDelayMs is 0 or 1000 or 2000 or 2500 or 3000 or 5000 ? HideDelayMs : 2500
    };
}

public sealed record DesktopLyricsOptions
{
    public bool Enabled { get; init; }
    public bool Locked { get; init; }
    public bool Topmost { get; init; } = true;
    public bool Outline { get; init; } = true;
    public int Mode { get; init => field = value is 0 or 1 or 2 ? value : 1; } = 1;
    public int FontSize { get; init => field = Math.Clamp(value, 16, 72); } = 32;
    public int Width { get; init => field = Math.Clamp(value, 400, 1600); } = 840;
    public string FontFamily
    {
        get;
        init => field = string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl)
            ? "Microsoft YaHei UI" : value.Trim();
    } = "Microsoft YaHei UI";
    public string Color
    {
        get;
        init => field = value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(char.IsAsciiHexDigit)
            ? value.ToUpperInvariant() : "#FFFFFF";
    } = "#FFFFFF";
}

public sealed record PlayerOptions
{
    public TrackSelectionOptions TrackSelection { get; init => field = value?.Normalize() ?? new(); } = new();
    public Koukei.Video.VideoRenderOptions Rendering { get; init => field = value?.Normalize() ?? new(); } = new();
    public VideoBehaviorOptions VideoBehavior { get; init => field = value?.Normalize() ?? new(); } = new();
    public VideoInteractionOptions VideoInteraction { get; init => field = value?.Normalize() ?? new(); } = new();
    public bool ResumeAudio { get; init; } = true;
    public bool ResumeVideo { get; init; } = true;
    public bool RememberVolume { get; init; } = true;
    public bool RememberSpeed { get; init; }
    public bool RecordHistory { get; init; } = true;
    public bool RestoreQueue { get; init; }
    public bool RememberWindow { get; init; } = true;
    public bool MinimizeToTray { get; init; }
    public bool HideSystemMediaDetails { get; init; }
    public bool RememberMiniPin { get; init; }
    public bool MinimizeOnClose { get; init; }
    public bool MiniOnBack { get; init; } = true;
    public int SeekSeconds { get; init; }
    public bool NextEpisode { get; init; }
    public bool AutoSubtitles { get; init; } = true;
    public string AudioLanguage { get; init; } = "";
    public string SubtitleLanguage { get; init; } = "";
    public int SubtitleMode { get; init; }
    public Koukei.Video.SubtitleAppearance SubtitleAppearance { get; init; } = new();
    public int SubtitleSize { get; init; } = 55;
    public int SubtitlePosition { get; init; } = 100;
    public int SubtitleOutline { get; init; } = 3;
    public int SubtitleBackground { get; init; }
    public int Aspect { get; init; }
    public Koukei.Video.VideoColorOptions VideoColor
    {
        get;
        init => field = value?.Normalize() ?? new();
    } = new();
    public int LyricSize { get; init; }
    public int LyricAlignment { get; init; }
    public bool ShowTranslation { get; init; } = true;
    public bool ShowRomanization { get; init; } = true;
    public bool HighlightLyricWords { get; init; } = true;
    public bool SmoothLyricScrolling { get; init; } = true;
    public bool LyricCountdown { get; init; } = true;
    public int LyricFollowPosition { get; init => field = value is 25 or 40 or 50 ? value : 40; } = 40;
    public int LyricSpacing { get; init => field = value is 0 or 4 or 8 or 12 ? value : 0; }
    public int LyricWeight { get; init => field = value is 0 or 1 or 2 ? value : 0; }
    public int LyricOpacity { get; init => field = value is 60 or 70 or 80 or 90 or 100 ? value : 60; } = 60;
    public DesktopLyricsOptions DesktopLyrics { get; init => field = value ?? new(); } = new();
    public bool Gapless { get; init; }
    public bool FixedExclusiveRate { get; init; }
    public int ReplayGain { get; init; }
    public int Bass { get; init; }
    public int Mid { get; init; }
    public int Treble { get; init; }
    public string VideoDevice { get; init; } = "auto";
    public string Language { get; init; } = "";
    public TransportOptions Audio { get; init; } = TransportOptions.Default;
    public TransportOptions Video { get; init; } = TransportOptions.Default;
    public Koukei.Video.VideoDisplayOptions DisplayOptions() =>
        new(Aspect, SubtitleSize, SubtitlePosition, SubtitleOutline, SubtitleBackground, VideoDevice)
        { Appearance = SubtitleAppearance };

    public PlayerOptions WithSubtitles(Koukei.Video.VideoDisplayOptions display) => this with
    {
        SubtitleAppearance = display.Appearance, SubtitleSize = display.Size, SubtitlePosition = display.Position,
        SubtitleOutline = display.Outline, SubtitleBackground = display.Background
    };

    public Koukei.Audio.AudioEffects AudioEffects() => new(ReplayGain, Bass, Mid, Treble);

    public bool Resume(MediaLibraryItemKind kind) => kind == MediaLibraryItemKind.Audio ? ResumeAudio : ResumeVideo;
}

public interface IPlayerOptions
{
    PlayerOptions Current { get; }
}
