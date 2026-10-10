using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

/// <summary>
/// A physical file known to Koukei. The record may exist before it is associated with media.
/// </summary>
public sealed class MediaFile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public long ContentRevision { get; set; } = 1;

    public FileDiscoveryState? Discovery { get; set; }

    public ICollection<FileAttachment> AttachmentLinks { get; set; } = [];
    public ICollection<FileAttachment> AttachedToFiles { get; set; } = [];

    public ICollection<VersionPart> VersionParts { get; set; } = [];

    public ICollection<MediaMetadataDocument> MetadataDocuments { get; set; } = [];

    public Guid StorageRootId { get; set; }
    public StorageRoot StorageRoot { get; set; } = null!;
    public string RelativePath { get; set; } = string.Empty;
    public string NormalizedRelativePath { get; set; } = string.Empty;

    internal string? PendingPath { get; private set; }
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public string Path
    {
        get => PendingPath ?? (StorageRoot is null ? string.Empty : System.IO.Path.Combine(StorageRoot.Path, RelativePath));
        set => PendingPath = System.IO.Path.GetFullPath(value.Trim());
    }

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public string NormalizedPath => PathNormalizer.Normalize(Path);

    internal void SetLocation(StorageRoot root, string relativePath)
    {
        StorageRoot = root; StorageRootId = root.Id;
        RelativePath = relativePath;
        NormalizedRelativePath = OperatingSystem.IsWindows() ? relativePath.ToUpperInvariant() : relativePath;
        PendingPath = null;
    }

    public string FileName { get; set; } = string.Empty;

    public string? Extension { get; set; }

    public string? MimeType { get; set; }

    public string? Container { get; set; }

    public long? FileSize { get; set; }

    public DateTimeOffset? FileCreatedAt { get; set; }

    public DateTimeOffset? FileModifiedAt { get; set; }

    public DateTimeOffset DateDiscovered { get; set; } = DateTimeOffset.UtcNow;

    public MediaFileProbeStatus ProbeStatus { get; set; } = MediaFileProbeStatus.Unknown;

    public DateTimeOffset? LastProbeAt { get; set; }

    public string? ProbeError { get; set; }

    public string? ProbeErrorCode { get; set; }

    public string? ProbeEvidenceJson { get; set; }

    public string? Hash { get; set; }

    public SourceType SourceType { get; set; } = SourceType.FileSystem;

    public string? FileIdentity { get; set; }

    public MediaFileAvailability Availability { get; set; } = MediaFileAvailability.Unmanaged;

    public DateTimeOffset? MissingSince { get; set; }

    public MediaFileMetadataSnapshot? MetadataSnapshot { get; set; }

    public ICollection<MediaStreamInfo> MediaStreams { get; set; } = [];

    public ICollection<ImageInfo> ImageInfo { get; set; } = [];

    public ICollection<DocumentInfo> DocumentInfo { get; set; } = [];

    public ICollection<LinkedImage> LinkedImages { get; set; } = [];

    public UserMediaFileState? UserState { get; set; }
}
