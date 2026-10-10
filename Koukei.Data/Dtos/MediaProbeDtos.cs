using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public sealed class MediaProbeRequest
{
    public Guid? ExistingAlbumId { get; init; }
    public Guid? NewAlbumDraftId { get; init; }
    public string? NewAlbumName { get; init; }

    public Guid? MediaItemId { get; init; }

    public MediaItemProbeMetadata? Media { get; init; }

    public required MediaFileProbeResult File { get; init; }

    public IReadOnlyList<MediaArtworkFileProbeResult> ArtworkFiles { get; init; } = [];
}

public sealed class MediaItemProbeMetadata
{
    public MediaItemKind Kind { get; init; }

    public string Name { get; init; } = string.Empty;

    public DateTimeOffset DateCreated { get; init; } = DateTimeOffset.UtcNow;

    public string? Artist { get; init; }

    public string? Album { get; init; }
}

public sealed class MediaArtworkFileProbeResult
{
    public bool IsDerived { get; init; }
    internal Koukei.Data.Services.PreparedArtworkAsset? PreparedAsset { get; set; }
    internal Koukei.Data.Services.ArtworkFileObservation? PreparedDerivedObservation { get; set; }
    public string Path { get; init; } = string.Empty;

    public LinkedImageType ImageType { get; init; } = LinkedImageType.Thumb;

    public int ImageIndex { get; init; }
}

public sealed class MediaFileProbeResult
{
    public string Path { get; init; } = string.Empty;

    public IReadOnlyList<MediaAttachmentFileProbeResult> Attachments { get; init; } = [];

    public string? Extension { get; init; }

    public string? Container { get; init; }

    public string? MimeType { get; init; }

    public long? FileSize { get; init; }

    public DateTimeOffset? FileCreatedAt { get; init; }

    public DateTimeOffset? FileModifiedAt { get; init; }

    public string? Hash { get; init; }

    public TimeSpan? Duration { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    public MediaFileAvailability Availability { get; init; } = MediaFileAvailability.Unmanaged;

    public IReadOnlyList<MediaStreamProbeResult> Streams { get; init; } = [];
}

public sealed class MediaAttachmentFileProbeResult
{
    public string Path { get; init; } = string.Empty;

    public MediaFileRole Role { get; init; } = MediaFileRole.Other;

    public long? FileSize { get; init; }

    public DateTimeOffset? FileCreatedAt { get; init; }

    public DateTimeOffset? FileModifiedAt { get; init; }

    public string? Hash { get; init; }
}

public sealed class MediaStreamProbeResult
{
    public MediaStreamType Type { get; init; }

    public int StreamIndex { get; init; }

    public TimeSpan? Duration { get; init; }

    public string? Codec { get; init; }

    public string? CodecProfile { get; init; }

    public string? Language { get; init; }

    public long? BitRate { get; init; }

    public bool IsDefault { get; init; }

    public bool IsForced { get; init; }

    public string? Title { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    public double? FrameRate { get; init; }

    public string? PixelFormat { get; init; }

    public int? Rotation { get; init; }

    public int? Channels { get; init; }

    public string? ChannelLayout { get; init; }

    public int? SampleRate { get; init; }

    public int? BitDepth { get; init; }
}
