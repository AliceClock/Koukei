using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed partial class MediaLibraryService(KoukeiDbContext context)
{
    private static readonly MediaItemKind[] PlayableAudioKinds =
    [
        MediaItemKind.Generic,
        MediaItemKind.Audio,
        MediaItemKind.AudioRecording,
        MediaItemKind.Music,
        MediaItemKind.AudioBook,
        MediaItemKind.RadioEpisode
    ];

    private static readonly MediaItemKind[] PlayableVideoKinds =
    [
        MediaItemKind.Video,
        MediaItemKind.VideoRecording,
        MediaItemKind.Movie,
        MediaItemKind.TvEpisode,
        MediaItemKind.MusicVideo
    ];

    public Task<PagedResult<MediaLibraryCard>> SearchAsync(MediaLibraryQuery query, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => SearchCoreAsync(query, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<MediaLibraryPlaybackItem>> GetPlaybackItemsAsync(MediaLibraryQuery query, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => GetPlaybackItemsCoreAsync(query, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<MediaLibraryCard>> GetSimilarAsync(Guid itemId, int take = 12, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => GetSimilarCoreAsync(itemId, take, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<MediaLibraryKindSummary>> GetKindSummariesAsync(IReadOnlyCollection<MediaItemKind> kinds, int thumbnailLimit = 4, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => GetKindSummariesCoreAsync(kinds, thumbnailLimit, cancellationToken), cancellationToken);

    public Task<MediaItem?> GetAsync(Guid id, bool includeDetails = true, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => GetCoreAsync(id, includeDetails, cancellationToken), cancellationToken);

    private async Task<PagedResult<MediaLibraryCard>> SearchCoreAsync(
        MediaLibraryQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var cursor = MediaLibraryCursor.Read(query);
        var skip = cursor?.Offset ?? 0;
        var take = Math.Clamp(query.Take, 1, 500);
        var items = ApplyQuery(context.MediaItems.AsNoTracking(), query);
        var totalCount = cursor?.Total ?? await ApplyQuery(context.MediaItems.AsNoTracking(), query,
            useSetBasedVisibility: true).CountAsync(cancellationToken);
        if (totalCount == 0)
            return new PagedResult<MediaLibraryCard> { Items = [], TotalCount = 0, Skip = skip, Take = take };
        if (cursor is not null) items = cursor.Apply(items, query);
        // Resolve page keys once. Split includes must not repeat the full filter/sort
        // against the entire library for every collection navigation.
        var page = await ApplySort(items, query.SortField, query.SortDirection)
            .Take(take + 1)
            .Select(item => new MediaLibraryPageKey(item.Id, item.Name,
                item.ForcedSortName ?? item.SortName ?? item.Name, item.ProductionYear, item.DateCreated,
                query.SortField == MediaLibrarySortField.LastModified ? item.Versions.SelectMany(version => version.Parts).Select(part => part.File).Max(file => file.FileModifiedAt) : null,
                query.SortField == MediaLibrarySortField.CommunityRating ? item.Ratings.Max(rating => (double?)rating.Value)
                    : query.SortField == MediaLibrarySortField.Duration ? item.Versions.SelectMany(version => version.Parts).SelectMany(part => part.File.MediaStreams).Max(stream => stream.Duration) : null))
            .ToListAsync(cancellationToken);

        var hasMore = page.Count > take;
        if (hasMore) page.RemoveAt(page.Count - 1);
        var pageIds = page.Select(item => item.Id).ToArray();
        var cards = await new MediaLibraryCardQuery(context).ReadAsync(pageIds, cancellationToken, query.MediaClass);
        return new PagedResult<MediaLibraryCard>
        {
            NextCursor = hasMore ? MediaLibraryCursor.Create(query, page[^1], totalCount, skip + page.Count) : null,
            Items = cards,
            TotalCount = totalCount,
            Skip = skip,
            Take = take
        };
    }

    public async Task<IReadOnlyList<MediaGenreFacet>> GetGenreFacetsAsync(
        MediaLibraryQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        return await ApplyQuery(context.MediaItems.AsNoTracking(), query, includeGenreFilter: false)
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
        MediaLibraryQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        return await ApplyQuery(context.MediaItems.AsNoTracking(), query, includeTagFilter: false)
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

    private async Task<IReadOnlyList<MediaLibraryPlaybackItem>> GetPlaybackItemsCoreAsync(
        MediaLibraryQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var items = await ApplyQuery(context.MediaItems.AsNoTracking(), query)
            .Include(item => item.RelatedPeople).ThenInclude(link => link.Person)
            .Include(item => item.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File).ThenInclude(file => file.MediaStreams)
            .Include(item => item.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File).ThenInclude(file => file.AttachmentLinks).ThenInclude(link => link.AttachmentFile)
            .Include(item => item.Images).ThenInclude(image => image.MediaFile)
            .Include(item => item.Artwork).ThenInclude(image => image.Asset)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        return items.Select(item => ToPlaybackItem(item, mediaClass: query.MediaClass)).Where(item => item is not null).Cast<MediaLibraryPlaybackItem>().ToList();
    }

    private async Task<IReadOnlyList<MediaLibraryCard>> GetSimilarCoreAsync(
        Guid itemId,
        int take = 12,
        CancellationToken cancellationToken = default)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("A media item id is required.", nameof(itemId));
        }

        var source = await ReadSimilaritySourceAsync(itemId, cancellationToken);
        if (source is null)
        {
            return [];
        }

        var representativeId = source.Kind is MediaItemKind.TvEpisode or MediaItemKind.TvSeason
            ? source.RootId ?? source.ParentId ?? source.Id
            : source.Id;
        if (representativeId != source.Id)
        {
            source = await ReadSimilaritySourceAsync(representativeId, cancellationToken) ?? source;
        }

        var candidateKind = source.Kind switch
        {
            MediaItemKind.Movie => MediaItemKind.Movie,
            MediaItemKind.MovieSeries => MediaItemKind.MovieSeries,
            _ => MediaItemKind.TvSeries
        };
        var libraryIds = await context.LibraryMemberships
            .Where(link => link.ItemId == itemId || link.ItemId == source.Id)
            .Select(link => link.LibraryId).Distinct().ToArrayAsync(cancellationToken);

        if (libraryIds.Length == 0)
        {
            return [];
        }

        var sourceHierarchy = new[] { source.Id, source.ParentId, source.RootId }
            .Where(id => id is not null && id != Guid.Empty)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        var sourceTerms = await context.ItemGenres.Where(link => link.ItemId == source.Id)
            .Select(link => new { IsGenre = true, Id = link.GenreId })
            .Concat(context.ItemTags.Where(link => link.ItemId == source.Id)
                .Select(link => new { IsGenre = false, Id = link.TagId }))
            .ToListAsync(cancellationToken);
        var sourceGenres = sourceTerms.Where(term => term.IsGenre).Select(term => term.Id).ToArray();
        var sourceTags = sourceTerms.Where(term => !term.IsGenre).Select(term => term.Id).ToArray();
        var rankedIds = await SimilarityCandidateQuery.ReadAsync(context, candidateKind, sourceHierarchy, libraryIds,
            sourceGenres, sourceTags, source.ProductionYear, source.Name, take, cancellationToken);
        return await GetCardsAsync(rankedIds, cancellationToken);
    }

    internal Task<IReadOnlyList<MediaLibraryCard>> GetCardsAsync(IReadOnlyList<Guid> ids, CancellationToken token) =>
        new MediaLibraryCardQuery(context).ReadAsync(ids, token);

    private sealed record SimilaritySource(Guid Id, string Name, MediaItemKind Kind, int? ProductionYear, Guid? ParentId, Guid? RootId);

    private Task<SimilaritySource?> ReadSimilaritySourceAsync(Guid id, CancellationToken token) =>
        context.MediaItems.IgnoreAutoIncludes().AsNoTracking().Where(item => item.Id == id)
            .Select(item => new SimilaritySource(item.Id, item.Name, EF.Property<MediaItemKind>(item, "ItemKind"), item.ProductionYear,
                item.Membership == null ? null : (Guid?)item.Membership.ParentId,
                item.Ancestry == null ? null : item.Ancestry.RootId))
            .SingleOrDefaultAsync(token);
    private async Task<IReadOnlyList<MediaLibraryKindSummary>> GetKindSummariesCoreAsync(
        IReadOnlyCollection<MediaItemKind> kinds,
        int thumbnailLimit = 4,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kinds);

        var requestedKinds = kinds.Distinct().ToArray();
        if (requestedKinds.Length == 0)
        {
            return [];
        }

        var counts = await context.MediaItems
            .AsNoTracking()
            .Where(item => (!item.Versions.SelectMany(version => version.Parts).Select(part => part.File).Any() ||
                    item.Versions.SelectMany(version => version.Parts).Select(part => part.File).Any(file => file.Availability != MediaFileAvailability.Excluded)) &&
                requestedKinds.Contains(EF.Property<MediaItemKind>(item, "ItemKind")))
            .GroupBy(item => EF.Property<MediaItemKind>(item, "ItemKind"))
            .Select(group => new
            {
                Kind = group.Key,
                ItemCount = group.Count()
            })
            .ToDictionaryAsync(row => row.Kind, row => row.ItemCount, cancellationToken);

        var cappedThumbnailLimit = Math.Clamp(thumbnailLimit, 0, 4);
        var covers = await new ArtworkCoverQuery(context).CategoriesAsync(requestedKinds, cappedThumbnailLimit, cancellationToken);
        var summaries = new List<MediaLibraryKindSummary>(requestedKinds.Length);
        foreach (var kind in requestedKinds)
        {
            IReadOnlyList<string> thumbnailPaths = covers.TryGetValue(((int)kind).ToString(System.Globalization.CultureInfo.InvariantCulture), out var paths)
                ? paths : [];
            summaries.Add(new MediaLibraryKindSummary
            {
                Kind = kind,
                ItemCount = counts.GetValueOrDefault(kind),
                ThumbnailPaths = thumbnailPaths
            });
        }

        return summaries;
    }

    private Task<MediaItem?> GetCoreAsync(
        Guid id,
        bool includeDetails = true,
        CancellationToken cancellationToken = default)
    {
        var query = includeDetails ? IncludeDetails(context.MediaItems.AsNoTracking()) : context.MediaItems.AsNoTracking();
        return query.AsSplitQuery().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
    }

    internal bool HasTransaction => context.Database.CurrentTransaction is not null;

    private sealed record ReclassificationRevision(Guid Id, long Revision);
    public async Task<IReadOnlyDictionary<Guid, long>> ReadReclassificationRevisionsAsync(
        IReadOnlyCollection<Guid> itemIds, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var json = System.Text.Json.JsonSerializer.Serialize(itemIds.Distinct().Select(id => id.ToString().ToUpperInvariant()));
        var rows = await context.Database.SqlQuery<ReclassificationRevision>($"""
            WITH RECURSIVE selected(Id) AS (SELECT value FROM json_each({json})),
            seeds(Id) AS (
                SELECT Id FROM selected
                UNION SELECT r.SourceId FROM MediaRelations r JOIN selected s ON r.TargetId = s.Id
                UNION SELECT r.TargetId FROM MediaRelations r JOIN selected s ON r.SourceId = s.Id
                UNION SELECT r.OwnerItemId FROM MediaRelatedVideos r JOIN selected s ON r.VideoItemId = s.Id
                UNION SELECT r.VideoItemId FROM MediaRelatedVideos r JOIN selected s ON r.OwnerItemId = s.Id
            ), affected(Id) AS (
                SELECT Id FROM seeds UNION SELECT edge.ParentId FROM MediaMembership edge JOIN affected a ON edge.ChildId = a.Id
            ) SELECT item.Id, item.Revision FROM MediaItems item JOIN affected a ON item.Id = a.Id
            """).ToListAsync(token);
        return rows.ToDictionary(row => row.Id, row => row.Revision);
    }

    private async Task PruneRelatedVideosAsync(Guid itemId, CancellationToken token)
    {
        var links = await context.MediaRelatedVideos.AsNoTracking()
            .Where(link => link.VideoItemId == itemId || link.OwnerItemId == itemId)
            .Select(link => new { link.VideoItemId, link.OwnerItemId,
                VideoKind = EF.Property<MediaItemKind>(link.VideoItem, "ItemKind"),
                OwnerKind = EF.Property<MediaItemKind>(link.OwnerItem, "ItemKind") }).ToListAsync(token);
        var invalid = links.Where(link => link.VideoKind is not (MediaItemKind.Video or MediaItemKind.VideoRecording) ||
            link.OwnerKind is not (MediaItemKind.Movie or MediaItemKind.TvSeason)).ToArray();
        if (invalid.Length == 0) return;
        var videoIds = invalid.Select(link => link.VideoItemId).ToArray();
        await context.MediaRelatedVideos.Where(link => videoIds.Contains(link.VideoItemId)).ExecuteDeleteAsync(token);
        var ids = invalid.SelectMany(link => new[] { link.VideoItemId, link.OwnerItemId }).Distinct().ToArray();
        var now = DateTimeOffset.UtcNow;
        await context.MediaItems.Where(item => ids.Contains(item.Id)).ExecuteUpdateAsync(setters =>
            setters.SetProperty(item => item.Revision, item => item.Revision + 1).SetProperty(item => item.DateLastSaved, now), token);
    }

    public async Task<bool> ReclassifyAsync(
        IReadOnlyList<MediaLibraryKindAssignment> assignments,
        IReadOnlyDictionary<Guid, long> expectedRevisions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(expectedRevisions);
        var expected = expectedRevisions.ToDictionary(x => x.Key, x => x.Value);
        if (assignments.Count == 0)
        {
            return false;
        }

        var assignmentsById = new Dictionary<Guid, MediaItemKind>(assignments.Count);
        foreach (var assignment in assignments)
        {
            ArgumentNullException.ThrowIfNull(assignment);
            if (assignment.ItemId == Guid.Empty ||
                !assignmentsById.TryAdd(assignment.ItemId, assignment.Kind))
            {
                throw new ArgumentException(
                    "Reclassification assignments require distinct, non-empty media item ids.",
                    nameof(assignments));
            }

            if (!IsPlayableKind(assignment.Kind))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(assignments),
                    assignment.Kind,
                    "Only playable audio and video categories can be assigned.");
            }
        }

        if (context.HasPendingChanges)
        {
            throw new InvalidOperationException(
                "Pending database changes must be saved before media items can be reclassified.");
        }

        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "reclassify_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, cancellationToken);
        try
        {
            var itemIds = assignmentsById.Keys.ToArray();
            var existingItems = await context.MediaItems
                .AsNoTracking()
                .Where(item => itemIds.Contains(item.Id))
                .Select(item => new ItemKindRow(
                    item.Id,
                    EF.Property<MediaItemKind>(item, "ItemKind")))
                .ToListAsync(cancellationToken);
            if (existingItems.Count != assignmentsById.Count)
            {
                var foundIds = existingItems.Select(item => item.Id).ToHashSet();
                var missingIds = assignmentsById.Keys.Where(id => !foundIds.Contains(id));
                throw new InvalidOperationException(
                    $"Media reclassification targets were not found: {string.Join(", ", missingIds)}");
            }

            var affected = await ReadReclassificationRevisionsAsync(itemIds, cancellationToken);
            foreach (var pair in affected)
                if (!expected.TryGetValue(pair.Key, out var revision) || revision <= 0 || revision != pair.Value)
                    throw new DbUpdateConcurrencyException("Media or its relations changed after they were read.");

            foreach (var existingItem in existingItems)
            {
                var targetKind = assignmentsById[existingItem.Id];
                if (targetKind == MediaItemKind.Music && existingItem.Kind != targetKind)
                    throw new InvalidOperationException(MusicAlbumRules.Required);
                if (GetPlayableFamily(existingItem.Kind) != GetPlayableFamily(targetKind))
                {
                    throw new InvalidOperationException(
                        $"Media item '{existingItem.Id}' cannot be moved from " +
                        $"'{existingItem.Kind}' to the '{targetKind}' media family.");
                }
            }

            foreach (var existingItem in existingItems)
            {
                var targetKind = assignmentsById[existingItem.Id];
                if (existingItem.Kind == targetKind)
                {
                    continue;
                }

                // Related members in this same batch may already have touched this version.
                // The original snapshot was checked before any write in this transaction.
                var currentRevision = await context.MediaItems.Where(item => item.Id == existingItem.Id)
                    .Select(item => item.Revision).SingleAsync(cancellationToken);
                var rowsChanged = await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "MediaItems"
                    SET "ItemKind" = {(int)targetKind},
                        "Revision" = "Revision" + 1,
                        "DateLastSaved" = {DateTimeOffset.UtcNow},
                        "ParentIndexNumber" = NULL,
                        "AlbumTitle" = CASE
                            WHEN "ItemKind" = 12 AND EXISTS (SELECT 1 FROM MediaMembership WHERE ChildId = MediaItems.Id) THEN NULL
                            ELSE "AlbumTitle"
                        END,
                        "AudioBookReleaseDate" = NULL,
                        "VolumeNumber" = NULL,
                        "RecordingDate" = NULL,
                        "MusicReleaseDate" = NULL,
                        "TrackNumber" = NULL,
                        "AirDate" = NULL,
                        "SeasonNumber" = NULL,
                        "EpisodeNumber" = NULL,
                        "EpisodeNumberText" = NULL,
                        "EpisodeType" = NULL,
                        "AirsBeforeSeasonNumber" = NULL,
                        "AirsBeforeEpisodeNumber" = NULL,
                        "AirsAfterSeasonNumber" = NULL,
                        "AirsAfterEpisodeNumber" = NULL,
                        "MoviePremiereDate" = NULL,
                        "TvEpisodePremiereDate" = NULL,
                        "VideoRecording_RecordingDate" = NULL
                    WHERE "Id" = {existingItem.Id} AND "ItemKind" = {(int)existingItem.Kind} AND "Revision" = {currentRevision}
                    """, cancellationToken);
                if (rowsChanged != 1)
                {
                    throw new DbUpdateConcurrencyException(
                        $"Media item '{existingItem.Id}' changed while being reclassified.");
                }
                await MediaMembershipWriter.SetAsync(context, existingItem.Id, null, cancellationToken);
                await new MediaRelationStore(context).PruneInvalidAsync(existingItem.Id, cancellationToken);
                await PruneRelatedVideosAsync(existingItem.Id, cancellationToken);
            }

            if (owned is not null) await transaction.CommitAsync(cancellationToken);
            else await transaction.ReleaseSavepointAsync(savepoint, cancellationToken);
            return existingItems.Any(item => item.Kind != assignmentsById[item.Id]);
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
        finally
        {
            context.ChangeTracker.Clear();
        }
    }

    private string ThumbnailDatabaseKey => context.Database.GetDbConnection().DataSource is "" or ":memory:"
        ? ":memory:" : Path.GetFullPath(context.Database.GetDbConnection().DataSource);

    public async Task<PreparedThumbnailWrite> PrepareThumbnailAsync(Guid itemId, string? path, CancellationToken token = default)
    {
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before preparing a thumbnail.");
        if (context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Prepare thumbnail file facts before opening the write transaction.");
        long revision;
        Guid databaseId;
        ThumbnailWriteSnapshot? thumbnail;
        ArtworkInventoryConfirmation? confirmation = null;
        await using (var snapshot = await context.Database.BeginTransactionAsync(token))
        {
            revision = await context.MediaItems.IgnoreAutoIncludes().AsNoTracking().Where(x => x.Id == itemId)
                .Select(x => (long?)x.Revision).SingleOrDefaultAsync(token)
                ?? throw new InvalidOperationException($"Item '{itemId}' does not exist.");
            databaseId = await context.DatabaseIdentities.AsNoTracking().Select(x => x.OriginId).SingleAsync(token);
            thumbnail = await ReadThumbnailSnapshotAsync(itemId, token);
            if (thumbnail?.IsUserSelected != true && !string.IsNullOrWhiteSpace(path))
                confirmation = await new ArtworkInventoryPreparation(context).ReadConfirmationAsync(Path.GetFullPath(path.Trim()), token);
            await snapshot.CommitAsync(token);
        }
        token.ThrowIfCancellationRequested();
        return new(itemId, revision, ThumbnailDatabaseKey, databaseId, thumbnail, confirmation?.Observe());
    }

    private Task<ThumbnailWriteSnapshot?> ReadThumbnailSnapshotAsync(Guid itemId, CancellationToken token) =>
        context.LinkedImages.AsNoTracking().Where(x => x.ItemId == itemId && x.ImageType == LinkedImageType.Thumb && x.ImageIndex == 0)
            .Select(x => new ThumbnailWriteSnapshot(x.Id, x.MediaFileId, x.IsUserSelected, x.DateModified)).SingleOrDefaultAsync(token);

    public async Task<MediaFile?> RegisterThumbnailAsync(Guid itemId, string? path, CancellationToken cancellationToken = default) =>
        await SavePreparedThumbnailAsync(await PrepareThumbnailAsync(itemId, path, cancellationToken), cancellationToken);

    public async Task<MediaFile?> SavePreparedThumbnailAsync(PreparedThumbnailWrite prepared, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        var itemId = prepared.ItemId;
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before registering a thumbnail.");
        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "thumbnail_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, cancellationToken);
        try
        {
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            if (!comparer.Equals(ThumbnailDatabaseKey, prepared.DatabaseKey) || prepared.DatabaseId !=
                await context.DatabaseIdentities.AsNoTracking().Select(x => x.OriginId).SingleAsync(cancellationToken))
                throw new InvalidOperationException("The thumbnail request belongs to another database.");
            var revision = await context.MediaItems.IgnoreAutoIncludes().AsNoTracking().Where(x => x.Id == itemId)
                .Select(x => (long?)x.Revision).SingleOrDefaultAsync(cancellationToken);
            if (revision != prepared.ExpectedRevision || await ReadThumbnailSnapshotAsync(itemId, cancellationToken) != prepared.Thumbnail)
                throw new DbUpdateConcurrencyException("The thumbnail target changed after preparation.");
            var manualThumbnail = await context.LinkedImages.AsNoTracking()
                .Include(image => image.MediaFile)
                .SingleOrDefaultAsync(image => image.ItemId == itemId && image.ImageType == LinkedImageType.Thumb &&
                    image.ImageIndex == 0 && image.IsUserSelected, cancellationToken);
            if (manualThumbnail is not null)
            {
                if (owned is not null) await transaction.CommitAsync(cancellationToken);
                else await transaction.ReleaseSavepointAsync(savepoint, cancellationToken);
                return manualThumbnail.MediaFile;
            }
            MediaFile? file = null;
            if (prepared.Artwork is { } artwork)
            {
                await new ArtworkInventoryPreparation(context).ValidateAsync(artwork, cancellationToken);
                file = await ArtworkMediaFileInventory.ResolvePreparedAsync(context, artwork.Observation, cancellationToken);
            }
            if (file is not null) await context.SaveChangesAsync(cancellationToken);
            await SetThumbnailFileCoreAsync(itemId, file?.Id, cancellationToken);
            if (owned is not null) await transaction.CommitAsync(cancellationToken);
            else await transaction.ReleaseSavepointAsync(savepoint, cancellationToken);
            return file;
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

    private async Task SetThumbnailFileCoreAsync(
        Guid itemId,
        Guid? mediaFileId,
        CancellationToken cancellationToken = default)
    {
        var item = await context.MediaItems.IgnoreAutoIncludes().AsNoTracking()
            .Where(entity => entity.Id == itemId)
            .Select(entity => new { entity.Id })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Item '{itemId}' does not exist.");

        var thumbnail = await context.LinkedImages.FirstOrDefaultAsync(
            image => image.ItemId == itemId &&
                image.ImageType == LinkedImageType.Thumb &&
                image.ImageIndex == 0,
            cancellationToken);

        if (thumbnail?.IsUserSelected == true) return;

        if (mediaFileId is null)
        {
            if (thumbnail is not null)
            {
                context.LinkedImages.Remove(thumbnail);
                await context.SaveChangesAsync(cancellationToken);
            }

            return;
        }

        var mediaFile = await context.MediaFiles
            .SingleOrDefaultAsync(file => file.Id == mediaFileId, cancellationToken)
            ?? throw new InvalidOperationException($"Media file '{mediaFileId}' does not exist.");


        if (thumbnail is null)
        {
            context.LinkedImages.Add(new LinkedImage
            {
                ItemId = itemId,
                ImageType = LinkedImageType.Thumb,
                ImageIndex = 0,
                MediaFileId = mediaFile.Id,
                MediaFile = mediaFile,
                SourceKind = MetadataImageSourceKind.LocalFile,
                DateModified = DateTimeOffset.UtcNow
            });
        }
        else
        {
            thumbnail.MediaFileId = mediaFile.Id;
            thumbnail.MediaFile = mediaFile;
            thumbnail.SourceKind = MetadataImageSourceKind.LocalFile;
            thumbnail.DateModified = DateTimeOffset.UtcNow;
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    private IQueryable<MediaItem> ApplyQuery(
        IQueryable<MediaItem> items,
        MediaLibraryQuery query,
        bool includeGenreFilter = true,
        bool includeTagFilter = true,
        bool useSetBasedVisibility = false)
    {
        PrimaryMediaCategories.Validate(query.PrimaryCategory);
        MediaContentForms.Validate(query.ContentForm);
        if (query.PrimaryCategory is { } primary) items = items.Where(i => i.PrimaryCategory == primary);
        if (query.ContentForm is { } form) items = items.Where(i => i.ContentForm == form);
        if (query.ContentForms is { } forms)
        {
            var included = ValidatedForms(forms);
            items = items.Where(i => i.ContentForm != null && included.Contains(i.ContentForm));
        }
        if (query.ExcludedContentForms is { } excludedForms)
        {
            var excluded = ValidatedForms(excludedForms);
            items = items.Where(i => i.ContentForm == null || !excluded.Contains(i.ContentForm));
        }
        if (query.WorksOnly)
            items = items.Where(i => i.Membership == null && (i.Versions.Any() ||
                context.MediaItems.Any(member => member.Ancestry!.RootId == i.Id && member.Versions.Any())));
        if (query.PlayableOnly) items = items.Where(i => i.Versions.Any());
        if (query.OnlyUnclassified) items = items.Where(i => i.PrimaryCategory == null && i.Versions.Any());
        if (query.MediaClass is { } medium) items = items.Where(i => i.Versions.Any(v => v.MediaClass == medium));
        if (!string.IsNullOrWhiteSpace(query.SearchText))
        {
            var matches = SqliteSearchIndex.MatchMedia(context, query.SearchText);
            items = items.Where(item => matches.Contains(item.Id));
        }

        if (query.Kinds is { } kinds)
        {
            var distinctKinds = kinds.Distinct().ToArray();
            items = items.Where(item => distinctKinds.Contains(EF.Property<MediaItemKind>(item, "ItemKind")));
        }
        else if (query.Kind is { } kind)
        {
            items = items.Where(item => EF.Property<MediaItemKind>(item, "ItemKind") == kind);
        }

        if (query.ParentId is { } parentId)
        {
            items = items.Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == parentId);
        }

        if (query.RootAncestorId is { } topParentId)
        {
            items = items.Where(item => (item.Ancestry == null ? (Guid?)null : item.Ancestry.RootId) == topParentId);
        }

        if (query.SourceType is { } sourceType)
        {
            items = items.Where(item => item.Versions.SelectMany(version => version.Parts).Select(part => part.File).Any(file => file.SourceType == sourceType));
        }

        if (query.LibraryId is { } libraryId)
        {
            items = items.Where(item => item.LibraryMemberships.Any(link => link.LibraryId == libraryId));
        }

        if (query.RootId is { } rootId)
        {
            items = items.Where(item => item.Versions.SelectMany(version => version.Parts).Select(part => part.File).Any(file => file.Discovery!.RootId == rootId));
        }

        if (query.OnlyUnmanaged)
        {
            items = items.Where(item => !item.LibraryMemberships.Any());
        }

        if (query.OnlyManaged)
        {
            items = items.Where(item => item.LibraryMemberships.Any());
        }

        if (query.TopLevelOnly)
        {
            items = items.Where(item => item.Membership == null);
        }

        if (query.RelatedVideoScope == MediaRelatedVideoScope.UnrelatedOnly)
        {
            items = items.Where(item => !context.MediaRelatedVideos.Any(relation => relation.VideoItemId == item.Id));
        }
        else if (query.RelatedVideoScope == MediaRelatedVideoScope.RelatedOnly)
        {
            items = items.Where(item => context.MediaRelatedVideos.Any(relation => relation.VideoItemId == item.Id));
        }

        if (query.OnlyFavorite)
        {
            items = items.Where(item => context.UserMediaStates.Any(state =>
                state.ItemId == item.Id && state.IsFavorite));
        }

        if (includeGenreFilter && !string.IsNullOrWhiteSpace(query.GenreName))
        {
            var genreName = query.GenreName.Trim();
            items = items.Where(item => item.Genres.Any(link => link.Genre.Name == genreName));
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
                items = items.Where(item =>
                    item.Tags.Any(link => tagNames.Contains(link.Tag.Name)));
            }
            else if (!string.IsNullOrWhiteSpace(query.TagName))
            {
                var tagName = query.TagName.Trim();
                items = items.Where(item => item.Tags.Any(link => link.Tag.Name == tagName));
            }
        }

        if (!string.IsNullOrWhiteSpace(query.NameInitial))
        {
            items = ApplyNameInitial(items, query.NameInitial);
        }

        if (query.Availability is { } availability)
        {
            var fileAvailability = (MediaFileAvailability)availability;
            items = items.Where(item => item.Versions.SelectMany(version => version.Parts).Select(part => part.File).Any(file => file.Availability == fileAvailability));
        }
        else if (useSetBasedVisibility)
        {
            // Count scans every candidate: build excluded ownership once. Page reads keep
            // correlated probes so a small page does not rescan the physical file inventory.
            var excludedOwners = context.VersionParts
                .Where(part => part.File.Availability == MediaFileAvailability.Excluded)
                .Select(part => part.Version.ItemId);
            var visibleOwners = context.VersionParts
                // Two ranges preserve every non-excluded value, including unknown states,
                // while allowing SQLite to seek the existing Availability index.
                .Where(part => (int)part.File.Availability < (int)MediaFileAvailability.Excluded ||
                    (int)part.File.Availability > (int)MediaFileAvailability.Excluded)
                .Select(part => part.Version.ItemId);
            items = items.Where(item => !excludedOwners.Contains(item.Id) || visibleOwners.Contains(item.Id));
        }
        else
        {
            items = items.Where(item => !item.Versions.SelectMany(version => version.Parts).Any() ||
                item.Versions.SelectMany(version => version.Parts).Any(part => part.File.Availability != MediaFileAvailability.Excluded));
        }

        if (!query.IncludeLocked)
        {
            items = items.Where(item => !item.IsLocked);
        }

        return items;
    }

    private static IQueryable<MediaItem> ApplyNameInitial(
        IQueryable<MediaItem> items,
        string initial)
    {
        var normalized = initial.Trim().ToUpperInvariant();
        if (normalized == "#")
        {
            return items.Where(item =>
                !(item.SortName ?? item.Name).StartsWith("A") &&
                !(item.SortName ?? item.Name).StartsWith("B") &&
                !(item.SortName ?? item.Name).StartsWith("C") &&
                !(item.SortName ?? item.Name).StartsWith("D") &&
                !(item.SortName ?? item.Name).StartsWith("E") &&
                !(item.SortName ?? item.Name).StartsWith("F") &&
                !(item.SortName ?? item.Name).StartsWith("G") &&
                !(item.SortName ?? item.Name).StartsWith("H") &&
                !(item.SortName ?? item.Name).StartsWith("I") &&
                !(item.SortName ?? item.Name).StartsWith("J") &&
                !(item.SortName ?? item.Name).StartsWith("K") &&
                !(item.SortName ?? item.Name).StartsWith("L") &&
                !(item.SortName ?? item.Name).StartsWith("M") &&
                !(item.SortName ?? item.Name).StartsWith("N") &&
                !(item.SortName ?? item.Name).StartsWith("O") &&
                !(item.SortName ?? item.Name).StartsWith("P") &&
                !(item.SortName ?? item.Name).StartsWith("Q") &&
                !(item.SortName ?? item.Name).StartsWith("R") &&
                !(item.SortName ?? item.Name).StartsWith("S") &&
                !(item.SortName ?? item.Name).StartsWith("T") &&
                !(item.SortName ?? item.Name).StartsWith("U") &&
                !(item.SortName ?? item.Name).StartsWith("V") &&
                !(item.SortName ?? item.Name).StartsWith("W") &&
                !(item.SortName ?? item.Name).StartsWith("X") &&
                !(item.SortName ?? item.Name).StartsWith("Y") &&
                !(item.SortName ?? item.Name).StartsWith("Z"));
        }

        return items.Where(item => (item.SortName ?? item.Name).StartsWith(normalized));
    }

    private static string[] ValidatedForms(IReadOnlyCollection<string> forms)
    {
        foreach (var form in forms) MediaContentForms.Validate(form);
        return forms.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static IOrderedQueryable<MediaItem> ApplySort(
        IQueryable<MediaItem> items,
        MediaLibrarySortField sortField,
        SortDirection sortDirection)
    {
        var descending = sortDirection == SortDirection.Descending;

        var orderedItems = sortField switch
        {
            MediaLibrarySortField.Name => descending
                ? items.OrderByDescending(item => item.Name)
                : items.OrderBy(item => item.Name),
            MediaLibrarySortField.SortName => descending
                ? items.OrderByDescending(item => item.ForcedSortName ?? item.SortName ?? item.Name)
                : items.OrderBy(item => item.ForcedSortName ?? item.SortName ?? item.Name),
            MediaLibrarySortField.ProductionYear => descending
                ? items.OrderByDescending(item => item.ProductionYear)
                : items.OrderBy(item => item.ProductionYear),
            MediaLibrarySortField.LastModified => descending
                ? items.OrderByDescending(item => item.Versions.SelectMany(version => version.Parts).Select(part => part.File).Max(file => (DateTimeOffset?)file.FileModifiedAt))
                : items.OrderBy(item => item.Versions.SelectMany(version => version.Parts).Select(part => part.File).Max(file => (DateTimeOffset?)file.FileModifiedAt)),
            MediaLibrarySortField.CommunityRating => descending
                ? items.OrderByDescending(item => item.Ratings.Max(rating => (double?)rating.Value))
                : items.OrderBy(item => item.Ratings.Max(rating => (double?)rating.Value)),
            MediaLibrarySortField.Duration => descending
                ? items.OrderByDescending(item => item.Versions.SelectMany(version => version.Parts).SelectMany(part => part.File.MediaStreams).Max(stream => stream.Duration))
                : items.OrderBy(item => item.Versions.SelectMany(version => version.Parts).SelectMany(part => part.File.MediaStreams).Max(stream => stream.Duration)),
            _ => descending
                ? items.OrderByDescending(item => item.DateCreated)
                : items.OrderBy(item => item.DateCreated)
        };

        return orderedItems.ThenBy(item => item.Id);
    }

    private static IQueryable<MediaItem> IncludeDetails(IQueryable<MediaItem> items)
    {
        return items
            .Include(item => item.Tags).ThenInclude(link => link.Tag)
            .Include(item => item.Genres).ThenInclude(link => link.Genre)
            .Include(item => item.RelatedPeople).ThenInclude(link => link.Person).ThenInclude(person => person.Images).ThenInclude(image => image.Asset)
            .Include(item => item.Studios).ThenInclude(link => link.Studio).ThenInclude(studio => studio.Images).ThenInclude(image => image.Asset)
            .Include(item => item.Ratings).ThenInclude(link => link.Rating)
            .Include(item => item.MetadataDocument!).ThenInclude(document => document.File)
            .Include(item => item.MetadataExternalIds)
            .Include(item => item.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File).ThenInclude(file => file.MediaStreams)
            .Include(item => item.RelatedPeople).ThenInclude(link => link.Person)
            .Include(item => item.Images).ThenInclude(image => image.MediaFile)
            .Include(item => item.Artwork).ThenInclude(image => image.Asset)
            .Include(item => item.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File).ThenInclude(file => file.AttachmentLinks).ThenInclude(link => link.AttachmentFile)
            .Include(item => item.Ancestry).ThenInclude(ancestry => ancestry!.Root)
            .Include(item => item.Membership).ThenInclude(membership => membership!.Parent)
            .Include(item => item.RelatedVideos).ThenInclude(relation => relation.VideoItem).ThenInclude(video => video.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File).ThenInclude(file => file.MediaStreams)
            .Include(item => item.RelatedVideos).ThenInclude(relation => relation.VideoItem).ThenInclude(video => video.Images).ThenInclude(image => image.MediaFile)
            .Include(item => item.RelatedVideos).ThenInclude(relation => relation.VideoItem).ThenInclude(video => video.Artwork).ThenInclude(image => image.Asset)
            .Include(item => item.RelatedVideoOwner!).ThenInclude(relation => relation.OwnerItem)
            .Include(item => item.LibraryMemberships);
    }

    private static MediaLibraryPlaybackItem? ToPlaybackItem(
        MediaItem item,
        IReadOnlyCollection<string>? requestedPaths = null, MediaType? mediaClass = null)
    {
        var version = MediaVersionSelection.Select(item, mediaClass);
        var selectedPart = MediaVersionSelection.Part(version);
        if (selectedPart is null) return null;
        var candidates = GetLinkedFiles(item)
            .Where(file => file.Availability is MediaFileAvailability.Available or MediaFileAvailability.Unmanaged &&
                (requestedPaths is null || requestedPaths.Contains(file.NormalizedPath)))
            .ToList();
        var file = candidates.FirstOrDefault(candidate => candidate.Id == selectedPart.FileId);
        if (file is null) return null;
        var part = selectedPart;
        var audio = item as Koukei.Data.Entities.Audio.Audio;
        return new MediaLibraryPlaybackItem
        {
            MediaItemId = item.Id,
            MediaFileId = file.Id,
            VersionId = part.VersionId,
            VersionPartId = part.Id,
            Name = item.Name,
            Path = file.Path,
            Attachments = file.AttachmentLinks
                .Where(attachment => attachment.AttachmentFile.Availability is
                    MediaFileAvailability.Available or MediaFileAvailability.Unmanaged)
                .OrderBy(attachment => attachment.SortOrder)
                .ThenBy(attachment => attachment.Id)
                .Select(ToPlaybackAttachment)
                .ToList(),
            DateCreated = item.DateCreated,
            DurationSeconds = file.MediaStreams
                .Where(stream => stream.Duration > 0)
                .OrderBy(stream => stream.StreamIndex)
                .Select(stream => stream.Duration)
                .FirstOrDefault(),
            Kind = item.Kind,
            MediaClass = version!.MediaClass,
            LibraryId = item.LibraryMemberships.Count == 1 ? item.LibraryMemberships.Single().LibraryId : null,
            RootId = file.Discovery?.RootId,
            Availability = (MediaItemAvailability)file.Availability,
            Artist = MediaCreditProjection.Artist(item),
            Album = audio?.AlbumTitle,
            ThumbnailPath = item.GetThumbnailPath()
        };
    }

    private static MediaFileAttachment ToPlaybackAttachment(FileAttachment link) => new()
    {
        Id = link.AttachmentFileId,
        AttachmentLinkId = link.Id,
        OwnerFileId = link.OwnerFileId,
        Role = link.Role,
        Path = link.AttachmentFile.Path,
        FileSize = link.AttachmentFile.FileSize,
        FileModifiedAt = link.AttachmentFile.FileModifiedAt,
        Availability = link.AttachmentFile.Availability
    };

    private static IReadOnlyList<MediaFile> GetLinkedFiles(MediaItem item) => item.Versions
        .SelectMany(version => version.Parts).Select(part => part.File).DistinctBy(file => file.Id).ToList();

    private static bool IsPlayableKind(MediaItemKind kind)
    {
        return PlayableAudioKinds.Contains(kind) || PlayableVideoKinds.Contains(kind);
    }

    private static MediaFamily GetPlayableFamily(MediaItemKind kind)
    {
        if (PlayableAudioKinds.Contains(kind))
        {
            return MediaFamily.Audio;
        }

        if (PlayableVideoKinds.Contains(kind))
        {
            return MediaFamily.Video;
        }

        return MediaFamily.Unknown;
    }

    private readonly record struct ItemKindRow(
        Guid Id,
        MediaItemKind Kind);

    private enum MediaFamily
    {
        Unknown = 0,
        Audio = 1,
        Video = 2
    }
}
