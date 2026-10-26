using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

/// <summary>
/// A semantic media record. Physical file facts belong to <see cref="MediaFile"/>.
/// </summary>
public abstract class MediaItem
{
    protected MediaItem()
    {
        // A specialized semantic entity is already an identified work, unlike a
        // generic probed audio/video file. No extension or recording origin is used.
        (PrimaryCategory, ContentForm) = Kind switch
        {
            MediaItemKind.Movie => (PrimaryMediaCategories.FilmTv, "movie"),
            MediaItemKind.TvEpisode => (PrimaryMediaCategories.FilmTv, "episode"),
            // A work that holds other items carries the form of its members, so library tabs list it as one card.
            MediaItemKind.MovieSeries => (PrimaryMediaCategories.FilmTv, "movie"),
            MediaItemKind.TvSeries or MediaItemKind.TvSeason => (PrimaryMediaCategories.FilmTv, "episode"),
            MediaItemKind.Music => (PrimaryMediaCategories.Music, "music_track"),
            MediaItemKind.MusicAlbum => (PrimaryMediaCategories.Music, "music_track"),
            MediaItemKind.MusicVideo => (PrimaryMediaCategories.Music, "music_video"),
            MediaItemKind.AudioBook or MediaItemKind.AudioBookSeries => (PrimaryMediaCategories.VoiceSound, "audiobook"),
            MediaItemKind.RadioEpisode => (PrimaryMediaCategories.RadioPodcasts, "radio_episode"),
            MediaItemKind.Radio => (PrimaryMediaCategories.RadioPodcasts, "radio_episode"),
            _ => (null, null)
        };
        PrimaryCategoryOrigin = PrimaryCategory is null ? null : Enums.PrimaryCategoryOrigin.Metadata;
    }
    public string? PrimaryCategory { get; set; }
    public PrimaryCategoryOrigin? PrimaryCategoryOrigin { get; set; }
    public string? ContentForm { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();

    public long Revision { get; set; }

    public string? Disambiguation { get; set; }

    public MediaMembership? Membership { get; set; }

    public void SetParentId(Guid? parentId)
    {
        if (parentId is null) Membership = null;
        else if (Membership is null) Membership = new() { ChildId = Id, ParentId = parentId.Value };
        else Membership.ParentId = parentId.Value;
    }

    // Read-only database projection; card queries populate it with a page-scoped ancestor read.
    public MediaRoot? Ancestry { get; internal set; }

    public ICollection<MediaMembership> Members { get; set; } = [];

    public ICollection<MediaRelation> OutgoingRelations { get; set; } = [];

    public ICollection<MediaRelation> IncomingRelations { get; set; } = [];

    public ICollection<MediaVersion> Versions { get; set; } = [];

    public ICollection<LibraryMembership> LibraryMemberships { get; set; } = [];

    public MediaMetadataDocument? MetadataDocument { get; set; }

    public Guid? GetDefaultFileId() => Versions.SingleOrDefault(x => x.IsDefault)?.Parts
        .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).Select(x => (Guid?)x.FileId).FirstOrDefault();

    public VersionPart? GetPlaybackPart()
    {
        var version = Versions.SingleOrDefault(value => value.IsDefault);
        if (version is null) return null;
        if (version.UserState is { PlaybackPositionTicks: > 0 } state &&
            version.Parts.SingleOrDefault(part => part.Id == state.PartId) is { } resume) return resume;
        return version.Parts.OrderBy(part => part.SortOrder).ThenBy(part => part.Id).FirstOrDefault();
    }

    public long? GetPlaybackPositionTicks()
    {
        var part = GetPlaybackPart();
        var state = Versions.SingleOrDefault(version => version.IsDefault)?.UserState;
        return part is not null && state?.PartId == part.Id ? state.PlaybackPositionTicks : null;
    }

    public MediaFile? GetPrimaryFile() => GetPlaybackPart()?.File ?? Versions
        .OrderByDescending(version => version.IsDefault).ThenBy(version => version.Id)
        .SelectMany(version => version.Parts.OrderBy(part => part.SortOrder).ThenBy(part => part.Id))
        .Select(part => part.File).FirstOrDefault(file => file is not null);

    public void SetDefaultFileId(Guid? fileId)
    {
        var selected = fileId is null ? null : Versions.SingleOrDefault(x => x.Parts.Any(p => p.FileId == fileId));
        if (selected is null && fileId is { } id)
        {
            selected = MediaVersion.ForFile(id, false);
            selected.Item = this; selected.ItemId = Id;
            Versions.Add(selected);
        }
        foreach (var version in Versions) version.IsDefault = ReferenceEquals(version, selected);
    }

    public void RemoveVersionFile(Guid fileId)
    {
        foreach (var version in Versions.ToArray())
        {
            foreach (var part in version.Parts.Where(x => x.FileId == fileId).ToArray()) version.Parts.Remove(part);
            if (version.Parts.Count == 0) Versions.Remove(version);
        }
    }

    public VersionPart ConfigureFileVersion(Guid fileId, string? name, string? edition, int? partIndex, Guid? versionId = null)
    {
        if (partIndex < 0) throw new ArgumentOutOfRangeException(nameof(partIndex));
        if (versionId == Guid.Empty) throw new ArgumentException("A version identity is required.", nameof(versionId));
        MediaVersion? version;
        if (versionId is { } id)
            version = Versions.SingleOrDefault(x => x.Id == id);
        else
        {
            var candidates = Versions.Where(x => x.Parts.Any(p => p.FileId == fileId)).Take(2).ToArray();
            if (candidates.Length > 1)
                throw new InvalidOperationException("The file belongs to multiple versions. Select a version explicitly.");
            version = candidates.SingleOrDefault();
        }
        if (version is null)
        {
            version = new MediaVersion { Item = this, ItemId = Id, Id = versionId ?? Guid.NewGuid(), IsDefault = !Versions.Any(x => x.IsDefault) };
            Versions.Add(version);
        }
        version.Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        version.Edition = string.IsNullOrWhiteSpace(edition) ? null : edition.Trim();
        var part = version.Parts.SingleOrDefault(x => x.FileId == fileId);
        if (part is null)
        {
            part = new VersionPart { FileId = fileId, SortOrder = partIndex ?? (version.Parts.Count == 0 ? 0 : version.Parts.Max(x => x.SortOrder) + 1) };
            version.Parts.Add(part);
        }
        else if (partIndex.HasValue) part.SortOrder = partIndex.Value;
        return part;
    }


    public ICollection<MediaRelatedVideo> RelatedVideos { get; set; } = [];

    public MediaRelatedVideo? RelatedVideoOwner { get; set; }

    public MediaIdentificationStatus IdentificationStatus { get; set; } = MediaIdentificationStatus.Identified;

    public MediaMetadataStatus MetadataStatus { get; set; } = MediaMetadataStatus.NotStarted;

    public MediaOrganizationStatus OrganizationStatus { get; set; } = MediaOrganizationStatus.Unresolved;

    public virtual MediaItemKind Kind => MediaItemKind.Unknown;

    public virtual MediaType MediaType => MediaType.Unknown;

    public string Name { get; set; } = string.Empty;

    public string? SortName { get; set; }

    public string? OriginalTitle { get; set; }

    public string? ForcedSortName { get; set; }

    public string? Overview { get; set; }

    /// <summary>A short marketing line displayed above the overview when available.</summary>
    public string? Tagline { get; set; }

    /// <summary>The local certification/content rating, such as PG-13 or TV-MA.</summary>
    public string? OfficialRating { get; set; }

    public int? ProductionYear { get; set; }

    /// <summary>The time the semantic media record was created.</summary>
    public DateTimeOffset DateCreated { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? DateLastSaved { get; set; }

    public DateTimeOffset? DateLastRefreshed { get; set; }


    public bool IsLocked { get; set; }

    public ICollection<ItemPerson> RelatedPeople { get; set; } = [];

    public ICollection<ItemGenre> Genres { get; set; } = [];

    public ICollection<ItemTag> Tags { get; set; } = [];

    public ICollection<ItemRating> Ratings { get; set; } = [];

    public ICollection<ItemStudio> Studios { get; set; } = [];

    public ICollection<LinkedImage> Images { get; set; } = [];
    public ICollection<MediaArtwork> Artwork { get; set; } = [];

    public string? GetArtworkPath(LinkedImageType type) => Artwork
        .Where(image => image.ImageType == type).OrderByDescending(image => image.IsUserSelected)
        .ThenBy(image => image.ImageIndex).ThenBy(image => image.Id)
        .Select(image => image.Asset?.Path).FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));

    public string? GetThumbnailPath() => GetArtworkPath(LinkedImageType.Thumb) ?? GetArtworkPath(LinkedImageType.Primary) ??
        Images.Where(image => image.ImageType == LinkedImageType.Thumb).OrderBy(image => image.ImageIndex)
            .ThenBy(image => image.Id).Select(image => image.MediaFile?.Path)
            .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));

    public ICollection<MediaMetadataExternalId> MetadataExternalIds { get; set; } = [];

    public ICollection<MediaMetadataFieldLock> MetadataFieldLocks { get; set; } = [];

    public ICollection<MediaMetadataFieldSource> MetadataFieldSources { get; set; } = [];

    public ICollection<MetadataRefreshJobItem> MetadataRefreshItems { get; set; } = [];

    public int? IndexNumber { get; set; }

    public int? ParentIndexNumber { get; set; }

    public virtual bool IsFolder => false;
}
