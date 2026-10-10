namespace Koukei.Data.Entities;

/// <summary>A relocatable filesystem location, independent of media-library membership.</summary>
public sealed class StorageRoot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public long Revision { get; set; } = 1;
    public string Path { get; set; } = string.Empty;
    public string NormalizedPath { get; set; } = string.Empty;
    public DateTimeOffset DateCreated { get; set; } = DateTimeOffset.UtcNow;
    public ICollection<MediaFile> Files { get; set; } = [];
}
