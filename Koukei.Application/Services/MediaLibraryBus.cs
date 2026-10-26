using Koukei.Application.Models;
using MediaArtwork = Koukei.Application.Models.MediaArtwork;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

using DataMediaLibraryQuery = Koukei.Data.Dtos.MediaLibraryQuery;
using DataMediaLibrarySortField = Koukei.Data.Dtos.MediaLibrarySortField;
using DataMovie = Koukei.Data.Entities.Video.Movie.Movie;
using DataMusicVideo = Koukei.Data.Entities.Video.MusicVideo;
using DataSortDirection = Koukei.Data.Dtos.SortDirection;
using DataMediaItemKind = Koukei.Data.Enums.MediaItemKind;
using DataTvEpisode = Koukei.Data.Entities.Video.TV.TvEpisode;
using DataTvSeason = Koukei.Data.Entities.Video.TV.TvSeason;
using DataTvSeries = Koukei.Data.Entities.Video.TV.TvSeries;
using DataVideo = Koukei.Data.Entities.Video.Video;
using DataMovieSeries = Koukei.Data.Entities.Video.Movie.MovieSeries;

namespace Koukei.Application.Services;

internal sealed class MediaLibraryBus(
    MediaLibraryService mediaLibrary,
    UserMediaStateService userMediaState,
    MediaRelatedVideoService relatedVideos, MediaContentChangeNotifier changes) : IMediaLibraryBus
{
    private static readonly MediaLibraryCategory[] AudioCategories =
    [
        MediaLibraryCategory.Music,
        MediaLibraryCategory.AudioBook,
        MediaLibraryCategory.RadioEpisode,
        MediaLibraryCategory.AudioRecording,
        MediaLibraryCategory.OtherAudio
    ];

    private static readonly MediaLibraryCategory[] VideoCategories =
    [
        MediaLibraryCategory.Movie,
        MediaLibraryCategory.TvEpisode,
        MediaLibraryCategory.MusicVideo,
        MediaLibraryCategory.VideoRecording,
        MediaLibraryCategory.OtherVideo
    ];

    public async Task AssignPrimaryCategoriesAsync(IReadOnlyList<PrimaryCategoryAssignment> assignments,
        IReadOnlyDictionary<Guid, long> expectedRevisions, CancellationToken cancellationToken = default)
    {
        await mediaLibrary.AssignPrimaryCategoriesAsync(assignments.Select(a => new Koukei.Data.Dtos.PrimaryCategoryAssignment(a.ItemId, a.PrimaryCategory, a.ContentForm, a.ChangeContentForm, a.IncludeDescendants)).ToArray(), expectedRevisions, cancellationToken);
        changes.Publish();
    }

    public async Task<PagedResult<MediaLibraryItem>> SearchAsync(
        MediaLibraryQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var page = await mediaLibrary.SearchAsync(ToDataQuery(query), cancellationToken);
        var itemIds = page.Items.Select(item => item.Id).ToArray();
        var states = await userMediaState.GetManyAsync(itemIds, cancellationToken);
        var statesByItemId = states.ToDictionary(state => state.ItemId);
        var items = new List<MediaLibraryItem>(page.Items.Count);

        foreach (var item in page.Items)
        {
            statesByItemId.TryGetValue(item.Id, out var state);
            items.Add(MediaBusMapper.ToBusItem(item, state));
        }

        return new PagedResult<MediaLibraryItem>
        {
            NextCursor = page.NextCursor,
            Items = items,
            TotalCount = page.TotalCount,
            Skip = page.Skip,
            Take = page.Take
        };
    }

    public async Task<IReadOnlyList<MediaGenreFacet>> GetGenreFacetsAsync(
        MediaLibraryQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var facets = await mediaLibrary.GetGenreFacetsAsync(ToDataQuery(query), cancellationToken);
        return facets.Select(facet => new MediaGenreFacet
        {
            Name = facet.Name,
            Count = facet.Count
        }).ToList();
    }

    public async Task<IReadOnlyList<MediaTagFacet>> GetTagFacetsAsync(
        MediaLibraryQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var facets = await mediaLibrary.GetTagFacetsAsync(ToDataQuery(query), cancellationToken);
        return facets.Select(facet => new MediaTagFacet
        {
            Name = facet.Name,
            Count = facet.Count
        }).ToList();
    }

    public async Task<IReadOnlyList<MediaLibraryPlaybackItem>> GetPlaybackItemsAsync(
        MediaLibraryPlaybackQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var items = await mediaLibrary.GetPlaybackItemsAsync(
            new DataMediaLibraryQuery
            {
                SearchText = query.SearchText,
                MediaClass = query.Kind is MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video ? (MediaType?)(int)query.Kind : null,
                PlayableOnly = true,
                IncludeLocked = true
            },
            cancellationToken);

        var states = await userMediaState.GetManyAsync(
            items.Select(item => item.MediaItemId).ToArray(),
            cancellationToken);
        var statesByItemId = states.ToDictionary(state => state.ItemId);
        var versionStates = await userMediaState.GetManyVersionStatesAsync(
            items.Where(item => item.VersionId != null).Select(item => item.VersionId!.Value).ToArray(),
            cancellationToken);
        var statesByVersionId = versionStates.ToDictionary(state => state.VersionId);
        return items
            .Select(item =>
            {
                statesByItemId.TryGetValue(item.MediaItemId, out var state);
                statesByVersionId.TryGetValue(item.VersionId ?? Guid.Empty, out var versionState);
                return MediaBusMapper.ToPlaybackItem(item, state, versionState);
            })
            .ToList();
    }

    public async Task<MediaItemDetail?> GetDetailAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("A media item id is required.", nameof(id));
        }

        var item = await mediaLibrary.GetAsync(id, includeDetails: true, cancellationToken);
        if (item is null)
        {
            return null;
        }

        var state = await userMediaState.GetAsync(id, cancellationToken);
        var relatedStates = await userMediaState.GetManyAsync(
            item.RelatedVideos.Select(relation => relation.VideoItemId).ToArray(),
            cancellationToken);
        var relatedStatesByItemId = relatedStates.ToDictionary(value => value.ItemId);
        MediaItem? inheritedOwner = null;
        if (item.RelatedVideoOwner is { } relation)
        {
            inheritedOwner = await mediaLibrary.GetAsync(
                relation.OwnerItemId,
                includeDetails: true,
                cancellationToken);
        }
        return ToBusDetail(item, state, inheritedOwner, relatedStatesByItemId);
    }

    public async Task<IReadOnlyList<MediaLibraryItem>> GetSimilarAsync(
        Guid itemId,
        int take = 12,
        CancellationToken cancellationToken = default)
    {
        var items = await mediaLibrary.GetSimilarAsync(itemId, take, cancellationToken);
        var states = await userMediaState.GetManyAsync(items.Select(item => item.Id).ToArray(), cancellationToken);
        var byId = states.ToDictionary(state => state.ItemId);
        return items.Select(item =>
        {
            byId.TryGetValue(item.Id, out var state);
            return MediaBusMapper.ToBusItem(item, state);
        }).ToList();
    }

    public async Task<IReadOnlyList<MediaLibraryItem>> GetRecentlyOpenedAsync(
        int take = 8,
        CancellationToken cancellationToken = default)
    {
        var states = await userMediaState.GetRecentlyOpenedAsync(take, cancellationToken);
        var cards = await mediaLibrary.GetCardsAsync(states.Select(state => state.ItemId).ToArray(), cancellationToken);
        var statesById = states.ToDictionary(state => state.ItemId);
        return cards
            .Where(card => card.PrimaryFile?.Availability != Koukei.Data.Enums.MediaFileAvailability.Excluded)
            .Select(card => MediaBusMapper.ToBusItem(card, statesById[card.Id]))
            .ToList();
    }

    public async Task<IReadOnlyList<MediaCategorySummary>> GetCategorySummariesAsync(
        MediaLibraryItemKind family,
        CancellationToken cancellationToken = default)
    {
        var categories = GetCategoriesForFamily(family);
        var summaries = await mediaLibrary.GetKindSummariesAsync(
            categories
                .SelectMany(GetDataKindsForCategory)
                .Distinct()
                .ToArray(),
            cancellationToken: cancellationToken);

        return categories
            .Select(category =>
            {
                var categorySummaries = summaries
                    .Where(summary => MediaBusMapper.ToCategory(summary.Kind) == category)
                    .ToList();
                return new MediaCategorySummary
                {
                    Category = category,
                    ItemCount = categorySummaries.Sum(summary => summary.ItemCount),
                    ThumbnailPaths = categorySummaries
                        .SelectMany(summary => summary.ThumbnailPaths)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(4)
                        .ToList()
                };
            })
            .ToList();
    }

    public Task<IReadOnlyDictionary<Guid, long>> ReadReclassificationRevisionsAsync(
        IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default) =>
        mediaLibrary.ReadReclassificationRevisionsAsync(itemIds, cancellationToken);

    public async Task ReclassifyAsync(
        IReadOnlyList<MediaCategoryAssignment> assignments,
        IReadOnlyDictionary<Guid, long> expectedRevisions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignments);

        var dataAssignments = assignments.Select(assignment =>
        {
            ArgumentNullException.ThrowIfNull(assignment);
            return new Koukei.Data.Dtos.MediaLibraryKindAssignment
            {
                ItemId = assignment.ItemId,
                Kind = MediaBusMapper.ToDataKind(assignment.Category)
            };
        }).ToList();
        var ownsCommit = !mediaLibrary.HasTransaction;
        bool changed;
        try { changed = await mediaLibrary.ReclassifyAsync(dataAssignments, expectedRevisions, cancellationToken); }
        catch (DbUpdateConcurrencyException) { throw new MediaRelationConflictException(); }
        if (changed && ownsCommit) changes.Publish();
    }

    public Task SetFavoriteAsync(Guid itemId, bool isFavorite, CancellationToken cancellationToken = default)
    {
        return userMediaState.SetFavoriteAsync(itemId, isFavorite, cancellationToken);
    }

    public Task SetUserRatingAsync(Guid itemId, int? rating, CancellationToken cancellationToken = default)
    {
        return userMediaState.SetUserRatingAsync(itemId, rating, cancellationToken);
    }

    public Task RecordPlayedAsync(
        Guid itemId,
        CancellationToken cancellationToken = default)
    {
        return userMediaState.RecordPlayedAsync(
            itemId,
            cancellationToken: cancellationToken);
    }

    public Task SetPartPlaybackPositionAsync(
        Guid itemId,
        Guid versionPartId,
        TimeSpan? position,
        CancellationToken cancellationToken = default) =>
        userMediaState.SetPartPlaybackPositionAsync(itemId, versionPartId, position, cancellationToken);

    public Task RecordPartPlayedAsync(
        Guid itemId,
        Guid versionPartId,
        TimeSpan? position = null,
        CancellationToken cancellationToken = default) =>
        userMediaState.RecordPartPlayedAsync(itemId, versionPartId, position, cancellationToken: cancellationToken);

    public async Task SetRelatedVideoAsync(
        Guid videoItemId, Guid ownerItemId, Models.MediaRelatedVideoKind kind,
        IReadOnlyDictionary<Guid, long> expectedRevisions,
        int sortOrder = 0, bool allowReassign = false, CancellationToken cancellationToken = default)
    {
        var ownsCommit = !relatedVideos.HasTransaction;
        bool changed;
        try
        {
            changed = await relatedVideos.SetOwnerAsync(videoItemId, ownerItemId, (Data.Enums.MediaRelatedVideoKind)(int)kind,
                expectedRevisions, sortOrder, allowReassign, cancellationToken);
        }
        catch (DbUpdateConcurrencyException) { throw new MediaRelationConflictException(); }
        if (changed && ownsCommit) changes.Publish();
    }

    public async Task<bool> RemoveRelatedVideoAsync(Guid videoItemId,
        IReadOnlyDictionary<Guid, long> expectedRevisions, CancellationToken cancellationToken = default)
    {
        var ownsCommit = !relatedVideos.HasTransaction;
        bool removed;
        try { removed = await relatedVideos.RemoveAsync(videoItemId, expectedRevisions, cancellationToken); }
        catch (DbUpdateConcurrencyException) { throw new MediaRelationConflictException(); }
        if (removed && ownsCommit) changes.Publish();
        return removed;
    }

    private static DataMediaLibraryQuery ToDataQuery(MediaLibraryQuery query)
    {
        IReadOnlyCollection<DataMediaItemKind>? kinds;
        if (query.Category is { } category)
        {
            var categoryFamily = MediaBusMapper.GetFamily(category);
            if (categoryFamily == MediaLibraryItemKind.Unknown)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(query),
                    category,
                    "Unknown is not a searchable media category.");
            }

            if (query.Kind is { } requestedFamily && requestedFamily != categoryFamily)
            {
                throw new ArgumentException(
                    $"Category '{category}' does not belong to the '{requestedFamily}' media family.",
                    nameof(query));
            }

            kinds = GetDataKindsForCategory(category);
        }
        else
        {
            kinds = query.Kind is { } family
                ? GetDataKindsForFamily(family)
                : query.PlayableOnly
                    ? GetDataKindsForFamily(MediaLibraryItemKind.Audio)
                        .Concat(GetDataKindsForFamily(MediaLibraryItemKind.Video))
                        .ToArray()
                    : null;
        }

        var tab = query.Tab is null ? null : MediaCategoryTabs.Resolve(query.PrimaryCategory
            ?? throw new ArgumentException("A library tab requires a primary category.", nameof(query)), query.Tab);
        return new DataMediaLibraryQuery
        {
            SearchText = query.SearchText,
            ContentForms = tab is { IsOther: false } ? tab.ContentForms : null,
            ExcludedContentForms = tab is { IsOther: true } ? MediaCategoryTabs.ContentForms(tab.Category) : null,
            WorksOnly = query.WorksOnly,
            Kinds = query.PrimaryCategory is not null || query.OnlyUnclassified || (query.PlayableOnly && query.Category is null) ? null : kinds,
            PrimaryCategory = query.PrimaryCategory, ContentForm = query.ContentForm, OnlyUnclassified = query.OnlyUnclassified, PlayableOnly = query.PlayableOnly,
            MediaClass = query.Category is null && (query.PrimaryCategory is not null || query.OnlyUnclassified || query.PlayableOnly) && query.Kind is MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video ? (MediaType?)(int)query.Kind.Value : null,
            LibraryId = query.LibraryId,
            RootId = query.RootId,
            OnlyManaged = query.OnlyManaged,
            TopLevelOnly = query.TopLevelOnly,
            OnlyFavorite = query.OnlyFavorite,
            GenreName = MediaBusMapper.NormalizeOptionalText(query.GenreName),
            TagName = MediaBusMapper.NormalizeOptionalText(query.TagName),
            TagNames = MediaBusMapper.NormalizeOptionalTexts(query.TagNames),
            NameInitial = NormalizeNameInitial(query.NameInitial),
            RelatedVideoScope = (Koukei.Data.Dtos.MediaRelatedVideoScope)(int)query.RelatedVideoScope,
            Availability = query.Availability switch
            {
                MediaAvailability.Unmanaged => MediaItemAvailability.Unmanaged,
                MediaAvailability.Available => MediaItemAvailability.Available,
                MediaAvailability.Missing => MediaItemAvailability.Missing,
                MediaAvailability.Excluded => MediaItemAvailability.Excluded,
                null => null,
                _ => throw new ArgumentOutOfRangeException(
                    nameof(query),
                    query.Availability,
                    "Unknown is not a searchable availability state.")
            },
            IncludeLocked = query.IncludeLocked,
            SortField = query.SortField switch
            {
                MediaLibrarySortField.Name => DataMediaLibrarySortField.Name,
                MediaLibrarySortField.SortName => DataMediaLibrarySortField.SortName,
                MediaLibrarySortField.ProductionYear => DataMediaLibrarySortField.ProductionYear,
                MediaLibrarySortField.LastModified => DataMediaLibrarySortField.LastModified,
                MediaLibrarySortField.CommunityRating => DataMediaLibrarySortField.CommunityRating,
                MediaLibrarySortField.Duration => DataMediaLibrarySortField.Duration,
                _ => DataMediaLibrarySortField.DateCreated
            },
            SortDirection = query.SortDirection == SortDirection.Ascending
                ? DataSortDirection.Ascending
                : DataSortDirection.Descending,
            Cursor = query.Cursor,
            Take = query.Take
        };
    }

    private static string? NormalizeNameInitial(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim().ToUpperInvariant();
        if (normalized == "#" || (normalized.Length == 1 && normalized[0] is >= 'A' and <= 'Z'))
        {
            return normalized;
        }

        throw new ArgumentOutOfRangeException(
            nameof(value),
            value,
            "Name initial must be # or one ASCII letter from A to Z.");
    }

    private static MediaItemDetail ToBusDetail(
        MediaItem item,
        UserMediaState? state,
        MediaItem? inheritedOwner = null,
        IReadOnlyDictionary<Guid, UserMediaState>? relatedStates = null)
    {
        var presentationItem = inheritedOwner ?? item;
        var summary = MediaBusMapper.ToBusItem(item, state);
        var premiereDate = presentationItem switch
        {
            DataMovie movie => movie.PremiereDate,
            DataTvEpisode episode when episode.PremiereDate is { } date =>
                DateOnly.FromDateTime(date.LocalDateTime),
            _ => null
        };

        return new MediaItemDetail
        {
            Id = item.Id,
            Revision = item.Revision,
            PlaybackPartId = item.GetPlaybackPart()?.Id,
            DetailKind = item switch
            {
                DataMovie => MediaDetailKind.Movie,
                DataMovieSeries => MediaDetailKind.MovieSeries,
                DataTvEpisode => MediaDetailKind.TvEpisode,
                DataTvSeason => MediaDetailKind.TvSeason,
                DataTvSeries => MediaDetailKind.TvSeries,
                DataMusicVideo => MediaDetailKind.MusicVideo,
                DataVideo => MediaDetailKind.Video,
                _ => MediaDetailKind.Unknown
            },
            IsPrimaryCategoryUserSelected = item.PrimaryCategoryOrigin == PrimaryCategoryOrigin.User,
            PrimaryCategory = item.PrimaryCategory, ContentForm = item.ContentForm,
            Kind = summary.Kind,
            Category = summary.Category,
            Name = item.Name,
            OriginalTitle = MediaBusMapper.NormalizeOptionalText(presentationItem.OriginalTitle),
            SeriesName = item switch
            {
                DataTvEpisode televisionEpisode when televisionEpisode.Ancestry?.Kind == DataMediaItemKind.TvSeries =>
                    MediaBusMapper.NormalizeOptionalText(televisionEpisode.Ancestry.Name),
                DataTvSeason televisionSeason => MediaBusMapper.NormalizeOptionalText((televisionSeason.Membership == null ? null : televisionSeason.Membership.Parent)?.Name),
                _ => null
            },
            Overview = MediaBusMapper.NormalizeOptionalText(presentationItem.Overview),
            Tagline = MediaBusMapper.NormalizeOptionalText(presentationItem.Tagline),
            OfficialRating = MediaBusMapper.NormalizeOptionalText(presentationItem.OfficialRating),
            ProductionYear = presentationItem.ProductionYear ?? premiereDate?.Year,
            PremiereDate = premiereDate,
            IndexNumber = item.IndexNumber,
            ParentIndexNumber = item.ParentIndexNumber,
            Path = summary.Path,
            PreferredFileId = item.GetDefaultFileId(),
            Files = MediaBusMapper.ToBusFiles(item),
            ContainerFormat = summary.ContainerFormat,
            FileSize = summary.FileSize,
            Duration = summary.Duration,
            Width = summary.Width,
            Height = summary.Height,
            CollectionId = summary.CollectionId,
            SeasonId = summary.SeasonId,
            LibraryId = summary.LibraryId,
            LibraryIds = summary.LibraryIds,
            RootId = summary.RootId,
            Availability = summary.Availability,
            GenreNames = presentationItem.Genres
                .Select(link => link.Genre.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .Order(StringComparer.CurrentCultureIgnoreCase)
                .ToList(),
            TagNames = presentationItem.Tags
                .Select(link => link.Tag.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .Order(StringComparer.CurrentCultureIgnoreCase)
                .ToList(),
            StudioNames = presentationItem.Studios
                .OrderBy(link => link.SortOrder)
                .Select(link => link.Studio.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .ToList(),
            Studios = presentationItem.Studios
                .OrderBy(link => link.SortOrder)
                .DistinctBy(link => link.StudioId)
                .Select(link => new MediaStudioCredit { StudioId = link.StudioId, Name = link.Studio.Name })
                .ToList(),
            People = presentationItem.RelatedPeople
                .OrderBy(link => link.GroupOrder).ThenBy(link => link.SortOrder)
                .ThenBy(link => link.Person.Name)
                .Select((link, index) => new MediaCredit
                {
                    PersonId = link.PersonId,
                    Name = link.Person.Name,
                    Role = MediaCreditsBus.ToRole(link.Role),
                    RoleName = MediaBusMapper.NormalizeOptionalText(link.RoleName),
                    CreditedAs = link.CreditedAs,
                    SortOrder = index,
                    ImagePath = MediaBusMapper.FindImagePath(link.Person.Images, LinkedImageType.Primary) ??
                        MediaBusMapper.FindImagePath(link.Person.Images, LinkedImageType.Thumb)
                })
                .ToList(),
            Ratings = presentationItem.Ratings
                .OrderBy(link => link.Rating.Source)
                .Select(link => new MediaRating
                {
                    Source = link.Rating.Source,
                    Value = link.Value
                })
                .ToList(),
            ExternalIds = presentationItem.MetadataExternalIds
                .OrderByDescending(externalId => externalId.IsPrimary)
                .ThenBy(externalId => externalId.ProviderKey)
                .Select(externalId => new MediaExternalId
                {
                    ProviderKey = externalId.ProviderKey,
                    Value = externalId.ExternalId,
                    ResourceType = externalId.ResourceType,
                    CanonicalUri = externalId.CanonicalUri,
                    IsPrimary = externalId.IsPrimary
                })
                .ToList(),
            RelatedVideos = item.RelatedVideos
                .OrderBy(relation => relation.Kind)
                .ThenBy(relation => relation.SortOrder)
                .Select(relation =>
                {
                    var video = relation.VideoItem;
                    UserMediaState? relatedState = null;
                    if (relatedStates is not null)
                    {
                        relatedStates.TryGetValue(video.Id, out relatedState);
                    }
                    var preferred = MediaBusMapper.GetPrimaryMediaFile(video);
                    var duration = preferred?.MediaStreams
                        .Select(stream => stream.Duration)
                        .FirstOrDefault(value => value is > 0);
                    return new MediaRelatedVideoSummary
                    {
                        VideoItemId = video.Id,
                        Name = video.Name,
                        Kind = (Koukei.Application.Models.MediaRelatedVideoKind)(int)relation.Kind,
                        SortOrder = relation.SortOrder,
                        ThumbnailPath = MediaBusMapper.FindImagePath(video.Artwork, LinkedImageType.Primary) ??
                            MediaBusMapper.FindImagePath(video.Artwork, LinkedImageType.Thumb) ??
                            MediaBusMapper.FindImagePath(video.Images, LinkedImageType.Thumb),
                        Duration = duration is > 0 ? TimeSpan.FromSeconds(duration.Value) : null,
                        PreferredFileId = video.GetDefaultFileId(),
                        IsFavorite = relatedState?.IsFavorite == true,
                        Files = MediaBusMapper.ToBusFiles(video)
                            .Where(file => file.Role == Koukei.Application.Models.MediaFileRole.Playable)
                            .ToList()
                    };
                })
                .ToList(),
            RelatedVideoOwner = item.RelatedVideoOwner is { } relatedOwner
                ? new MediaRelatedVideoOwnerSummary
                {
                    OwnerItemId = relatedOwner.OwnerItemId,
                    Name = relatedOwner.OwnerItem.Name,
                    DetailKind = MediaBusMapper.ToDetailKind(relatedOwner.OwnerItem.Kind),
                    Kind = (Koukei.Application.Models.MediaRelatedVideoKind)(int)relatedOwner.Kind
                }
                : null,
            Artwork = presentationItem.Artwork
                .OrderBy(image => image.ImageType)
                .ThenBy(image => image.ImageIndex)
                .Select(image => new MediaArtwork
                {
                    Kind = ToArtworkKind(image.ImageType),
                    Index = image.ImageIndex,
                    Path = image.Asset.Path!
                })
                .ToList(),
            Streams = summary.Streams,
            IsFavorite = summary.IsFavorite,
            UserRating = summary.UserRating,
            PlaybackPosition = summary.PlaybackPosition,
            PlayCount = summary.PlayCount,
            DateCreated = summary.DateCreated,
            MetadataRefreshedAt = summary.MetadataRefreshedAt,
            LastModified = summary.LastModified,
            IdentificationStatus = summary.IdentificationStatus,
            MetadataStatus = summary.MetadataStatus,
            OrganizationStatus = summary.OrganizationStatus
        };
    }

    private static MediaArtworkKind ToArtworkKind(LinkedImageType imageType) => imageType switch
    {
        LinkedImageType.Primary => MediaArtworkKind.Poster,
        LinkedImageType.Backdrop => MediaArtworkKind.Backdrop,
        LinkedImageType.Logo => MediaArtworkKind.Logo,
        LinkedImageType.Banner => MediaArtworkKind.Banner,
        _ => MediaArtworkKind.Thumbnail
    };

    private static IReadOnlyList<MediaLibraryCategory> GetCategoriesForFamily(MediaLibraryItemKind family)
    {
        return family switch
        {
            MediaLibraryItemKind.Audio => AudioCategories,
            MediaLibraryItemKind.Video => VideoCategories,
            _ => throw new ArgumentOutOfRangeException(
                nameof(family),
                family,
                "Category summaries are available only for audio and video media.")
        };
    }

    private static IReadOnlyCollection<DataMediaItemKind> GetDataKindsForFamily(MediaLibraryItemKind family)
    {
        return family switch
        {
            MediaLibraryItemKind.Audio => AudioCategories.Select(MediaBusMapper.ToDataKind).ToArray(),
            MediaLibraryItemKind.Video => VideoCategories.Select(MediaBusMapper.ToDataKind).ToArray(),
            MediaLibraryItemKind.Image => [DataMediaItemKind.Image],
            _ => []
        };
    }

    private static IReadOnlyCollection<DataMediaItemKind> GetDataKindsForCategory(
        MediaLibraryCategory category) => category switch
        {
            MediaLibraryCategory.Movie => [
                DataMediaItemKind.Movie,
                DataMediaItemKind.MovieSeries
            ],
            MediaLibraryCategory.TvEpisode => [
                DataMediaItemKind.TvEpisode,
                DataMediaItemKind.TvSeries
            ],
            _ => [MediaBusMapper.ToDataKind(category)]
        };

}

