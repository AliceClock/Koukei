using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

/// <summary>Placement metadata belongs to the owner, never to shared image bytes.</summary>
public abstract class ArtworkPlacement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AssetId { get; set; }
    public ArtworkAsset Asset { get; set; } = null!;
    public LinkedImageType ImageType { get; set; }
    public int ImageIndex { get; set; }
    public string? BlurHash { get; set; }
    public MetadataImageSourceKind SourceKind { get; set; }
    public string? ProviderKey { get; set; }
    public string? RemoteUrl { get; set; }
    public string? Language { get; set; }
    public bool IsUserSelected { get; set; }
    public DateTimeOffset ModifiedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class MediaArtwork : ArtworkPlacement
{
    public Guid ItemId { get; set; }
    public MediaItem Item { get; set; } = null!;
}

public sealed class PersonArtwork : ArtworkPlacement
{
    public Guid PersonId { get; set; }
    public Person Person { get; set; } = null!;
}

public sealed class StudioArtwork : ArtworkPlacement
{
    public Guid StudioId { get; set; }
    public Studio Studio { get; set; } = null!;
}
