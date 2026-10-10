using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public sealed class MediaMetadataFieldSource
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ItemId { get; set; }

    public MediaItem Item { get; set; } = null!;

    public MetadataField Field { get; set; }

    public MetadataSourceKind SourceKind { get; set; }

    public string? ProviderKey { get; set; }

    public string? ExternalId { get; set; }

    public string? PayloadHash { get; set; }

    public DateTimeOffset DateApplied { get; set; } = DateTimeOffset.UtcNow;
}
