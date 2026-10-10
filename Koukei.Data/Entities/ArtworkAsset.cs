namespace Koukei.Data.Entities;

/// <summary>Immutable physical image facts. RelativePath is relative to the database's persistent Assets directory.</summary>
public sealed class ArtworkAsset
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ContentHash { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public string? Path { get; internal set; }
    public string ContentType { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? UnreferencedSince { get; set; }
}
