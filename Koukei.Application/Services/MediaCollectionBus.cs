using Koukei.Application.Models;
using Koukei.Data.Enums;
using Koukei.Data.Services;

using DataCollectionItemsQuery = Koukei.Data.Dtos.MediaCollectionItemsQuery;
using DataCollectionQuery = Koukei.Data.Dtos.MediaCollectionQuery;
using DataCollectionSummary = Koukei.Data.Dtos.MediaCollectionSummary;
using DataCollectionAssignment = Koukei.Data.Dtos.MediaCollectionAssignment;
using DataLibrarySortField = Koukei.Data.Dtos.MediaLibrarySortField;
using DataSortDirection = Koukei.Data.Dtos.SortDirection;

namespace Koukei.Application.Services;

internal sealed class MediaCollectionBus(
    MediaCollectionService collections,
    UserMediaStateService userMediaState, MediaContentChangeNotifier changes) : IMediaCollectionBus
{
    public Task<IReadOnlyDictionary<Guid, long>> ReadAssignmentRevisionsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default) =>
        collections.ReadAssignmentRevisionsAsync(itemIds, cancellationToken);

    public async Task<MediaCollectionAssignmentResult> ApplyAssignmentAsync(
        MediaCollectionAssignment assignment,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        var ownsCommit = !collections.HasTransaction;
        var result = await SaveAssignmentAsync(
            new DataCollectionAssignment
            {
                ExpectedRevisions = assignment.ExpectedRevisions,
                CollectionKind = ToDataKind(assignment.CollectionKind),
                MemberKind = ToDataMemberKind(assignment.MemberKind),
                ItemIds = assignment.ItemIds,
                RemoveFromCollection = assignment.RemoveFromCollection,
                ExistingCollectionId = assignment.ExistingCollectionId,
                NewCollectionName = assignment.NewCollectionName,
                ExistingSeasonId = assignment.ExistingSeasonId,
                NewSeasonName = assignment.NewSeasonName,
                NewSeasonIndexNumber = assignment.NewSeasonIndexNumber
            },
            cancellationToken);
        // An outer transaction owns both its final commit and change notification.
        if (result.AffectedCount > 0 && ownsCommit) changes.Publish();
        return new MediaCollectionAssignmentResult
        {
            AffectedCount = result.AffectedCount,
            CollectionId = result.CollectionId,
            SeasonId = result.SeasonId
        };
    }

    private async Task<Data.Dtos.MediaCollectionAssignmentResult> SaveAssignmentAsync(DataCollectionAssignment assignment, CancellationToken token)
    {
        try { return await collections.ApplyAssignmentAsync(assignment, token); }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException) { throw new MediaRelationConflictException(); }
    }

    private static MediaItemKind ToDataMemberKind(MediaCollectionMemberKind kind) => kind switch
    {
        MediaCollectionMemberKind.Unknown => MediaItemKind.Unknown,
        MediaCollectionMemberKind.Music => MediaItemKind.Music,
        MediaCollectionMemberKind.AudioBook => MediaItemKind.AudioBook,
        MediaCollectionMemberKind.RadioEpisode => MediaItemKind.RadioEpisode,
        MediaCollectionMemberKind.Movie => MediaItemKind.Movie,
        MediaCollectionMemberKind.TvEpisode => MediaItemKind.TvEpisode,
        MediaCollectionMemberKind.TvSeason => MediaItemKind.TvSeason,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown collection member kind.")
    };

    public async Task<MediaCollectionDetail> CreateAsync(
        MediaCollectionKind kind,
        string name,
        string? overview = null,
        Guid? parentCollectionId = null,
        int? indexNumber = null,
        long? expectedParentRevision = null,
        CancellationToken cancellationToken = default)
    {
        var ownsCommit = !collections.HasTransaction;
        Koukei.Data.Dtos.MediaCollectionDetail detail;
        try { detail = await collections.CreateAsync(
            ToDataKind(kind),
            name,
            overview,
            parentCollectionId,
            indexNumber,
            expectedParentRevision,
            cancellationToken); }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException) { throw new MediaRelationConflictException(); }
        if (ownsCommit) changes.Publish();
        return ToBusDetail(detail);
    }

    public async Task<PagedResult<MediaCollectionSummary>> SearchAsync(
        MediaCollectionQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var page = await collections.SearchAsync(new DataCollectionQuery
        {
            Kind = ToDataKind(query.Kind),
            ParentCollectionId = query.ParentCollectionId,
            LibraryId = query.LibraryId,
            OnlyUnmanaged = query.OnlyUnmanaged,
            OnlyFavorite = query.OnlyFavorite,
            GenreName = NormalizeOptionalText(query.GenreName),
            TagName = NormalizeOptionalText(query.TagName),
            TagNames = MediaBusMapper.NormalizeOptionalTexts(query.TagNames),
            NameInitial = NormalizeNameInitial(query.NameInitial),
            SearchText = query.SearchText,
            SortField = query.SortField switch
            {
                MediaLibrarySortField.Name => DataLibrarySortField.Name,
                MediaLibrarySortField.SortName => DataLibrarySortField.SortName,
                MediaLibrarySortField.ProductionYear => DataLibrarySortField.ProductionYear,
                MediaLibrarySortField.LastModified => DataLibrarySortField.LastModified,
                _ => DataLibrarySortField.DateCreated
            },
            SortDirection = query.SortDirection == SortDirection.Descending
                ? DataSortDirection.Descending
                : DataSortDirection.Ascending,
            Cursor = query.Cursor,
            Take = query.Take
        }, cancellationToken);

        return new PagedResult<MediaCollectionSummary>
        {
            Items = page.Items.Select(ToBusSummary).ToList(),
            TotalCount = page.TotalCount,
            Skip = page.Skip,
            Take = page.Take,
            NextCursor = page.NextCursor
        };
    }

    public async Task<IReadOnlyList<MediaGenreFacet>> GetGenreFacetsAsync(
        MediaCollectionQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var facets = await collections.GetGenreFacetsAsync(new DataCollectionQuery
        {
            Kind = ToDataKind(query.Kind),
            ParentCollectionId = query.ParentCollectionId,
            LibraryId = query.LibraryId,
            OnlyUnmanaged = query.OnlyUnmanaged,
            OnlyFavorite = query.OnlyFavorite,
            GenreName = NormalizeOptionalText(query.GenreName),
            TagName = NormalizeOptionalText(query.TagName),
            TagNames = MediaBusMapper.NormalizeOptionalTexts(query.TagNames),
            NameInitial = NormalizeNameInitial(query.NameInitial),
            SearchText = query.SearchText,
            SortField = DataLibrarySortField.SortName,
            SortDirection = DataSortDirection.Ascending
        }, cancellationToken);
        return facets.Select(facet => new MediaGenreFacet
        {
            Name = facet.Name,
            Count = facet.Count
        }).ToList();
    }

    public async Task<IReadOnlyList<MediaTagFacet>> GetTagFacetsAsync(
        MediaCollectionQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var facets = await collections.GetTagFacetsAsync(new DataCollectionQuery
        {
            Kind = ToDataKind(query.Kind),
            ParentCollectionId = query.ParentCollectionId,
            LibraryId = query.LibraryId,
            OnlyUnmanaged = query.OnlyUnmanaged,
            OnlyFavorite = query.OnlyFavorite,
            GenreName = NormalizeOptionalText(query.GenreName),
            TagName = NormalizeOptionalText(query.TagName),
            TagNames = MediaBusMapper.NormalizeOptionalTexts(query.TagNames),
            NameInitial = NormalizeNameInitial(query.NameInitial),
            SearchText = query.SearchText,
            SortField = DataLibrarySortField.SortName,
            SortDirection = DataSortDirection.Ascending
        }, cancellationToken);
        return facets.Select(facet => new MediaTagFacet
        {
            Name = facet.Name,
            Count = facet.Count
        }).ToList();
    }

    public async Task<MediaCollectionDetail?> GetAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var detail = await collections.GetAsync(id, cancellationToken);
        if (detail is null)
        {
            return null;
        }

        return ToBusDetail(detail);
    }

    private static MediaCollectionDetail ToBusDetail(
        Koukei.Data.Dtos.MediaCollectionDetail detail)
    {
        return new MediaCollectionDetail
        {
            MaximumSeasonNumber = detail.MaximumSeasonNumber,
            Id = detail.Id,
            Revision = detail.Revision,
            Kind = ToBusKind(detail.Kind),
            Name = detail.Name,
            Overview = detail.Overview,
            Artists = detail.Artists,
            TotalDuration = detail.TotalDuration,
            ProductionYear = detail.ProductionYear,
            IsFavorite = detail.IsFavorite,
            ParentCollectionId = detail.ParentCollectionId,
            IndexNumber = detail.IndexNumber,
            ItemCount = detail.ItemCount,
            ChildCollectionCount = detail.ChildCollectionCount,
            ThumbnailPaths = detail.ThumbnailPaths,
            PosterPath = detail.PosterPath,
            BackdropPath = detail.BackdropPath,
            BannerPath = detail.BannerPath,
            GenreNames = detail.GenreNames,
            TagNames = detail.TagNames,
            DateCreated = detail.DateCreated,
            DateLastSaved = detail.DateLastSaved
        };
    }

    public async Task<PagedResult<MediaLibraryItem>> GetItemsAsync(
        MediaCollectionItemsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var page = await collections.GetItemsAsync(new DataCollectionItemsQuery
        {
            CollectionId = query.CollectionId,
            DirectMembersOnly = query.DirectMembersOnly,
            SearchText = query.SearchText,
            Cursor = query.Cursor,
            Take = query.Take
        }, cancellationToken);
        var itemIds = page.Items.Select(item => item.Id).ToArray();
        var states = await userMediaState.GetManyAsync(itemIds, cancellationToken);
        var statesByItemId = states.ToDictionary(state => state.ItemId);
        var items = page.Items.Select(item =>
        {
            statesByItemId.TryGetValue(item.Id, out var state);
            return MediaBusMapper.ToBusItem(item, state);
        }).ToList();

        return new PagedResult<MediaLibraryItem>
        {
            Items = items,
            TotalCount = page.TotalCount,
            Skip = page.Skip,
            Take = page.Take,
            NextCursor = page.NextCursor
        };
    }

    private static MediaCollectionSummary ToBusSummary(DataCollectionSummary summary)
    {
        return new MediaCollectionSummary
        {
            Id = summary.Id,
            Revision = summary.Revision,
            Kind = ToBusKind(summary.Kind),
            Name = summary.Name,
            Overview = summary.Overview,
            Artists = summary.Artists,
            TotalDuration = summary.TotalDuration,
            ParentCollectionId = summary.ParentCollectionId,
            IndexNumber = summary.IndexNumber,
            ItemCount = summary.ItemCount,
            ChildCollectionCount = summary.ChildCollectionCount,
            PlayedItemCount = summary.PlayedItemCount,
            UnplayedItemCount = summary.UnplayedItemCount,
            IsFavorite = summary.IsFavorite,
            ProductionYear = summary.ProductionYear,
            ThumbnailPaths = summary.ThumbnailPaths,
            PosterPath = summary.PosterPath,
            BackdropPath = summary.BackdropPath,
            BannerPath = summary.BannerPath,
            DateCreated = summary.DateCreated,
            DateLastSaved = summary.DateLastSaved
        };
    }

    private static string? NormalizeOptionalText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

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

    private static MediaItemKind ToDataKind(MediaCollectionKind kind)
    {
        return kind switch
        {
            MediaCollectionKind.MusicAlbum => MediaItemKind.MusicAlbum,
            MediaCollectionKind.AudioBookSeries => MediaItemKind.AudioBookSeries,
            MediaCollectionKind.Radio => MediaItemKind.Radio,
            MediaCollectionKind.MovieSeries => MediaItemKind.MovieSeries,
            MediaCollectionKind.TvSeason => MediaItemKind.TvSeason,
            MediaCollectionKind.TvSeries => MediaItemKind.TvSeries,
            _ => throw new ArgumentOutOfRangeException(
                nameof(kind),
                kind,
                "Unknown is not a persisted media collection kind.")
        };
    }

    private static MediaCollectionKind ToBusKind(MediaItemKind kind)
    {
        return kind switch
        {
            MediaItemKind.MusicAlbum => MediaCollectionKind.MusicAlbum,
            MediaItemKind.AudioBookSeries => MediaCollectionKind.AudioBookSeries,
            MediaItemKind.Radio => MediaCollectionKind.Radio,
            MediaItemKind.MovieSeries => MediaCollectionKind.MovieSeries,
            MediaItemKind.TvSeason => MediaCollectionKind.TvSeason,
            MediaItemKind.TvSeries => MediaCollectionKind.TvSeries,
            _ => throw new ArgumentOutOfRangeException(
                nameof(kind),
                kind,
                "The data item is not a supported media collection.")
        };
    }
}
