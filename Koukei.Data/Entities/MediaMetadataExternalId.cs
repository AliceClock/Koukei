namespace Koukei.Data.Entities;

public sealed class MediaMetadataExternalId
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ItemId { get; set; }

    public MediaItem Item { get; set; } = null!;

    public string ProviderKey { get; set; } = string.Empty;

    /// <summary>Null means unqualified legacy/local identity; never infer it from a name or local media kind.</summary>
    public string? ResourceType { get; set; }

    public string ExternalId { get; set; } = string.Empty;

    public string? CanonicalUri { get; set; }

    public bool IsPrimary { get; set; }

    public DateTimeOffset DateVerified { get; set; } = DateTimeOffset.UtcNow;
}
