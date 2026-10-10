namespace Koukei.Data.Entities;

/// <summary>
/// Versioned raw metadata extracted from a file name, container, or embedded tags.
/// </summary>
public sealed class MediaFileMetadataSnapshot
{
    public Guid MediaFileId { get; set; }

    public MediaFile MediaFile { get; set; } = null!;

    public int SchemaVersion { get; set; } = 1;

    public string PayloadJson { get; set; } = "{}";

    public DateTimeOffset DateExtracted { get; set; } = DateTimeOffset.UtcNow;
}
