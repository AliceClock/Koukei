using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

/// <summary>Read-only list projection. Contains no persisted entities or alternate file graphs.</summary>
public sealed class MediaLibraryCard
{
    public string? PrimaryCategory { get; init; }
    public string? ContentForm { get; init; }
    public MediaType MediaClass { get; internal set; }

    public Guid? VersionId { get; internal set; }
    public Guid? VersionPartId { get; internal set; }
    public Guid Id { get; init; }
    public long Revision { get; init; }
    public string Name { get; init; } = string.Empty;
    public MediaItemKind Kind { get; init; }
    public string? Overview { get; init; }
    public int? ProductionYear { get; init; }
    public DateTimeOffset DateCreated { get; init; }
    public DateTimeOffset? DateLastRefreshed { get; init; }
    public MediaIdentificationStatus IdentificationStatus { get; init; }
    public MediaMetadataStatus MetadataStatus { get; init; }
    public MediaOrganizationStatus OrganizationStatus { get; init; }
    public Guid? ParentId { get; init; }
    public MediaItemKind? ParentKind { get; internal set; }
    public Guid? RootAncestorId { get; internal set; }
    public MediaItemKind? RootAncestorKind { get; internal set; }
    public string? RootAncestorName { get; internal set; }
    public int? IndexNumber { get; init; }
    public int? ParentIndexNumber { get; init; }
    public string? EpisodeNumberText { get; init; }
    public string? EpisodeType { get; init; }
    public int? AirsBeforeSeasonNumber { get; init; }
    public int? AirsBeforeEpisodeNumber { get; init; }
    public int? AirsAfterSeasonNumber { get; init; }
    public int? AirsAfterEpisodeNumber { get; init; }
    public int? DiscNumber { get; init; }
    public int? TrackNumber { get; init; }
    public string? Album { get; init; }
    public DateTimeOffset? AirDate { get; init; }
    public long? PlaybackPositionTicks { get; internal set; }
    public MediaCardFile? PrimaryFile { get; internal set; }
    public IReadOnlyList<Guid> LibraryIds { get; internal set; } = [];
    public IReadOnlyList<MediaCardCredit> Credits { get; internal set; } = [];
    public IReadOnlyList<MediaCardImage> Artwork { get; internal set; } = [];
    public string? DerivedThumbnailPath { get; internal set; }
    public string? Artist => Credits.Count == 0 ? null : string.Join("; ", Credits
        .OrderBy(credit => credit.GroupOrder).ThenBy(credit => credit.SortOrder).ThenBy(credit => credit.PersonId)
        .DistinctBy(credit => credit.PersonId)
        .Select(credit => string.IsNullOrWhiteSpace(credit.CreditedAs) ? credit.Name : credit.CreditedAs));
}

public sealed record MediaCardCredit(Guid PersonId, string Name, RoleKind Role, string? CreditedAs,
    string? RoleName, int GroupOrder, int SortOrder);
public sealed record MediaCardImage(Guid Id, LinkedImageType ImageType, int ImageIndex, string Path);

public sealed class MediaCardFile
{
    public Guid Id { get; init; }
    public string StorageRootPath { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public string Path => System.IO.Path.Combine(StorageRootPath, RelativePath);
    public string? Container { get; init; }
    public long? FileSize { get; init; }
    public DateTimeOffset? LastProbeAt { get; init; }
    public DateTimeOffset? FileModifiedAt { get; init; }
    public MediaFileAvailability Availability { get; init; }
    public Guid? RootId { get; init; }
    public int? ImageWidth { get; internal set; }
    public int? ImageHeight { get; internal set; }
    public IReadOnlyList<MediaCardStream> Streams { get; internal set; } = [];
    public IReadOnlyList<MediaFileAttachment> Attachments { get; internal set; } = [];
}

public sealed class MediaCardStream
{
    public Guid FileId { get; init; }
    public MediaStreamType Type { get; init; }
    public int StreamIndex { get; init; }
    public double? DurationSeconds { get; init; }
    public string? Codec { get; init; }
    public string? Language { get; init; }
    public long? BitRate { get; init; }
    public bool IsDefault { get; init; }
    public bool IsForced { get; init; }
    public string? Title { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public double? FrameRate { get; init; }
    public string? CodecProfile { get; init; }
    public string? PixelFormat { get; init; }
    public int? Rotation { get; init; }
    public int? Channels { get; init; }
    public string? ChannelLayout { get; init; }
    public int? SampleRate { get; init; }
    public int? BitDepth { get; init; }
}
