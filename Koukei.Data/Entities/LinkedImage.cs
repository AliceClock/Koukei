using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public class LinkedImage
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid? ItemId { get; set; }

    public MediaItem? Item { get; set; }

    public Guid? PersonId { get; set; }

    public Person? Person { get; set; }

    public Guid? StudioId { get; set; }

    public Studio? Studio { get; set; }

    public Guid? MediaFileId { get; set; }

    public MediaFile? MediaFile { get; set; }

    public LinkedImageType ImageType { get; set; }

    public int ImageIndex { get; set; }

    public DateTimeOffset? DateModified { get; set; }

    public string? BlurHash { get; set; }

    public MetadataImageSourceKind SourceKind { get; set; }

    public string? ProviderKey { get; set; }

    public string? RemoteUrl { get; set; }

    public int? Width { get; set; }

    public int? Height { get; set; }

    public string? Language { get; set; }

    public string? ContentHash { get; set; }

    public bool IsUserSelected { get; set; }
}
