namespace Koukei.Video;

public sealed record VideoTrackInfo(
    long Id,
    VideoTrackType Type,
    string? Title,
    string? Language,
    string? Codec,
    bool IsSelected,
    int? FfIndex = null,
    string? ExternalPath = null)
{
    public bool IsSecondary { get; init; }
    internal int? SourceId { get; init; }
    internal bool IsDefault { get; init; }
    internal bool IsForced { get; init; }
    internal bool IsOriginal { get; init; }
    internal bool IsCommentary { get; init; }
    public double SubtitleDelay { get; init; }
    public int SubtitlePosition { get; init; }
    internal int SubtitleHorizontal { get; init; } = 50;
    internal CaptionBounds? CaptionBounds { get; init; }
}
