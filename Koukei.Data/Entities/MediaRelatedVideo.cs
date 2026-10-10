using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

/// <summary>
/// Assigns a semantic local video to one movie or TV season. The relation owns
/// neither media item, so removing it never removes the video or its file.
/// </summary>
public sealed class MediaRelatedVideo
{
    public Guid OwnerItemId { get; set; }

    public MediaItem OwnerItem { get; set; } = null!;

    public Guid VideoItemId { get; set; }

    public MediaItem VideoItem { get; set; } = null!;

    public MediaRelatedVideoKind Kind { get; set; } = MediaRelatedVideoKind.Other;

    public int SortOrder { get; set; }
}
