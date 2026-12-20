using Koukei.Video;
using System.Text.Json.Serialization;

namespace Koukei.Application.Playback;

internal sealed record VideoBookmark(string Name, double Start, double? End)
{
    internal bool InRange(double duration) => Start >= 0 && Start < duration &&
        (End == null || End > Start && End <= duration);
}

internal sealed record VideoSkip(double Intro, double Outro)
{
    internal bool Fits(double duration) => Intro >= 0 && Outro >= 0 && Intro + Outro < duration;
    internal bool Crossed(double previous, double now, double duration, double speed) =>
        Fits(duration) && Outro > 0 && previous < duration - Outro && now >= duration - Outro &&
        now - previous <= Math.Max(1, speed);
}

public sealed record VideoPreferences(int? AudioIndex = null, string? AudioPath = null,
    int? SubtitleIndex = null, string? SubtitlePath = null, bool SubtitlesOff = false,
    double AudioDelay = 0, double SubtitleDelay = 0)
{
    public int? SecondaryIndex { get; init; }
    public string? SecondaryPath { get; init; }
    public double SecondaryDelay { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PrimaryPosition { get; init => field = value is >= 0 and <= 100 ? value : null; }
    [JsonInclude]
    internal int PrimaryHorizontal { get; init => field = value is >= 0 and <= 100 ? value : 50; } = 50;
    [JsonInclude]
    internal int SecondaryHorizontal { get; init => field = value is >= 0 and <= 100 ? value : 50; } = 50;
    public int SecondaryPosition { get; init => field = value is >= 0 and <= 100 ? value : 0; }
    public TrackIdentity? SeriesAudio { get; init; }
    public TrackIdentity? SeriesSubtitle { get; init; }
    public TrackIdentity? SeriesSecondary { get; init; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal VideoBookmark[]? Bookmarks { get; init; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal VideoSkip? Skip { get; init; }
}

public interface IVideoPreferences
{
    VideoPreferences Read(string file);
    void Save(string file, VideoPreferences preferences);
}
