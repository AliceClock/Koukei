namespace Koukei.Data.Entities;

/// <summary>A work's explicit metadata document when there is no physical playback file to own it.</summary>
public sealed class MediaMetadataDocument
{
    public Guid ItemId { get; set; }
    public MediaItem Item { get; set; } = null!;
    public Guid FileId { get; set; }
    public MediaFile File { get; set; } = null!;
}
