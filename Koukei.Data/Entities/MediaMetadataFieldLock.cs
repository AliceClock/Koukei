using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public sealed class MediaMetadataFieldLock
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ItemId { get; set; }

    public MediaItem Item { get; set; } = null!;

    public MetadataField Field { get; set; }

    public DateTimeOffset DateLocked { get; set; } = DateTimeOffset.UtcNow;
}
