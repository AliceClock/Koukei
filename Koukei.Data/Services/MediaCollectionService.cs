using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Audio.Radio;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed class MediaCollectionService(KoukeiDbContext context)
{
    internal bool HasTransaction => context.Database.CurrentTransaction is not null;

    private const int MaximumPageSize = 200;
    private const int MaximumThumbnailCount = 4;

    private static readonly MediaItemKind[] CollectionKinds =
    [
        MediaItemKind.MusicAlbum,
        MediaItemKind.AudioBookSeries,
        MediaItemKind.Radio,
        MediaItemKind.MovieSeries,
        MediaItemKind.TvSeries,
        MediaItemKind.TvSeason
    ];

    public async Task<IReadOnlyDictionary<Guid, long>> ReadAssignmentRevisionsAsync(
        IReadOnlyCollection<Guid> itemIds, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        return await ReadAffectedRevisionsAsync(itemIds, [], token);
    }

    private sealed record AssignmentRevision(Guid Id, long Revision);
    private async Task<Dictionary<Guid, long>> ReadAffectedRevisionsAsync(IReadOnlyCollection<Guid> sources,
        IReadOnlyCollection<Guid> targets, CancellationToken token)
    {
        var sourceJson = System.Text.Json.JsonSerializer.Serialize(sources.Distinct().Select(x => x.ToString().ToUpperInvariant()));
        var targetJson = System.Text.Json.JsonSerializer.Serialize(targets.Distinct().Select(x => x.ToString().ToUpperInvariant()));
        var rows = await context.Database.SqlQuery<AssignmentRevision>($"""
            WITH RECURSIVE sources(Id) AS (SELECT value FROM json_each({sourceJson})),
            seeds(Id) AS (
                SELECT Id FROM sources UNION SELECT value FROM json_each({targetJson})
                UNION SELECT edge.ChildId FROM MediaMembership edge JOIN sources s ON edge.ParentId = s.Id
                    JOIN MediaItems season ON season.Id = s.Id WHERE season.ItemKind = 105
            ), ancestors(Id) AS (
                SELECT Id FROM seeds UNION SELECT edge.ParentId FROM MediaMembership edge JOIN ancestors a ON edge.ChildId = a.Id
            ) SELECT item.Id, item.Revision FROM MediaItems item JOIN ancestors a ON item.Id = a.Id
            """).ToListAsync(token);
        return rows.ToDictionary(x => x.Id, x => x.Revision);
    }

    public async Task<MediaCollectionAssignmentResult> ApplyAssignmentAsync(
        MediaCollectionAssignment assignment,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        var ids = ValidateAssignmentIds(assignment.ItemIds, nameof(assignment.ItemIds));
        var memberKind = ResolveAssignmentMemberKind(assignment);
        ValidateCompositeAssignment(assignment, memberKind, ids);
        if (memberKind == MediaItemKind.Music && assignment.RemoveFromCollection)
            throw new InvalidOperationException(MusicAlbumRules.Required);

        ArgumentNullException.ThrowIfNull(assignment.ExpectedRevisions);
        var expected = assignment.ExpectedRevisions.ToDictionary(x => x.Key, x => x.Value);
        return await ExecuteTransactionAsync(async token =>
        {
            var targets = new[] { assignment.ExistingCollectionId, assignment.ExistingSeasonId }.OfType<Guid>().ToArray();
            var current = await ReadAffectedRevisionsAsync(ids, targets, token);
            if (ids.Concat(targets).Any(id => !current.ContainsKey(id)))
                throw new InvalidOperationException("An assignment media item no longer exists.");
            foreach (var pair in current)
                if (!expected.TryGetValue(pair.Key, out var revision) || revision != pair.Value)
                    throw new DbUpdateConcurrencyException("The collection membership changed after it was read.");
            Guid? collectionId = null;
            Guid? seasonId = null;
            if (!assignment.RemoveFromCollection)
            {
                collectionId = assignment.ExistingCollectionId;
                if (collectionId is null)
                {
                    var collection = CreateTopLevelCollection(
                        assignment.CollectionKind,
                        assignment.NewCollectionName!);
                    context.MediaItems.Add(collection);
                    await context.SaveChangesAsync(token);
                    collectionId = collection.Id;
                }

                seasonId = assignment.ExistingSeasonId;
                if (assignment.CollectionKind == MediaItemKind.TvSeries &&
                    !string.IsNullOrWhiteSpace(assignment.NewSeasonName))
                {
                    var series = await context.TvSeries
                        .SingleOrDefaultAsync(item => item.Id == collectionId, token)
                        ?? throw new InvalidOperationException(
                            $"TV series '{collectionId}' was not found.");
                    await EnsureUniqueSeasonIndexAsync(
                        series.Id,
                        assignment.NewSeasonIndexNumber,
                        token);
                    var season = CreateTvSeason(
                        series,
                        assignment.NewSeasonName,
                        assignment.NewSeasonIndexNumber);
                    context.TvSeasons.Add(season);
                    await context.SaveChangesAsync(token);
                    seasonId = season.Id;
                }

            }

            var affectedCount = assignment.CollectionKind switch
            {
                MediaItemKind.MusicAlbum => await AssignItemsCoreAsync(
                    ids,
                    collectionId,
                    context.MusicTracks,
                    context.MusicAlbums,
                    MediaItemKind.MusicAlbum,
                    (track, album) =>
                    {
                        track.AlbumTitle = album?.Name;
                        SetSimpleHierarchy(track, album);
                    },
                    "Music album",
                    "music",
                    token),
                MediaItemKind.AudioBookSeries => await AssignItemsCoreAsync(
                    ids,
                    collectionId,
                    context.AudioBooks,
                    context.AudioBookSeries,
                    MediaItemKind.AudioBookSeries,
                    (audioBook, series) =>
                    {
                        SetSimpleHierarchy(audioBook, series);
                    },
                    "Audio book series",
                    "audio book",
                    token),
                MediaItemKind.Radio => await AssignItemsCoreAsync(
                    ids,
                    collectionId,
                    context.RadioEpisodes,
                    context.Radios,
                    MediaItemKind.Radio,
                    (episode, radio) =>
                    {
                        SetSimpleHierarchy(episode, radio);
                    },
                    "Radio",
                    "radio episode",
                    token),
                MediaItemKind.MovieSeries => await AssignItemsCoreAsync(
                    ids,
                    collectionId,
                    context.Movies,
                    context.MovieSeries,
                    MediaItemKind.MovieSeries,
                    (movie, series) =>
                    {
                        SetSimpleHierarchy(movie, series);
                    },
                    "Movie series",
                    "movie",
                    token),
                MediaItemKind.TvSeries when memberKind == MediaItemKind.TvSeason =>
                    await AssignTvSeasonsCoreAsync(
                        ids,
                        collectionId,
                        token),
                MediaItemKind.TvSeries => await AssignTvEpisodesCoreAsync(
                    ids,
                    collectionId,
                    seasonId,
                    token),
                _ => throw new ArgumentOutOfRangeException(
                    nameof(assignment),
                    assignment.CollectionKind,
                    "The collection kind does not accept playable media assignments.")
            };

            return new MediaCollectionAssignmentResult
            {
                AffectedCount = affectedCount,
                CollectionId = collectionId,
                SeasonId = seasonId
            };
        }, cancellationToken);
    }

    public async Task<MediaCollectionDetail> CreateAsync(
        MediaItemKind kind,
        string name,
        string? overview = null,
        Guid? parentCollectionId = null,
        int? indexNumber = null,
        long? expectedParentRevision = null,
        CancellationToken cancellationToken = default)
    {
        ValidateWritableCollectionKind(kind);
        var normalizedName = NormalizeName(name);
        var normalizedOverview = NormalizeOptionalText(overview);

        if (kind == MediaItemKind.TvSeason)
        {
            if (parentCollectionId is null || parentCollectionId == Guid.Empty)
            {
                throw new ArgumentException(
                    "A TV season must belong to an existing TV series.",
                    nameof(parentCollectionId));
            }

            ValidateSeasonIndexNumber(indexNumber, nameof(indexNumber));
        }
        else
        {
            if (expectedParentRevision is not null)
                throw new ArgumentException("A root collection has no parent revision.", nameof(expectedParentRevision));
            if (parentCollectionId is not null)
            {
                throw new ArgumentException(
                    "Only a TV season can have a parent collection.",
                    nameof(parentCollectionId));
            }

            if (indexNumber is not null)
            {
                throw new ArgumentException(
                    "Only a TV season can have an index number.",
                    nameof(indexNumber));
            }
        }

        var id = await ExecuteTransactionAsync(async token =>
        {
            MediaItem collection;
            if (kind == MediaItemKind.TvSeason)
            {
                var series = await context.TvSeries
                    .SingleOrDefaultAsync(item => item.Id == parentCollectionId, token)
                    ?? throw new InvalidOperationException(
                        $"TV series '{parentCollectionId}' was not found.");
                if (expectedParentRevision is null or <= 0 || series.Revision != expectedParentRevision)
                    throw new DbUpdateConcurrencyException("The series changed after it was read.");
                await EnsureUniqueSeasonIndexAsync(series.Id, indexNumber, token);
                collection = new TvSeason
                {
                    Name = normalizedName,
                    SortName = NormalizeSortName(normalizedName),
                    Overview = normalizedOverview,
                    IndexNumber = indexNumber,
                    Membership =Koukei.Data.Entities.MediaMembership.Create(series.Id)};
            }
            else
            {
                collection = kind switch
                {
                    MediaItemKind.MusicAlbum => new MusicAlbum(),
                    MediaItemKind.AudioBookSeries => new AudioBookSeries(),
                    MediaItemKind.Radio => new Radio(),
                    MediaItemKind.MovieSeries => new MovieSeries(),
                    MediaItemKind.TvSeries => new TvSeries(),
                    _ => throw new InvalidOperationException(
                        $"Collection kind '{kind}' passed validation but cannot be created.")
                };
                collection.Name = normalizedName;
                collection.SortName = NormalizeSortName(normalizedName);
                collection.Overview = normalizedOverview;
            }

            context.MediaItems.Add(collection);
            return collection.Id;
        }, cancellationToken);

        return await GetAsync(id, cancellationToken)
            ?? throw new InvalidOperationException(
                $"Created media collection '{id}' could not be loaded.");
    }

    internal async Task<bool> DeleteStructureCoreAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Collection deletion requires a validated deletion transaction.");
        if (id == Guid.Empty)
        {
            throw new ArgumentException("A collection id is required.", nameof(id));
        }

        return await ExecuteTransactionAsync(async token =>
        {
            var collection = await context.MediaItems
                .SingleOrDefaultAsync(item => item.Id == id, token);
            if (collection is null)
            {
                return false;
            }

            if (!IsCollectionKind(collection.Kind))
            {
                throw new InvalidOperationException(
                    $"Item '{id}' is not a media collection.");
            }

            switch (collection.Kind)
            {
                case MediaItemKind.MusicAlbum:
                    if (await context.MusicTracks.AnyAsync(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == id, token))
                        throw new InvalidOperationException("Only empty music albums can be deleted.");
                    break;
                case MediaItemKind.AudioBookSeries:
                {
                    var members = await context.AudioBooks
                        .Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == id)
                        .ToListAsync(token);
                    foreach (var member in members)
                    {
                        SetSimpleHierarchy(member, null);
                    }
                    break;
                }
                case MediaItemKind.Radio:
                {
                    var members = await context.RadioEpisodes
                        .Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == id)
                        .ToListAsync(token);
                    foreach (var member in members)
                    {
                        SetSimpleHierarchy(member, null);
                    }
                    break;
                }
                case MediaItemKind.MovieSeries:
                {
                    var members = await context.Movies
                        .Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == id)
                        .ToListAsync(token);
                    foreach (var member in members)
                    {
                        SetSimpleHierarchy(member, null);
                    }
                    break;
                }
                case MediaItemKind.TvSeason:
                {
                    var episodes = await context.TvEpisodes
                        .Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == id)
                        .ToListAsync(token);
                    foreach (var episode in episodes)
                    {
                        episode.ParentIndexNumber = null;
                        episode.SetParentId((collection.Membership == null ? (Guid?)null : collection.Membership.ParentId));
                    }
                    break;
                }
                case MediaItemKind.TvSeries:
                {
                    var seasons = await context.TvSeasons
                        .Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == id)
                        .ToListAsync(token);
                    var seasonIds = seasons.Select(item => item.Id).ToArray();
                    var episodes = await context.TvEpisodes
                        .Where(item => (item.Ancestry == null ? (Guid?)null : item.Ancestry.RootId) == id ||
                            (item.Membership != null && seasonIds.Contains(item.Membership!.ParentId)))
                        .ToListAsync(token);
                    foreach (var episode in episodes)
                    {
                        episode.ParentIndexNumber = null;
                        SetSimpleHierarchy(episode, null);
                    }

                    context.TvSeasons.RemoveRange(seasons);
                    break;
                }
            }

            context.MediaItems.Remove(collection);
            return true;
        }, cancellationToken);
    }

    internal async Task<int> RemoveMembershipsCoreAsync(
        Guid collectionId,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken = default)
    {
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Membership removal requires a validated deletion transaction.");
        if (collectionId == Guid.Empty)
        {
            throw new ArgumentException("A collection id is required.", nameof(collectionId));
        }

        var ids = ValidateAssignmentIds(itemIds, nameof(itemIds));
        if (ids.Length == 0)
        {
            return 0;
        }

        return await ExecuteTransactionAsync(async token =>
        {
            var collectionKind = await context.MediaItems
                .AsNoTracking()
                .Where(item => item.Id == collectionId)
                .Select(item => (MediaItemKind?)EF.Property<MediaItemKind>(item, "ItemKind"))
                .SingleOrDefaultAsync(token);
            if (collectionKind is null || !IsCollectionKind(collectionKind.Value))
            {
                throw new KeyNotFoundException(
                    $"Media collection '{collectionId}' was not found.");
            }

            switch (collectionKind.Value)
            {
                case MediaItemKind.MusicAlbum:
                    throw new InvalidOperationException(MusicAlbumRules.Required);
                case MediaItemKind.AudioBookSeries:
                {
                    var audioBooks = await context.AudioBooks
                        .Where(item =>
                            ids.Contains(item.Id) &&
                            (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == collectionId)
                        .ToListAsync(token);
                    EnsureAllTargetsFound(
                        ids,
                        audioBooks.Select(item => item.Id),
                        "audio-book series member");
                    foreach (var audioBook in audioBooks)
                    {
                        SetSimpleHierarchy(audioBook, null);
                    }

                    return audioBooks.Count;
                }
                case MediaItemKind.Radio:
                {
                    var episodes = await context.RadioEpisodes
                        .Where(item => ids.Contains(item.Id) && (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == collectionId)
                        .ToListAsync(token);
                    EnsureAllTargetsFound(
                        ids,
                        episodes.Select(item => item.Id),
                        "radio member");
                    foreach (var episode in episodes)
                    {
                        SetSimpleHierarchy(episode, null);
                    }

                    return episodes.Count;
                }
                case MediaItemKind.MovieSeries:
                {
                    var movies = await context.Movies
                        .Where(item => ids.Contains(item.Id) && (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == collectionId)
                        .ToListAsync(token);
                    EnsureAllTargetsFound(
                        ids,
                        movies.Select(item => item.Id),
                        "movie-series member");
                    foreach (var movie in movies)
                    {
                        SetSimpleHierarchy(movie, null);
                    }

                    return movies.Count;
                }
                case MediaItemKind.TvSeries:
                {
                    var episodes = await context.TvEpisodes
                        .Where(item => ids.Contains(item.Id) && (item.Ancestry == null ? (Guid?)null : item.Ancestry.RootId) == collectionId)
                        .ToListAsync(token);
                    EnsureAllTargetsFound(
                        ids,
                        episodes.Select(item => item.Id),
                        "TV-series member");
                    foreach (var episode in episodes)
                    {
                        episode.ParentIndexNumber = null;
                        SetSimpleHierarchy(episode, null);
                    }

                    return episodes.Count;
                }
                case MediaItemKind.TvSeason:
                {
                    var seriesId = await context.TvSeasons.Where(season => season.Id == collectionId)
                        .Select(season => (season.Membership == null ? (Guid?)null : season.Membership.ParentId)).SingleAsync(token);
                    var episodes = await context.TvEpisodes
                        .Where(item => ids.Contains(item.Id) && (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == collectionId)
                        .ToListAsync(token);
                    EnsureAllTargetsFound(
                        ids,
                        episodes.Select(item => item.Id),
                        "TV-season member");
                    foreach (var episode in episodes)
                    {
                        episode.ParentIndexNumber = null;
                        episode.SetParentId(seriesId);
                    }

                    return episodes.Count;
                }
                default:
                    throw new InvalidOperationException(
                        $"Collection kind '{collectionKind}' cannot contain playable media.");
            }
        }, cancellationToken);
    }

    private async Task<int> AssignItemsCoreAsync<TItem, TCollection>(
        IReadOnlyCollection<Guid> ids,
        Guid? collectionId,
        DbSet<TItem> itemSet,
        DbSet<TCollection> collectionSet,
        MediaItemKind collectionKind,
        Action<TItem, TCollection?> applyAssignment,
        string collectionDescription,
        string itemDescription,
        CancellationToken cancellationToken)
        where TItem : MediaItem
        where TCollection : MediaItem
    {
        TCollection? collection = null;
        if (collectionId is not null)
        {
            collection = await collectionSet
                .SingleOrDefaultAsync(item => item.Id == collectionId, cancellationToken)
                ?? throw new InvalidOperationException(
                    $"{collectionDescription} '{collectionId}' was not found.");
        }

        var items = await itemSet
            .Where(item => ids.Contains(item.Id))
            .ToListAsync(cancellationToken);
        EnsureAllTargetsFound(ids, items.Select(item => item.Id), itemDescription);

        foreach (var item in items)
        {
            applyAssignment(item, collection);
        }

        return items.Count;
    }

    private async Task<int> AssignTvSeasonsCoreAsync(
        IReadOnlyCollection<Guid> ids,
        Guid? seriesId,
        CancellationToken cancellationToken)
    {
        TvSeries? series = null;
        if (seriesId is not null)
        {
            series = await context.TvSeries
                .SingleOrDefaultAsync(item => item.Id == seriesId, cancellationToken)
                ?? throw new InvalidOperationException(
                    $"TV series '{seriesId}' was not found.");
        }

        var seasons = await context.TvSeasons
            .Where(item => ids.Contains(item.Id))
            .ToListAsync(cancellationToken);
        EnsureAllTargetsFound(ids, seasons.Select(item => item.Id), "TV season");
        var invalidSeason = seasons.FirstOrDefault(item => item.IndexNumber is < 0 or > 9999);
        if (invalidSeason is not null)
        {
            throw new InvalidOperationException(
                $"TV season '{invalidSeason.Id}' has an invalid season number " +
                $"'{invalidSeason.IndexNumber}'. Season numbers must be between 0 and 9999.");
        }

        if (series is not null)
        {
            var numberedSeasons = seasons
                .Where(item => item.IndexNumber is not null)
                .ToList();
            var duplicateBatchNumber = numberedSeasons
                .GroupBy(item => item.IndexNumber!.Value)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicateBatchNumber is not null)
            {
                throw new InvalidOperationException(
                    $"TV series '{series.Id}' cannot contain more than one season " +
                    $"numbered '{duplicateBatchNumber.Key}'.");
            }

            var movedNumbers = numberedSeasons
                .Select(item => item.IndexNumber!.Value)
                .ToArray();
            if (movedNumbers.Length > 0 && await context.TvSeasons.AnyAsync(
                    item =>
                        (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == series.Id &&
                        !ids.Contains(item.Id) &&
                        item.IndexNumber != null &&
                        movedNumbers.Contains(item.IndexNumber.Value),
                    cancellationToken))
            {
                throw new InvalidOperationException(
                    $"TV series '{series.Id}' already contains one of the selected " +
                    "season numbers.");
            }
        }

        var episodes = await context.TvEpisodes
            .Where(item => item.Membership != null && ids.Contains(item.Membership!.ParentId))
            .ToListAsync(cancellationToken);
        var seasonsById = seasons.ToDictionary(item => item.Id);
        foreach (var season in seasons)
        {
            season.SetParentId(series?.Id);
        }

        foreach (var episode in episodes)
        {
            var episodeSeason = seasonsById[episode.Membership!.ParentId];
            episode.ParentIndexNumber = episodeSeason.IndexNumber;
            episode.SetParentId(episodeSeason.Id);
        }

        return seasons.Count;
    }

    private async Task<int> AssignTvEpisodesCoreAsync(
        IReadOnlyCollection<Guid> ids,
        Guid? seriesId,
        Guid? seasonId,
        CancellationToken cancellationToken)
    {
        TvSeason? season = null;
        TvSeries? series = null;
        if (seasonId is not null)
        {
            season = await context.TvSeasons
                .SingleOrDefaultAsync(item => item.Id == seasonId, cancellationToken)
                ?? throw new InvalidOperationException(
                    $"TV season '{seasonId}' was not found.");
            if (seriesId is not null && (season.Membership == null ? (Guid?)null : season.Membership.ParentId) != seriesId)
            {
                throw new InvalidOperationException(
                    $"TV season '{seasonId}' does not belong to TV series '{seriesId}'.");
            }

            if ((season.Membership == null ? (Guid?)null : season.Membership.ParentId) is not null)
            {
                series = await context.TvSeries
                    .SingleOrDefaultAsync(item => item.Id == (season.Membership == null ? (Guid?)null : season.Membership.ParentId), cancellationToken)
                    ?? throw new InvalidOperationException(
                        $"TV series '{(season.Membership == null ? (Guid?)null : season.Membership.ParentId)}' referenced by season '{seasonId}' was not found.");
            }
        }
        else if (seriesId is not null)
        {
            series = await context.TvSeries
                .SingleOrDefaultAsync(item => item.Id == seriesId, cancellationToken)
                ?? throw new InvalidOperationException(
                    $"TV series '{seriesId}' was not found.");
        }

        var episodes = await context.TvEpisodes
            .Where(item => ids.Contains(item.Id))
            .ToListAsync(cancellationToken);
        EnsureAllTargetsFound(ids, episodes.Select(item => item.Id), "TV episode");

        foreach (var episode in episodes)
        {
            episode.ParentIndexNumber = season?.IndexNumber;
            episode.SetParentId(season?.Id ?? series?.Id);
        }

        return episodes.Count;
    }

    private static void SetSimpleHierarchy(MediaItem item, MediaItem? collection)
    {
        item.SetParentId(collection?.Id);
    }

    private async Task EnsureUniqueSeasonIndexAsync(
        Guid seriesId,
        int? indexNumber,
        CancellationToken cancellationToken)
    {
        if (indexNumber is null)
        {
            return;
        }

        if (await context.TvSeasons.AnyAsync(
                season =>
                    (season.Membership == null ? (Guid?)null : season.Membership.ParentId) == seriesId &&
                    season.IndexNumber == indexNumber,
                cancellationToken))
        {
            throw new InvalidOperationException(
                $"TV series '{seriesId}' already contains season number '{indexNumber}'.");
        }
    }

    public Task<PagedResult<MediaCollectionSummary>> SearchAsync(MediaCollectionQuery query, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => SearchCoreAsync(query, cancellationToken), cancellationToken);

    public Task<MediaCollectionDetail?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => GetCoreAsync(id, cancellationToken), cancellationToken);

    public Task<PagedResult<MediaLibraryCard>> GetItemsAsync(MediaCollectionItemsQuery query, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => GetItemsCoreAsync(query, cancellationToken), cancellationToken);

    private async Task<PagedResult<MediaCollectionSummary>> SearchCoreAsync(
        MediaCollectionQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateCollectionKind(query.Kind);
        if (query.ParentCollectionId is not null && query.Kind != MediaItemKind.TvSeason)
        {
            throw new ArgumentException(
                "Only TV seasons can be filtered by a parent collection.",
                nameof(query));
        }

        if (query.LibraryId == Guid.Empty)
        {
            throw new ArgumentException(
                "A logical media-library id must be non-empty when supplied.",
                nameof(query));
        }

        if (query.LibraryId is not null && query.OnlyUnmanaged)
        {
            throw new ArgumentException(
                "A collection search cannot target a logical media library and " +
                "unassigned media at the same time.",
                nameof(query));
        }

        // Rating and running time belong to playable works; library tabs sort collections through the media query.
        if (query.SortField is MediaLibrarySortField.CommunityRating or MediaLibrarySortField.Duration)
        {
            throw new ArgumentOutOfRangeException(nameof(query), query.SortField, "Collections cannot be sorted by rating or duration.");
        }

        var cursor = MediaCollectionCursor.Read(query);
        var skip = cursor?.Offset ?? 0;
        var take = Math.Clamp(query.Take, 1, MaximumPageSize);
        var collections = ApplyCollectionSearch(
            ApplyCollectionScope(
                CreateCollectionQuery(query.Kind, query.ParentCollectionId),
                query.Kind,
                query.LibraryId,
                query.OnlyUnmanaged),
            query.SearchText, query.Kind);
        collections = ApplyBrowseFilters(collections, query, includeGenreFilter: true);
        var totalCount = cursor?.Total ?? await collections.CountAsync(cancellationToken);
        if (cursor is not null) collections = cursor.Apply(collections, query);
        var page = await ApplySort(
                collections,
                query.Kind,
                query.SortField,
                query.SortDirection)
            .Take(take + 1)
            .Select(item => new CollectionCard(item.Id, item.Name, item.Overview,
                EF.Property<MediaItemKind>(item, "ItemKind"),
                query.Kind == MediaItemKind.TvSeason && item.Membership != null ? item.Membership.ParentId : null,
                item.IndexNumber, item.ProductionYear, item.DateCreated, item.DateLastSaved)
                { SortName = item.ForcedSortName ?? item.SortName ?? item.Name, Revision = item.Revision })
            .ToListAsync(cancellationToken);
        var hasMore = page.Count > take;
        if (hasMore) page.RemoveAt(page.Count - 1);
        await LoadCardImagesAsync(page, cancellationToken);
        var counts = await GetCountsAsync(
            query.Kind,
            page.Select(item => item.Id).ToArray(),
            cancellationToken);
        var playbackStates = await GetPlaybackStatesAsync(
            query.Kind,
            counts,
            cancellationToken);
        var fallbackThumbnails = await GetFallbackThumbnailPathsAsync(
            query.Kind,
            page.Where(item => item.ThumbnailPaths.Count == 0)
                .Select(item => item.Id)
                .ToArray(),
            cancellationToken);

        var albumFacts = await GetAlbumFactsAsync(page.Select(item => item.Id).ToArray(), cancellationToken);

        return new PagedResult<MediaCollectionSummary>
        {
            Items = page.Select(item => ToSummary(
                    item,
                    counts[item.Id],
                    playbackStates[item.Id],
                    fallbackThumbnails.GetValueOrDefault(item.Id) ?? [],
                    albumFacts.GetValueOrDefault(item.Id)))
                .ToList(),
            TotalCount = totalCount,
            Skip = skip,
            Take = take,
            NextCursor = hasMore ? MediaCollectionCursor.Create(query, page[^1].Id,
                query.SortField == MediaLibrarySortField.SortName ? page[^1].SortName : page[^1].Name,
                page[^1].ProductionYear,
                query.SortField == MediaLibrarySortField.LastModified ? page[^1].DateLastSaved : page[^1].DateCreated,
                page[^1].IndexNumber, totalCount, skip + page.Count) : null
        };
    }

    public async Task<IReadOnlyList<MediaGenreFacet>> GetGenreFacetsAsync(
        MediaCollectionQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateCollectionKind(query.Kind);

        var collections = ApplyCollectionSearch(
            ApplyCollectionScope(
                CreateCollectionQuery(query.Kind, query.ParentCollectionId),
                query.Kind,
                query.LibraryId,
                query.OnlyUnmanaged),
            query.SearchText, query.Kind);
        collections = ApplyBrowseFilters(collections, query, includeGenreFilter: false);
        return await collections
            .SelectMany(item => item.Genres.Select(link => link.Genre.Name))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .GroupBy(name => name)
            .Select(group => new MediaGenreFacet
            {
                Name = group.Key,
                Count = group.Count()
            })
            .OrderBy(facet => facet.Name)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<MediaTagFacet>> GetTagFacetsAsync(
        MediaCollectionQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateCollectionKind(query.Kind);

        var collections = ApplyCollectionSearch(
            ApplyCollectionScope(
                CreateCollectionQuery(query.Kind, query.ParentCollectionId),
                query.Kind,
                query.LibraryId,
                query.OnlyUnmanaged),
            query.SearchText, query.Kind);
        collections = ApplyBrowseFilters(
            collections,
            query,
            includeGenreFilter: true,
            includeTagFilter: false);
        return await collections
            .SelectMany(item => item.Tags.Select(link => link.Tag.Name))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .GroupBy(name => name)
            .Select(group => new MediaTagFacet
            {
                Name = group.Key,
                Count = group.Count()
            })
            .OrderBy(facet => facet.Name)
            .ToListAsync(cancellationToken);
    }

    private async Task<MediaCollectionDetail?> GetCoreAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        if (id == Guid.Empty)
        {
            return null;
        }

        var collection = await context.MediaItems
            .IgnoreAutoIncludes()
            .AsNoTracking()
            .Where(item => item.Id == id)
            .Where(item => CollectionKinds.Contains(EF.Property<MediaItemKind>(item, "ItemKind")))
            .Include(item => item.Membership)
            .Include(item => item.Images).ThenInclude(image => image.MediaFile).ThenInclude(file => file!.StorageRoot)
            .Include(item => item.Artwork).ThenInclude(image => image.Asset)
            .Include(item => item.Genres).ThenInclude(link => link.Genre)
            .Include(item => item.Tags).ThenInclude(link => link.Tag)
            .AsSplitQuery()
            .FirstOrDefaultAsync(cancellationToken);
        if (collection is null)
        {
            return null;
        }

        var counts = await GetCountsAsync(collection.Kind, [collection.Id], cancellationToken);
        var count = counts[collection.Id];
        var ownThumbnails = GetThumbnailPaths(collection);
        var fallbackThumbnails = ownThumbnails.Count == 0
            ? await GetFallbackThumbnailPathsAsync(
                collection.Kind,
                [collection.Id],
                cancellationToken)
            : [];
        var albumFacts = (await GetAlbumFactsAsync([id], cancellationToken)).GetValueOrDefault(id);
        var isFavorite = await context.UserMediaStates.AnyAsync(state => state.ItemId == id && state.IsFavorite, cancellationToken);
        var maximumSeasonNumber = collection.Kind == MediaItemKind.TvSeries
            ? await context.MediaItems.OfType<TvSeason>()
                .Where(season => season.Membership != null && season.Membership.ParentId == id)
                .MaxAsync(season => season.IndexNumber, cancellationToken)
            : null;
        return new MediaCollectionDetail
        {
            MaximumSeasonNumber = maximumSeasonNumber,
            Id = collection.Id,
            Revision = collection.Revision,
            Kind = collection.Kind,
            Name = collection.Name,
            Overview = collection.Overview,
            Artists = albumFacts?.Artists ?? [],
            TotalDuration = albumFacts?.Duration,
            ParentCollectionId = GetParentCollectionId(collection),
            IndexNumber = collection.IndexNumber,
            ItemCount = count.ItemCount,
            ProductionYear = collection.ProductionYear,
            IsFavorite = isFavorite,
            ChildCollectionCount = count.ChildCollectionCount,
            ThumbnailPaths = ownThumbnails.Count > 0
                ? ownThumbnails
                : fallbackThumbnails.GetValueOrDefault(collection.Id) ?? [],
            PosterPath = GetArtworkPath(collection, LinkedImageType.Primary),
            BackdropPath = GetArtworkPath(collection, LinkedImageType.Backdrop),
            BannerPath = GetArtworkPath(collection, LinkedImageType.Banner),
            GenreNames = collection.Genres
                .Select(link => link.Genre.Name)
                .Order(StringComparer.CurrentCultureIgnoreCase)
                .ToList(),
            TagNames = collection.Tags
                .Select(link => link.Tag.Name)
                .Order(StringComparer.CurrentCultureIgnoreCase)
                .ToList(),
            DateCreated = collection.DateCreated,
            DateLastSaved = collection.DateLastSaved
        };
    }

    private async Task<PagedResult<MediaLibraryCard>> GetItemsCoreAsync(
        MediaCollectionItemsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.CollectionId == Guid.Empty)
        {
            throw new ArgumentException("A collection id is required.", nameof(query));
        }

        var collection = await context.MediaItems
            .AsNoTracking()
            .Where(item => item.Id == query.CollectionId)
            .Select(item => new { Kind = EF.Property<MediaItemKind>(item, "ItemKind"), item.IndexNumber })
            .FirstOrDefaultAsync(cancellationToken);
        var collectionKind = collection?.Kind;
        if (collectionKind is null || !IsCollectionKind(collectionKind.Value))
        {
            throw new KeyNotFoundException(
                $"Media collection '{query.CollectionId}' was not found.");
        }

        if (query.DirectMembersOnly && collectionKind != MediaItemKind.TvSeries)
        {
            throw new ArgumentException(
                "Direct-member filtering is only supported for a TV series.",
                nameof(query));
        }

        var cursor = CollectionMemberCursor.Read(query, collectionKind.Value);
        var skip = cursor?.Offset ?? 0;
        var take = Math.Clamp(query.Take, 1, MaximumPageSize);
        var members = ApplySearch(CreateMemberQuery(collectionKind.Value, query.CollectionId), query.SearchText);
        if (query.DirectMembersOnly)
            members = members.Where(item => item.Membership != null && item.Membership.ParentId == query.CollectionId);
        var totalCount = cursor?.Total ?? await members.CountAsync(cancellationToken);
        var keys = CollectionMemberPageKey.Project(members, collectionKind.Value, collection!.IndexNumber);
        if (cursor is not null) keys = cursor.Apply(keys, collectionKind.Value);
        var pageKeys = await CollectionMemberPageKey.Order(keys, collectionKind.Value)
            .Take(take + 1).ToListAsync(cancellationToken);
        var hasMore = pageKeys.Count > take;
        if (hasMore) pageKeys.RemoveAt(pageKeys.Count - 1);
        var pageIds = pageKeys.Select(key => key.Id).ToArray();
        var page = await new MediaLibraryService(context).GetCardsAsync(pageIds, cancellationToken);

        return new PagedResult<MediaLibraryCard>
        {
            Items = page,
            TotalCount = totalCount,
            Skip = skip,
            Take = take,
            NextCursor = hasMore ? CollectionMemberCursor.Create(query, collectionKind.Value,
                pageKeys[^1], totalCount, skip + pageKeys.Count) : null
        };
    }

    private IQueryable<MediaItem> CreateCollectionQuery(
        MediaItemKind kind,
        Guid? parentCollectionId)
    {
        return kind switch
        {
            MediaItemKind.MusicAlbum => context.MusicAlbums.Cast<MediaItem>(),
            MediaItemKind.AudioBookSeries => context.AudioBookSeries.Cast<MediaItem>(),
            MediaItemKind.Radio => context.Radios.Cast<MediaItem>(),
            MediaItemKind.MovieSeries => context.MovieSeries.Cast<MediaItem>(),
            MediaItemKind.TvSeries => context.TvSeries.Cast<MediaItem>(),
            MediaItemKind.TvSeason => context.TvSeasons
                .Where(season => parentCollectionId == null || (season.Membership == null ? (Guid?)null : season.Membership.ParentId) == parentCollectionId)
                .Cast<MediaItem>(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported collection kind.")
        };
    }

    private static IQueryable<MediaItem> ApplyCollectionScope(
        IQueryable<MediaItem> collections,
        MediaItemKind kind,
        Guid? libraryId,
        bool onlyUnmanaged)
    {
        if (onlyUnmanaged) return collections.Where(item => !item.LibraryMemberships.Any());
        return libraryId is { } id
            ? collections.Where(item => item.LibraryMemberships.Any(link => link.LibraryId == id))
            : collections;
    }
    private IQueryable<MediaItem> CreateMemberQuery(
        MediaItemKind collectionKind,
        Guid collectionId)
    {
        return collectionKind switch
        {
            MediaItemKind.MusicAlbum => context.MusicTracks
                .Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == collectionId)
                .Cast<MediaItem>(),
            MediaItemKind.AudioBookSeries => context.AudioBooks
                .Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == collectionId)
                .Cast<MediaItem>(),
            MediaItemKind.Radio => context.RadioEpisodes
                .Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == collectionId)
                .Cast<MediaItem>(),
            MediaItemKind.MovieSeries => context.Movies
                .Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == collectionId)
                .Cast<MediaItem>(),
            MediaItemKind.TvSeries => context.TvEpisodes
                .Where(item => (item.Ancestry == null ? (Guid?)null : item.Ancestry.RootId) == collectionId)
                .Cast<MediaItem>(),
            MediaItemKind.TvSeason => context.TvEpisodes
                .Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == collectionId)
                .Cast<MediaItem>(),
            _ => throw new ArgumentOutOfRangeException(
                nameof(collectionKind),
                collectionKind,
                "Unsupported collection kind.")
        };
    }

    private async Task<Dictionary<Guid, CollectionCounts>> GetCountsAsync(
        MediaItemKind collectionKind,
        IReadOnlyCollection<Guid> collectionIds,
        CancellationToken cancellationToken)
    {
        var counts = collectionIds.ToDictionary(id => id, _ => new CollectionCounts());
        if (collectionIds.Count == 0)
        {
            return counts;
        }

        var ids = collectionIds.ToArray();
        IReadOnlyList<CollectionCountRow> itemCounts = collectionKind switch
        {
            MediaItemKind.MusicAlbum => await context.MusicTracks
                .Where(item => item.Membership != null && ids.Contains(item.Membership!.ParentId))
                .GroupBy(item => item.Membership!.ParentId)
                .Select(group => new CollectionCountRow(group.Key, group.Count()))
                .ToListAsync(cancellationToken),
            MediaItemKind.AudioBookSeries => await context.AudioBooks
                .Where(item => item.Membership != null && ids.Contains(item.Membership!.ParentId))
                .GroupBy(item => item.Membership!.ParentId)
                .Select(group => new CollectionCountRow(group.Key, group.Count()))
                .ToListAsync(cancellationToken),
            MediaItemKind.Radio => await context.RadioEpisodes
                .Where(item => item.Membership != null && ids.Contains(item.Membership!.ParentId))
                .GroupBy(item => item.Membership!.ParentId)
                .Select(group => new CollectionCountRow(group.Key, group.Count()))
                .ToListAsync(cancellationToken),
            MediaItemKind.MovieSeries => await context.Movies
                .Where(item => item.Membership != null && ids.Contains(item.Membership!.ParentId))
                .GroupBy(item => item.Membership!.ParentId)
                .Select(group => new CollectionCountRow(group.Key, group.Count()))
                .ToListAsync(cancellationToken),
            MediaItemKind.TvSeries => await context.TvEpisodes
                .Where(item => item.Ancestry != null && item.Ancestry.RootId.HasValue && ids.Contains(item.Ancestry.RootId.Value))
                .GroupBy(item => (item.Ancestry == null ? (Guid?)null : item.Ancestry.RootId)!.Value)
                .Select(group => new CollectionCountRow(group.Key, group.Count()))
                .ToListAsync(cancellationToken),
            MediaItemKind.TvSeason => await context.TvEpisodes
                .Where(item => item.Membership != null && ids.Contains(item.Membership!.ParentId))
                .GroupBy(item => item.Membership!.ParentId)
                .Select(group => new CollectionCountRow(group.Key, group.Count()))
                .ToListAsync(cancellationToken),
            _ => []
        };
        foreach (var row in itemCounts)
        {
            counts[row.CollectionId] = counts[row.CollectionId] with { ItemCount = row.Count };
        }

        if (collectionKind == MediaItemKind.TvSeries)
        {
            var childCounts = await context.TvSeasons
                .Where(item => item.Membership != null && ids.Contains(item.Membership!.ParentId))
                .GroupBy(item => item.Membership!.ParentId)
                .Select(group => new CollectionCountRow(group.Key, group.Count()))
                .ToListAsync(cancellationToken);
            foreach (var row in childCounts)
            {
                counts[row.CollectionId] = counts[row.CollectionId] with
                {
                    ChildCollectionCount = row.Count
                };
            }
        }

        return counts;
    }

    private async Task<Dictionary<Guid, CollectionPlaybackState>> GetPlaybackStatesAsync(
        MediaItemKind collectionKind,
        IReadOnlyDictionary<Guid, CollectionCounts> counts,
        CancellationToken cancellationToken)
    {
        var result = counts.Keys.ToDictionary(id => id, _ => new CollectionPlaybackState());
        if (result.Count == 0)
        {
            return result;
        }

        var ids = result.Keys.ToArray();
        var favorites = await context.UserMediaStates
            .AsNoTracking()
            .Where(state => ids.Contains(state.ItemId) && state.IsFavorite)
            .Select(state => state.ItemId)
            .ToListAsync(cancellationToken);
        foreach (var id in favorites)
        {
            result[id] = result[id] with { IsFavorite = true };
        }

        IReadOnlyList<CollectionPlaybackCountRow> playedRows = collectionKind switch
        {
            MediaItemKind.MusicAlbum => await context.MusicTracks
                .Where(item => item.Membership != null && ids.Contains(item.Membership!.ParentId))
                .Join(context.UserMediaStates.Where(state => state.PlayCount > 0), item => item.Id, state => state.ItemId, (item, _) => item.Membership!.ParentId)
                .GroupBy(id => id)
                .Select(group => new CollectionPlaybackCountRow(group.Key, group.Count()))
                .ToListAsync(cancellationToken),
            MediaItemKind.AudioBookSeries => await context.AudioBooks
                .Where(item => item.Membership != null && ids.Contains(item.Membership!.ParentId))
                .Join(context.UserMediaStates.Where(state => state.PlayCount > 0), item => item.Id, state => state.ItemId, (item, _) => item.Membership!.ParentId)
                .GroupBy(id => id)
                .Select(group => new CollectionPlaybackCountRow(group.Key, group.Count()))
                .ToListAsync(cancellationToken),
            MediaItemKind.Radio => await context.RadioEpisodes
                .Where(item => item.Membership != null && ids.Contains(item.Membership!.ParentId))
                .Join(context.UserMediaStates.Where(state => state.PlayCount > 0), item => item.Id, state => state.ItemId, (item, _) => item.Membership!.ParentId)
                .GroupBy(id => id)
                .Select(group => new CollectionPlaybackCountRow(group.Key, group.Count()))
                .ToListAsync(cancellationToken),
            MediaItemKind.MovieSeries => await context.Movies
                .Where(item => item.Membership != null && ids.Contains(item.Membership!.ParentId))
                .Join(context.UserMediaStates.Where(state => state.PlayCount > 0), item => item.Id, state => state.ItemId, (item, _) => item.Membership!.ParentId)
                .GroupBy(id => id)
                .Select(group => new CollectionPlaybackCountRow(group.Key, group.Count()))
                .ToListAsync(cancellationToken),
            MediaItemKind.TvSeries => await context.TvEpisodes
                .Where(item => item.Ancestry != null && item.Ancestry.RootId.HasValue && ids.Contains(item.Ancestry.RootId.Value))
                .Join(context.UserMediaStates.Where(state => state.PlayCount > 0), item => item.Id, state => state.ItemId, (item, _) => (item.Ancestry == null ? (Guid?)null : item.Ancestry.RootId)!.Value)
                .GroupBy(id => id)
                .Select(group => new CollectionPlaybackCountRow(group.Key, group.Count()))
                .ToListAsync(cancellationToken),
            MediaItemKind.TvSeason => await context.TvEpisodes
                .Where(item => item.Membership != null && ids.Contains(item.Membership!.ParentId))
                .Join(context.UserMediaStates.Where(state => state.PlayCount > 0), item => item.Id, state => state.ItemId, (item, _) => item.Membership!.ParentId)
                .GroupBy(id => id)
                .Select(group => new CollectionPlaybackCountRow(group.Key, group.Count()))
                .ToListAsync(cancellationToken),
            _ => []
        };
        foreach (var row in playedRows)
        {
            result[row.CollectionId] = result[row.CollectionId] with { PlayedItemCount = row.PlayedItemCount };
        }

        foreach (var id in result.Keys.ToArray())
        {
            var itemCount = counts[id].ItemCount;
            result[id] = result[id] with
            {
                PlayedItemCount = Math.Min(itemCount, result[id].PlayedItemCount),
                UnplayedItemCount = Math.Max(0, itemCount - result[id].PlayedItemCount)
            };
        }

        return result;
    }

    private async Task<Dictionary<Guid, IReadOnlyList<string>>> GetFallbackThumbnailPathsAsync(
        MediaItemKind collectionKind,
        IReadOnlyCollection<Guid> collectionIds,
        CancellationToken cancellationToken)
    {
        var covers = await new ArtworkCoverQuery(context).CollectionsAsync(collectionKind, collectionIds, cancellationToken);
        return covers.ToDictionary(pair => Guid.Parse(pair.Key), pair => pair.Value);
    }
    private IQueryable<MediaItem> ApplyCollectionSearch(IQueryable<MediaItem> items, string? searchText, MediaItemKind kind)
    {
        if (kind != MediaItemKind.MusicAlbum || string.IsNullOrWhiteSpace(searchText))
            return ApplySearch(items, searchText);
        var value = searchText.Trim();
        return items.Where(album => album.Name.Contains(value) ||
            (album.SortName != null && album.SortName.Contains(value)) ||
            album.RelatedPeople.Any(person => person.Role == RoleKind.AlbumArtist && (person.Person.Name.Contains(value) || person.CreditedAs != null && person.CreditedAs.Contains(value))) ||
            context.MusicTracks.Any(track => (track.Membership == null ? (Guid?)null : track.Membership.ParentId) == album.Id &&
                (track.Name.Contains(value) || track.RelatedPeople.Any(p => p.Role == RoleKind.Artist && (p.Person.Name.Contains(value) || p.CreditedAs != null && p.CreditedAs.Contains(value))))));
    }

    private sealed record AlbumFacts(IReadOnlyList<string> Artists, TimeSpan? Duration);

    private async Task<Dictionary<Guid, AlbumFacts>> GetAlbumFactsAsync(Guid[] ids, CancellationToken cancellationToken)
    {
        var albums = await context.MusicAlbums.AsNoTracking().Where(album => ids.Contains(album.Id))
            .Select(album => album.Id).ToArrayAsync(cancellationToken);
        if (albums.Length == 0) return [];
        var people = await context.Set<ItemPerson>().AsNoTracking()
            .Where(person => albums.Contains(person.ItemId) && person.Role == RoleKind.AlbumArtist)
            .OrderBy(person => person.GroupOrder).ThenBy(person => person.SortOrder)
            .Select(person => new { person.ItemId, person.PersonId, Name = person.CreditedAs ?? person.Person.Name }).ToListAsync(cancellationToken);
        var durations = await context.MusicTracks.AsNoTracking()
            .Where(track => track.Membership != null && albums.Contains(track.Membership!.ParentId))
            .Select(track => new
            {
                AlbumId = track.Membership!.ParentId,
                Duration = track.Versions.SelectMany(version => version.Parts).Select(part => part.File)
                    .SelectMany(file => file.MediaStreams).Max(stream => stream.Duration)
            })
            .Where(track => track.Duration != null)
            .GroupBy(track => track.AlbumId)
            .Select(group => new { AlbumId = group.Key, Duration = group.Sum(track => track.Duration) })
            .ToDictionaryAsync(row => row.AlbumId, row => row.Duration, cancellationToken);
        return albums.ToDictionary(id => id, id =>
        {
            var artists = people.Where(person => person.ItemId == id).DistinctBy(person => person.PersonId).Select(person => person.Name).ToArray();
            return new AlbumFacts(artists,
                durations.TryGetValue(id, out var duration) && duration.HasValue
                    ? TimeSpan.FromSeconds(duration.Value) : null);
        });
    }

    private static IQueryable<TItem> ApplySearch<TItem>(
        IQueryable<TItem> items,
        string? searchText)
        where TItem : MediaItem
    {
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return items;
        }

        var value = searchText.Trim();
        return items.Where(item =>
            item.Name.Contains(value) ||
            (item.SortName != null && item.SortName.Contains(value)) ||
            (item.OriginalTitle != null && item.OriginalTitle.Contains(value)));
    }

    private IQueryable<MediaItem> ApplyBrowseFilters(
        IQueryable<MediaItem> collections,
        MediaCollectionQuery query,
        bool includeGenreFilter,
        bool includeTagFilter = true)
    {
        if (query.OnlyFavorite)
        {
            collections = collections.Where(item => context.UserMediaStates.Any(state =>
                state.ItemId == item.Id && state.IsFavorite));
        }

        if (includeGenreFilter && !string.IsNullOrWhiteSpace(query.GenreName))
        {
            var genreName = query.GenreName.Trim();
            collections = collections.Where(item =>
                item.Genres.Any(link => link.Genre.Name == genreName));
        }

        if (includeTagFilter)
        {
            var tagNames = query.TagNames?
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToArray() ?? [];
            if (tagNames.Length > 0)
            {
                collections = collections.Where(item =>
                    item.Tags.Any(link => tagNames.Contains(link.Tag.Name)));
            }
            else if (!string.IsNullOrWhiteSpace(query.TagName))
            {
                var tagName = query.TagName.Trim();
                collections = collections.Where(item =>
                    item.Tags.Any(link => link.Tag.Name == tagName));
            }
        }

        return string.IsNullOrWhiteSpace(query.NameInitial)
            ? collections
            : ApplyNameInitial(collections, query.NameInitial);
    }

    private static IQueryable<MediaItem> ApplyNameInitial(
        IQueryable<MediaItem> collections,
        string initial)
    {
        var normalized = initial.Trim().ToUpperInvariant();
        if (normalized == "#")
        {
            return collections.Where(item =>
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("A") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("B") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("C") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("D") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("E") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("F") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("G") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("H") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("I") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("J") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("K") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("L") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("M") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("N") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("O") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("P") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("Q") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("R") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("S") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("T") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("U") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("V") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("W") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("X") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("Y") &&
                !(item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith("Z"));
        }

        return collections.Where(item => (item.ForcedSortName ?? item.SortName ?? item.Name).StartsWith(normalized));
    }

    private static IOrderedQueryable<MediaItem> ApplySort(
        IQueryable<MediaItem> collections,
        MediaItemKind collectionKind,
        MediaLibrarySortField sortField,
        SortDirection sortDirection)
    {
        var descending = sortDirection == SortDirection.Descending;
        if (collectionKind == MediaItemKind.TvSeason)
        {
            var seasonsByNumber = collections
                .OrderBy(item => item.IndexNumber == null)
                .ThenBy(item => item.IndexNumber);
            var orderedSeasons = sortField switch
            {
                MediaLibrarySortField.DateCreated => descending
                    ? seasonsByNumber.ThenByDescending(item => item.DateCreated)
                    : seasonsByNumber.ThenBy(item => item.DateCreated),
                MediaLibrarySortField.Name => descending
                    ? seasonsByNumber.ThenByDescending(item => item.Name)
                    : seasonsByNumber.ThenBy(item => item.Name),
                MediaLibrarySortField.ProductionYear => descending
                    ? seasonsByNumber.ThenByDescending(item => item.ProductionYear)
                    : seasonsByNumber.ThenBy(item => item.ProductionYear),
                MediaLibrarySortField.LastModified => descending
                    ? seasonsByNumber.ThenByDescending(item => item.DateLastSaved)
                    : seasonsByNumber.ThenBy(item => item.DateLastSaved),
                _ => descending
                    ? seasonsByNumber.ThenByDescending(item => item.ForcedSortName ?? item.SortName ?? item.Name)
                    : seasonsByNumber.ThenBy(item => item.ForcedSortName ?? item.SortName ?? item.Name)
            };
            return orderedSeasons.ThenBy(item => item.Id);
        }

        var ordered = sortField switch
        {
            MediaLibrarySortField.DateCreated => descending
                ? collections.OrderByDescending(item => item.DateCreated)
                : collections.OrderBy(item => item.DateCreated),
            MediaLibrarySortField.Name => descending
                ? collections.OrderByDescending(item => item.Name)
                : collections.OrderBy(item => item.Name),
            MediaLibrarySortField.ProductionYear => descending
                ? collections.OrderByDescending(item => item.ProductionYear)
                : collections.OrderBy(item => item.ProductionYear),
            MediaLibrarySortField.LastModified => descending
                ? collections.OrderByDescending(item => item.DateLastSaved)
                : collections.OrderBy(item => item.DateLastSaved),
            _ => descending
                ? collections.OrderByDescending(item => item.ForcedSortName ?? item.SortName ?? item.Name)
                : collections.OrderBy(item => item.ForcedSortName ?? item.SortName ?? item.Name)
        };
        return ordered.ThenBy(item => item.Id);
    }

    private sealed record CollectionCard(Guid Id, string Name, string? Overview, MediaItemKind Kind,
        Guid? ParentCollectionId, int? IndexNumber, int? ProductionYear,
        DateTimeOffset DateCreated, DateTimeOffset? DateLastSaved)
    {
        public long Revision { get; init; }
        public string SortName { get; init; } = string.Empty;
        public IReadOnlyList<string> ThumbnailPaths { get; set; } = [];
        public string? PosterPath { get; set; }
        public string? BackdropPath { get; set; }
        public string? BannerPath { get; set; }
    }

    private async Task LoadCardImagesAsync(IReadOnlyList<CollectionCard> cards, CancellationToken token)
    {
        if (cards.Count == 0) return;
        var ids = cards.Select(card => card.Id).ToArray();
        var artwork = await context.Set<MediaArtwork>().AsNoTracking()
            .Where(image => ids.Contains(image.ItemId) && image.ImageType != LinkedImageType.Logo)
            .OrderByDescending(image => image.IsUserSelected).ThenBy(image => image.ImageIndex).ThenBy(image => image.Id)
            .Select(image => new { image.ItemId, image.ImageType, image.Asset.RelativePath }).ToListAsync(token);
        var cache = await context.Set<LinkedImage>().AsNoTracking()
            .Where(image => image.ItemId != null && ids.Contains(image.ItemId.Value) &&
                image.ImageType == LinkedImageType.Thumb && image.MediaFile != null)
            .OrderBy(image => image.ImageIndex).ThenBy(image => image.Id)
            .Select(image => new { ItemId = image.ItemId!.Value,
                Root = image.MediaFile!.StorageRoot.Path, image.MediaFile.RelativePath }).ToListAsync(token);
        var assets = new ArtworkAssetStore(context);
        var byItem = artwork.ToLookup(image => image.ItemId);
        var cacheByItem = cache.ToLookup(image => image.ItemId);
        foreach (var card in cards)
        {
            string? PathFor(LinkedImageType type) => byItem[card.Id].FirstOrDefault(image => image.ImageType == type)
                is { } image ? assets.ResolvePath(image.RelativePath) : null;
            card.PosterPath = PathFor(LinkedImageType.Primary);
            card.BackdropPath = PathFor(LinkedImageType.Backdrop);
            card.BannerPath = PathFor(LinkedImageType.Banner);
            var thumbnail = PathFor(LinkedImageType.Thumb) ?? card.PosterPath;
            card.ThumbnailPaths = thumbnail is not null ? [thumbnail] : cacheByItem[card.Id]
                .Select(image => Path.Combine(image.Root, image.RelativePath))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaximumThumbnailCount).ToArray();
        }
    }

    private static MediaCollectionSummary ToSummary(
        MediaItem collection,
        CollectionCounts counts,
        CollectionPlaybackState playbackState,
        IReadOnlyList<string> fallbackThumbnailPaths,
        AlbumFacts? albumFacts)
        => ToSummary(new CollectionCard(collection.Id, collection.Name, collection.Overview, collection.Kind,
            GetParentCollectionId(collection), collection.IndexNumber, collection.ProductionYear,
            collection.DateCreated, collection.DateLastSaved)
        {
            Revision = collection.Revision,
            ThumbnailPaths = GetThumbnailPaths(collection),
            PosterPath = GetArtworkPath(collection, LinkedImageType.Primary),
            BackdropPath = GetArtworkPath(collection, LinkedImageType.Backdrop),
            BannerPath = GetArtworkPath(collection, LinkedImageType.Banner)
        }, counts, playbackState, fallbackThumbnailPaths, albumFacts);

    private static MediaCollectionSummary ToSummary(
        CollectionCard collection,
        CollectionCounts counts,
        CollectionPlaybackState playbackState,
        IReadOnlyList<string> fallbackThumbnailPaths,
        AlbumFacts? albumFacts)
    {
        var ownThumbnails = collection.ThumbnailPaths;
        return new MediaCollectionSummary
        {
            Id = collection.Id,
            Revision = collection.Revision,
            Kind = collection.Kind,
            Name = collection.Name,
            Overview = collection.Overview,
            Artists = albumFacts?.Artists ?? [],
            TotalDuration = albumFacts?.Duration,
            ParentCollectionId = collection.ParentCollectionId,
            IndexNumber = collection.IndexNumber,
            ItemCount = counts.ItemCount,
            ChildCollectionCount = counts.ChildCollectionCount,
            PlayedItemCount = playbackState.PlayedItemCount,
            UnplayedItemCount = playbackState.UnplayedItemCount,
            IsFavorite = playbackState.IsFavorite,
            ProductionYear = collection.ProductionYear,
            ThumbnailPaths = ownThumbnails.Count > 0
                ? ownThumbnails
                : fallbackThumbnailPaths,
            PosterPath = collection.PosterPath,
            BackdropPath = collection.BackdropPath,
            BannerPath = collection.BannerPath,
            DateCreated = collection.DateCreated,
            DateLastSaved = collection.DateLastSaved
        };
    }

    private static Guid? GetParentCollectionId(MediaItem collection)
    {
        return collection is TvSeason season ? (season.Membership == null ? (Guid?)null : season.Membership.ParentId) : null;
    }

    private static IReadOnlyList<string> GetThumbnailPaths(MediaItem collection)
    {
        var selected = collection.GetArtworkPath(LinkedImageType.Thumb) ?? collection.GetArtworkPath(LinkedImageType.Primary);
        if (selected is not null) return [selected];
        return collection.Images
            .Where(image =>
                image.ImageType == LinkedImageType.Thumb &&
                image.MediaFile != null)
            .OrderBy(image => image.ImageIndex)
            .Select(image => image.MediaFile!.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaximumThumbnailCount)
            .ToList();
    }

    private static string? GetArtworkPath(MediaItem collection, LinkedImageType imageType)
    {
        return collection.Artwork
            .Where(image => image.ImageType == imageType && image.Asset.Path != null)
            .OrderByDescending(image => image.IsUserSelected)
            .ThenBy(image => image.ImageIndex)
            .Select(image => image.Asset.Path)
            .FirstOrDefault();
    }

    private static MediaItem CreateTopLevelCollection(MediaItemKind kind, string name)
    {
        var normalizedName = NormalizeName(name);
        MediaItem collection = kind switch
        {
            MediaItemKind.MusicAlbum => new MusicAlbum(),
            MediaItemKind.AudioBookSeries => new AudioBookSeries(),
            MediaItemKind.Radio => new Radio(),
            MediaItemKind.MovieSeries => new MovieSeries(),
            MediaItemKind.TvSeries => new TvSeries(),
            _ => throw new ArgumentOutOfRangeException(
                nameof(kind),
                kind,
                "Only top-level playable media collection kinds can be created here.")
        };
        collection.Name = normalizedName;
        collection.SortName = NormalizeSortName(normalizedName);
        return collection;
    }

    private static TvSeason CreateTvSeason(
        TvSeries series,
        string name,
        int? indexNumber)
    {
        var normalizedName = NormalizeName(name);
        return new TvSeason
        {
            Name = normalizedName,
            SortName = NormalizeSortName(normalizedName),
            IndexNumber = indexNumber,
            Membership =Koukei.Data.Entities.MediaMembership.Create(series.Id)};
    }

    private static MediaItemKind ResolveAssignmentMemberKind(MediaCollectionAssignment assignment)
    {
        var inferredKind = assignment.CollectionKind switch
        {
            MediaItemKind.MusicAlbum => MediaItemKind.Music,
            MediaItemKind.AudioBookSeries => MediaItemKind.AudioBook,
            MediaItemKind.Radio => MediaItemKind.RadioEpisode,
            MediaItemKind.MovieSeries => MediaItemKind.Movie,
            MediaItemKind.TvSeries => MediaItemKind.TvEpisode,
            _ => MediaItemKind.Unknown
        };
        var memberKind = assignment.MemberKind == MediaItemKind.Unknown
            ? inferredKind
            : assignment.MemberKind;
        var isValid = assignment.CollectionKind switch
        {
            MediaItemKind.MusicAlbum => memberKind == MediaItemKind.Music,
            MediaItemKind.AudioBookSeries => memberKind == MediaItemKind.AudioBook,
            MediaItemKind.Radio => memberKind == MediaItemKind.RadioEpisode,
            MediaItemKind.MovieSeries => memberKind == MediaItemKind.Movie,
            MediaItemKind.TvSeries => memberKind is MediaItemKind.TvEpisode or MediaItemKind.TvSeason,
            _ => false
        };
        if (!isValid)
        {
            throw new ArgumentException(
                $"Member kind '{memberKind}' cannot be assigned to collection kind " +
                $"'{assignment.CollectionKind}'.",
                nameof(assignment));
        }

        return memberKind;
    }

    private static void ValidateCompositeAssignment(
        MediaCollectionAssignment assignment,
        MediaItemKind memberKind,
        IReadOnlyCollection<Guid> itemIds)
    {
        if (assignment.CollectionKind is not (
            MediaItemKind.MusicAlbum or
            MediaItemKind.AudioBookSeries or
            MediaItemKind.Radio or
            MediaItemKind.MovieSeries or
            MediaItemKind.TvSeries))
        {
            throw new ArgumentOutOfRangeException(
                nameof(assignment),
                assignment.CollectionKind,
                "Only collections that directly contain media or TV seasons can be assigned.");
        }

        if (itemIds.Count == 0)
        {
            throw new ArgumentException(
                "At least one media item is required for a collection assignment.",
                nameof(assignment));
        }

        ValidateOptionalTargetId(
            assignment.ExistingCollectionId,
            nameof(assignment.ExistingCollectionId));
        ValidateOptionalTargetId(
            assignment.ExistingSeasonId,
            nameof(assignment.ExistingSeasonId));

        if (assignment.RemoveFromCollection)
        {
            if (assignment.ExistingCollectionId is not null ||
                assignment.NewCollectionName is not null ||
                assignment.ExistingSeasonId is not null ||
                assignment.NewSeasonName is not null ||
                assignment.NewSeasonIndexNumber is not null)
            {
                throw new ArgumentException(
                    "A removal assignment cannot also specify a target collection.",
                    nameof(assignment));
            }

            return;
        }

        var usesExistingCollection = assignment.ExistingCollectionId is not null;
        var createsCollection = assignment.NewCollectionName is not null;
        if (usesExistingCollection == createsCollection)
        {
            throw new ArgumentException(
                "Specify exactly one existing or new target collection.",
                nameof(assignment));
        }

        if (createsCollection)
        {
            _ = NormalizeName(assignment.NewCollectionName!);
        }

        if (assignment.CollectionKind != MediaItemKind.TvSeries ||
            memberKind == MediaItemKind.TvSeason)
        {
            if (assignment.ExistingSeasonId is not null ||
                assignment.NewSeasonName is not null ||
                assignment.NewSeasonIndexNumber is not null)
            {
                throw new ArgumentException(
                    "Only TV episode assignments can specify a season target.",
                    nameof(assignment));
            }

            return;
        }

        var usesExistingSeason = assignment.ExistingSeasonId is not null;
        var createsSeason = assignment.NewSeasonName is not null;
        if (usesExistingSeason && createsSeason)
        {
            throw new ArgumentException(
                "Specify at most one existing or new TV season.",
                nameof(assignment));
        }

        if (usesExistingSeason && createsCollection)
        {
            throw new ArgumentException(
                "An existing TV season cannot be assigned to a newly created series.",
                nameof(assignment));
        }

        if (createsSeason)
        {
            _ = NormalizeName(assignment.NewSeasonName!);
            ValidateSeasonIndexNumber(
                assignment.NewSeasonIndexNumber,
                nameof(assignment));
        }
        else if (assignment.NewSeasonIndexNumber is not null)
        {
            throw new ArgumentException(
                "A season number can only be specified when creating a season.",
                nameof(assignment));
        }
    }

    private static void ValidateCollectionKind(MediaItemKind kind)
    {
        if (!IsCollectionKind(kind))
        {
            throw new ArgumentOutOfRangeException(
                nameof(kind),
                kind,
                "Only persisted audio and video collection kinds are supported.");
        }
    }

    private static bool IsCollectionKind(MediaItemKind kind)
    {
        return CollectionKinds.Contains(kind);
    }

    private static void ValidateWritableCollectionKind(MediaItemKind kind)
    {
        if (!IsCollectionKind(kind))
        {
            throw new ArgumentOutOfRangeException(
                nameof(kind),
                kind,
                "Only persisted audio and video collection kinds can be created.");
        }
    }

    private static Guid[] ValidateAssignmentIds(
        IReadOnlyCollection<Guid> itemIds,
        string parameterName)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var distinctIds = new HashSet<Guid>();
        foreach (var itemId in itemIds)
        {
            if (itemId == Guid.Empty || !distinctIds.Add(itemId))
            {
                throw new ArgumentException(
                    "Assignments require distinct, non-empty item ids.",
                    parameterName);
            }
        }

        return distinctIds.ToArray();
    }

    private static void ValidateOptionalTargetId(Guid? targetId, string parameterName)
    {
        if (targetId == Guid.Empty)
        {
            throw new ArgumentException(
                "A collection id must be non-empty when supplied.",
                parameterName);
        }
    }

    private static void ValidateSeasonIndexNumber(
        int? indexNumber,
        string parameterName)
    {
        if (indexNumber is < 0 or > 9999)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                indexNumber,
                "A TV season number must be between 0 and 9999.");
        }
    }

    private static void EnsureAllTargetsFound(
        IReadOnlyCollection<Guid> requestedIds,
        IEnumerable<Guid> foundIds,
        string targetDescription)
    {
        var found = foundIds.ToHashSet();
        if (found.Count == requestedIds.Count)
        {
            return;
        }

        var missing = requestedIds.Where(id => !found.Contains(id));
        throw new InvalidOperationException(
            $"The following {targetDescription} targets were missing or had the wrong type: " +
            string.Join(", ", missing));
    }

    private async Task<TResult> ExecuteTransactionAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken)
    {
        if (context.HasPendingChanges)
        {
            throw new InvalidOperationException(
                "Pending database changes must be saved before media collections can be changed.");
        }

        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "collection_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, cancellationToken);
        try
        {
            var result = await operation(cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
            if (owned is not null) await transaction.CommitAsync(cancellationToken);
            else await transaction.ReleaseSavepointAsync(savepoint, cancellationToken);
            return result;
        }
        catch
        {
            if (owned is not null) await transaction.RollbackAsync(CancellationToken.None);
            else
            {
                await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
                await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
            }
            throw;
        }
        finally { context.ChangeTracker.Clear(); }
    }

    private static string NormalizeName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return name.Trim();
    }

    private static string NormalizeSortName(string name)
    {
        return name.ToUpperInvariant();
    }

    private static string? NormalizeOptionalText(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private readonly record struct CollectionCountRow(Guid CollectionId, int Count);


    private readonly record struct CollectionCounts(
        int ItemCount = 0,
        int ChildCollectionCount = 0);

    private readonly record struct CollectionPlaybackState(
        int PlayedItemCount = 0,
        int UnplayedItemCount = 0,
        bool IsFavorite = false);

    private readonly record struct CollectionPlaybackCountRow(
        Guid CollectionId,
        int PlayedItemCount);
}

