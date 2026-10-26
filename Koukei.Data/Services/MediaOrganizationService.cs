using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Audio.Radio;
using Koukei.Data.Entities.Video;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Koukei.Data.Services;

internal sealed class MediaOrganizationService(KoukeiDbContext context)
{
    internal bool HasTransaction => context.Database.CurrentTransaction is not null;

    // A borrowed transaction remains owned by its caller. Savepoints isolate this
    // operation without committing or rolling back work saved before it began.
    private sealed class OrganizationWriteTransaction(
        IDbContextTransaction transaction, bool ownsTransaction, string savepoint) : IAsyncDisposable
    {
        public static async Task<OrganizationWriteTransaction> CreateAsync(
            KoukeiDbContext db, CancellationToken token)
        {
            var existing = db.Database.CurrentTransaction;
            if (existing is null)
                return new(await db.Database.BeginTransactionAsync(token), true, string.Empty);
            var savepoint = "organization_" + Guid.NewGuid().ToString("N");
            await existing.CreateSavepointAsync(savepoint, token);
            return new(existing, false, savepoint);
        }

        public Task CommitAsync(CancellationToken token) => ownsTransaction
            ? transaction.CommitAsync(token)
            : transaction.ReleaseSavepointAsync(savepoint, token);

        public async Task RollbackAsync(CancellationToken token)
        {
            if (ownsTransaction) await transaction.RollbackAsync(token);
            else
            {
                await transaction.RollbackToSavepointAsync(savepoint, token);
                await transaction.ReleaseSavepointAsync(savepoint, token);
            }
        }

        public ValueTask DisposeAsync() => ownsTransaction
            ? transaction.DisposeAsync()
            : ValueTask.CompletedTask;
    }

    private const int MaximumInboxPageSize = 500;
    private const int MaximumTargetPageSize = 500;
    private const int MaximumSuggestionInputPageSize = 500;

    private static readonly MediaItemKind[] AudioKinds =
    [
        MediaItemKind.Generic,
        MediaItemKind.Audio,
        MediaItemKind.AudioRecording,
        MediaItemKind.Music,
        MediaItemKind.AudioBook,
        MediaItemKind.RadioEpisode
    ];

    private static readonly MediaItemKind[] VideoKinds =
    [
        MediaItemKind.Video,
        MediaItemKind.VideoRecording,
        MediaItemKind.Movie,
        MediaItemKind.TvEpisode,
        MediaItemKind.MusicVideo
    ];

    private static readonly MediaItemKind[] GroupableKinds =
    [
        MediaItemKind.Music,
        MediaItemKind.AudioBook,
        MediaItemKind.RadioEpisode,
        MediaItemKind.Movie,
        MediaItemKind.TvEpisode
    ];

    private static readonly MediaItemKind[] CollectionKinds =
    [
        MediaItemKind.MusicAlbum,
        MediaItemKind.AudioBookSeries,
        MediaItemKind.Radio,
        MediaItemKind.MovieSeries,
        MediaItemKind.TvSeries,
        MediaItemKind.TvSeason
    ];

    private static readonly JsonSerializerOptions SnapshotJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly DateTimeOffsetToBinaryConverter DateTimeOffsetBinaryConverter = new();

    public async Task<MediaOrganizationInboxItem?> GetItemAsync(
        Guid itemId,
        CancellationToken cancellationToken = default)
    {
        var exists = await BuildAllPlayableQuery()
            .AnyAsync(item => item.Id == itemId, cancellationToken);
        if (!exists)
        {
            return null;
        }

        var items = await LoadInboxItemsAsync([itemId], includeEvidenceDetails: false, cancellationToken);
        return items.GetValueOrDefault(itemId);
    }

    public async Task<MediaOrganizationInboxSummary> GetInboxSummaryAsync(
        MediaOrganizationQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        query ??= new MediaOrganizationQuery();
        var items = ApplyInboxQuery(BuildInboxSourceQuery(query), query);
        var rows = await items
            .Select(item => new InboxSummaryRow(
                item.Id,
                EF.Property<MediaItemKind>(item, "ItemKind"),
                item.PrimaryCategory,
                item.Versions.OrderByDescending(v => v.IsDefault).ThenBy(v => v.Id).Select(v => (MediaType?)v.MediaClass).FirstOrDefault(),
                (item.Membership == null ? (Guid?)null : item.Membership.ParentId),
                (item.Ancestry == null ? (Guid?)null : item.Ancestry.RootId)))
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return new MediaOrganizationInboxSummary();
        }

        var ids = rows.Select(row => row.Id).ToArray();
        var bestConfidence = await context.MediaOrganizationSuggestions
            .AsNoTracking()
            .Where(suggestion => ids.Contains(suggestion.ItemId))
            .GroupBy(suggestion => suggestion.ItemId)
            .Select(group => new
            {
                ItemId = group.Key,
                Confidence = group.Max(suggestion => suggestion.Confidence)
            })
            .ToDictionaryAsync(row => row.ItemId, row => row.Confidence, cancellationToken);
        var structureConflicts = await GetStructureConflictIdsAsync(ids, cancellationToken);

        var familyCounts = rows
            .GroupBy(row => row.MediaClass == MediaType.Audio ? MediaOrganizationFamily.Audio :
                row.MediaClass == MediaType.Video ? MediaOrganizationFamily.Video : GetFamily(row.Kind))
            .ToDictionary(group => group.Key, group => group.Count());
        var kindCounts = rows
            .GroupBy(row => row.Kind)
            .ToDictionary(group => group.Key, group => group.Count());
        var confidenceCounts = rows
            .GroupBy(row => bestConfidence.GetValueOrDefault(row.Id, MediaOrganizationConfidence.None))
            .ToDictionary(group => group.Key, group => group.Count());
        var issueCounts = Enum.GetValues<MediaOrganizationIssueKind>()
            .ToDictionary(
                issue => issue,
                issue => rows.Count(row => GetIssues(
                    row.Kind,
                    row.PrimaryCategory,
                    row.ParentId,
                    structureConflicts.Contains(row.Id)).Contains(issue)));

        return new MediaOrganizationInboxSummary
        {
            TotalCount = rows.Count,
            FamilyCounts = familyCounts,
            KindCounts = kindCounts,
            ConfidenceCounts = confidenceCounts,
            IssueCounts = issueCounts
        };
    }

    private IQueryable<MediaItem> BuildAttentionQuery(string? searchText)
    {
        var conflicts = BuildStructureConflictIdQuery();
        var items = ApplyInboxQuery(BuildInboxCandidateQuery(), new()).IgnoreAutoIncludes()
            .Where(item => EF.Property<MediaItemKind>(item, "ItemKind") == MediaItemKind.Audio ||
                EF.Property<MediaItemKind>(item, "ItemKind") == MediaItemKind.Video ||
                EF.Property<MediaItemKind>(item, "ItemKind") == MediaItemKind.TvEpisode ||
                conflicts.Contains(item.Id) ||
                (context.MediaOrganizationSuggestions.Where(suggestion => suggestion.ItemId == item.Id)
                    .OrderBy(suggestion => suggestion.SortOrder).ThenByDescending(suggestion => suggestion.Confidence)
                    .Select(suggestion => (MediaOrganizationConfidence?)suggestion.Confidence).FirstOrDefault()
                    ?? MediaOrganizationConfidence.None) != MediaOrganizationConfidence.None);
        if (string.IsNullOrWhiteSpace(searchText)) return items;
        var search = SqliteSearchIndex.Normalize(searchText);
        return items.Where(item => SqliteQueryFunctions.SearchKey(item.Name).Contains(search) ||
            SqliteQueryFunctions.SearchKey(context.VersionParts.Where(part => part.Version.ItemId == item.Id)
                .OrderByDescending(part => part.Version.IsDefault).ThenBy(part => part.Version.Id)
                .ThenBy(part => part.SortOrder).ThenBy(part => part.Id)
                .Select(part => part.File.Path).FirstOrDefault() ?? string.Empty).Contains(search));
    }

    public Task<int> CountAttentionAsync(string? searchText, CancellationToken cancellationToken = default) =>
        BuildAttentionQuery(searchText).CountAsync(cancellationToken);

    public async Task<PagedResult<MediaOrganizationAttentionItem>> SearchAttentionAsync(string? searchText, int take,
        CancellationToken cancellationToken = default, MediaAttentionAnchor? after = null, int? knownTotal = null)
    {
        ValidatePage(0, take, MaximumInboxPageSize + 1, nameof(take));
        var query = BuildAttentionQuery(searchText);
        var count = knownTotal ?? await query.CountAsync(cancellationToken);
        if (after is not null)
            query = query.Where(item => (item.DateLastSaved ?? DateTimeOffset.MinValue) < after.DateCreated ||
                (item.DateLastSaved ?? DateTimeOffset.MinValue) == after.DateCreated &&
                (SqliteQueryFunctions.AfterText(SqliteQueryFunctions.SearchKey(item.Name), after.NameKey) ||
                 SqliteQueryFunctions.SearchKey(item.Name) == after.NameKey &&
                 (2 > after.Group || 2 == after.Group && SqliteQueryFunctions.AfterId(item.Id, after.Id))));
        IQueryable<MediaItem> ordered = query.OrderByDescending(item => item.DateLastSaved ?? DateTimeOffset.MinValue)
            .ThenBy(item => SqliteQueryFunctions.SearchKey(item.Name)).ThenBy(item => item.Id);
        var rows = await ordered.Take(take).Select(item => new
            {
                item.Id, item.Name, item.DateLastSaved, Kind = EF.Property<MediaItemKind>(item, "ItemKind"), PrimaryCategory = item.PrimaryCategory,
                Path = context.VersionParts.Where(part => part.Version.ItemId == item.Id)
                    .OrderByDescending(part => part.Version.IsDefault).ThenBy(part => part.Version.Id)
                    .ThenBy(part => part.SortOrder).ThenBy(part => part.Id)
                    .Select(part => part.File.Path).FirstOrDefault()
            }).ToListAsync(cancellationToken);
        var ids = rows.Select(row => row.Id).ToArray();
        var suggestions = ids.Length == 0 ? [] : await context.MediaOrganizationSuggestions.AsNoTracking()
            .Where(suggestion => ids.Contains(suggestion.ItemId)).GroupBy(suggestion => suggestion.ItemId)
            .Select(group => group.OrderBy(suggestion => suggestion.SortOrder).ThenByDescending(suggestion => suggestion.Confidence)
                .ThenBy(suggestion => suggestion.Id)
                .Select(suggestion => new { suggestion.ItemId, suggestion.Confidence, suggestion.Reason, suggestion.ReasonCode, suggestion.EvidenceJson })
                .First()).ToListAsync(cancellationToken);
        var byItem = suggestions.ToDictionary(suggestion => suggestion.ItemId);
        return new()
        {
            Items = rows.Select(row =>
            {
                var suggestion = byItem.GetValueOrDefault(row.Id);
                return new MediaOrganizationAttentionItem(row.Id, row.Name, row.Path, row.Kind, row.DateLastSaved,
                    suggestion?.Confidence ?? MediaOrganizationConfidence.None, suggestion?.Reason, suggestion?.ReasonCode, suggestion?.EvidenceJson, row.PrimaryCategory);
            }).ToList(),
            TotalCount = count, Take = take
        };
    }

    public async Task<PagedResult<MediaOrganizationInboxItem>> SearchInboxAsync(
        MediaOrganizationQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidatePage(0, query.Take, MaximumInboxPageSize, nameof(query));
        var cursor = OrganizationInboxCursor.Read(query);
        var filtered = ApplyInboxQuery(BuildInboxSourceQuery(query), query);
        var totalCount = cursor?.Total ?? await filtered.CountAsync(cancellationToken);
        if (cursor is not null) filtered = cursor.Apply(filtered);
        var keys = await filtered
            .OrderByDescending(item => item.DateCreated)
            .ThenBy(item => item.Id)
            .Take(query.Take + 1)
            .Select(item => new OrganizationInboxKey(item.Id, item.DateCreated))
            .ToListAsync(cancellationToken);
        var hasMore = keys.Count > query.Take;
        if (hasMore) keys.RemoveAt(keys.Count - 1);
        var ids = keys.Select(key => key.Id).ToArray();
        var items = await LoadInboxItemsAsync(ids, includeEvidenceDetails: false, cancellationToken);

        return new PagedResult<MediaOrganizationInboxItem>
        {
            Items = ids.Select(id => items[id]).ToList(),
            TotalCount = totalCount,
            Skip = cursor?.Offset ?? 0,
            Take = query.Take,
            NextCursor = hasMore ? OrganizationInboxCursor.Create(query, keys[^1], totalCount, (cursor?.Offset ?? 0) + keys.Count) : null
        };
    }

    public async Task<PagedResult<MediaOrganizationSuggestionInput>> GetSuggestionInputsAsync(
        MediaOrganizationSuggestionInputQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidatePage(0, query.Take, MaximumSuggestionInputPageSize, nameof(query));
        if (query.ItemIds is { } itemIds && query.InboxQuery is not null)
        {
            throw new ArgumentException(
                "Specify either explicit item ids or an inbox query, not both.",
                nameof(query));
        }

        var cursor = OrganizationSuggestionCursor.Read(query);
        IQueryable<MediaItem> items;
        if (query.ItemIds is { } requestedIds)
        {
            var ids = ValidateIds(requestedIds, nameof(query.ItemIds));
            items = context.MediaItems.AsNoTracking().Where(item => ids.Contains(item.Id));
        }
        else
        {
            var inboxQuery = query.InboxQuery ?? new MediaOrganizationQuery { IncludeResolved = true };
            items = ApplyInboxQuery(BuildInboxSourceQuery(inboxQuery), inboxQuery);
        }

        var totalCount = cursor?.Total ?? await items.CountAsync(cancellationToken);
        if (cursor is not null) items = cursor.Apply(items);
        var keys = await items
            .OrderByDescending(item => item.DateCreated)
            .ThenBy(item => item.Id)
            .Take(query.Take + 1)
            .Select(item => new OrganizationInboxKey(item.Id, item.DateCreated))
            .ToListAsync(cancellationToken);
        var hasMore = keys.Count > query.Take;
        if (hasMore) keys.RemoveAt(keys.Count - 1);
        var pageIds = keys.Select(key => key.Id).ToArray();
        if (pageIds.Length == 0)
            return new PagedResult<MediaOrganizationSuggestionInput> { Items = [], TotalCount = totalCount, Skip = cursor?.Offset ?? 0, Take = query.Take };
        var entities = await LoadItemsAsync(pageIds, includeTagsAndExternalIds: true, cancellationToken);
        var evidences = await context.MediaOrganizationEvidences
            .AsNoTracking()
            .Where(evidence => pageIds.Contains(evidence.ItemId))
            .ToDictionaryAsync(evidence => evidence.ItemId, cancellationToken);
        var resolutions = await context.MediaOrganizationResolutions
            .AsNoTracking()
            .Where(resolution => pageIds.Contains(resolution.ItemId))
            .ToDictionaryAsync(resolution => resolution.ItemId, cancellationToken);
        var groupedNeighbors = await LoadGroupedNeighborEvidenceAsync(
            entities.Values,
            cancellationToken);

        var values = pageIds.Select(id =>
        {
            var item = entities[id];
            var snapshot = CreateSnapshot(item, resolutions.GetValueOrDefault(id));
            var collection = GetCollection(item);
            var season = GetSeason(item);
            return new MediaOrganizationSuggestionInput
            {
                ItemId = id,
                Name = item.Name,
                Path = GetPrimaryMediaFile(item)?.Path,
                ItemKind = item.Kind,
                LibraryIds = item.LibraryMemberships.Select(link => link.LibraryId).Order().ToArray(),
                RootId = GetPrimaryMediaFile(item)?.Discovery?.RootId,
                CollectionId = collection?.Id,
                CollectionName = collection?.Name,
                SeasonId = season?.Id,
                SeasonName = season?.Name,
                Artist = MediaCreditProjection.Artist(item),
                Album = (item as Audio)?.AlbumTitle,
                ProductionYear = item.ProductionYear,
                IndexNumber = GetDisplayIndex(item),
                ParentIndexNumber = GetDisplayParentIndex(item),
                DateLastSaved = item.DateLastSaved,
                Tags = item.Tags.Select(link => link.Tag.Name).OrderBy(name => name).ToList(),
                ExternalIds = item.MetadataExternalIds
                    .OrderBy(externalId => externalId.ProviderKey)
                    .Select(externalId => new MetadataExternalIdValue(
                        externalId.ProviderKey,
                        externalId.ExternalId,
                        externalId.CanonicalUri,
                        externalId.IsPrimary,
                        externalId.DateVerified, externalId.ResourceType))
                    .ToList(),
                GroupedNeighbors = groupedNeighbors.GetValueOrDefault(id, []),
                Revision = Fingerprint(snapshot),
                StoredEvidenceFingerprint = evidences.GetValueOrDefault(id)?.Fingerprint
            };
        }).ToList();

        return new PagedResult<MediaOrganizationSuggestionInput>
        {
            Items = values,
            TotalCount = totalCount,
            Skip = cursor?.Offset ?? 0,
            Take = query.Take,
            NextCursor = hasMore ? OrganizationSuggestionCursor.Create(query, keys[^1], totalCount, (cursor?.Offset ?? 0) + keys.Count) : null
        };
    }

    public async Task<PagedResult<MediaOrganizationTarget>> GetTargetsAsync(
        MediaOrganizationTargetQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidatePage(0, query.Take, MaximumTargetPageSize, nameof(query));
        var cursor = OrganizationTargetCursor.Read(query);
        if (query.Kind is { } kind && !CollectionKinds.Contains(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(query), kind, "Unsupported collection kind.");
        }

        var collections = context.MediaItems.AsNoTracking()
            .Where(item => CollectionKinds.Contains(EF.Property<MediaItemKind>(item, "ItemKind")));
        if (query.Kind is { } targetKind)
        {
            collections = collections.Where(item => EF.Property<MediaItemKind>(item, "ItemKind") == targetKind);
        }

        if (query.ParentCollectionId is { } parentId)
        {
            collections = collections.Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == parentId);
        }

        if (!string.IsNullOrWhiteSpace(query.SearchText))
        {
            var search = query.SearchText.Trim();
            collections = collections.Where(item =>
                item.Name.Contains(search) ||
                (item.SortName != null && item.SortName.Contains(search)));
        }

        if (query.LibraryId is { } libraryId)
        {
            collections = collections.Where(item =>
                item.LibraryMemberships.Any(link => link.LibraryId == libraryId));
        }
        else if (query.OnlyUnmanaged)
        {
            collections = collections.Where(item => !item.LibraryMemberships.Any());
        }

        var totalCount = cursor?.Total ?? await collections.CountAsync(cancellationToken);
        if (cursor is not null) collections = cursor.Apply(collections);
        var keys = await collections
            .OrderBy(item => item.ForcedSortName ?? item.SortName ?? item.Name)
            .ThenBy(item => item.Id)
            .Take(query.Take + 1)
            .Select(item => new OrganizationTargetKey(item.Id, item.ForcedSortName ?? item.SortName ?? item.Name))
            .ToListAsync(cancellationToken);
        var hasMore = keys.Count > query.Take;
        if (hasMore) keys.RemoveAt(keys.Count - 1);
        var ids = keys.Select(key => key.Id).ToArray();
        if (ids.Length == 0)
            return new PagedResult<MediaOrganizationTarget> { Items = [], TotalCount = totalCount, Skip = cursor?.Offset ?? 0, Take = query.Take };
        var entities = await context.MediaItems
            .IgnoreAutoIncludes().AsNoTracking()
            .Where(item => ids.Contains(item.Id))
            .Select(item => new { item.Id, item.Name, Kind = EF.Property<MediaItemKind>(item, "ItemKind"), PrimaryCategory = item.PrimaryCategory, item.IndexNumber,
                ParentId = item is TvSeason ? (item.Membership == null ? (Guid?)null : item.Membership.ParentId) : null })
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        var libraries = await context.LibraryMemberships.AsNoTracking().Where(link => ids.Contains(link.ItemId))
            .Select(link => new { link.ItemId, link.LibraryId }).ToListAsync(cancellationToken);
        var externalIds = await context.MediaMetadataExternalIds.AsNoTracking().Where(link => ids.Contains(link.ItemId))
            .Select(link => new { link.ItemId, link.ProviderKey, link.ExternalId, link.CanonicalUri, link.IsPrimary, link.DateVerified, link.ResourceType })
            .ToListAsync(cancellationToken);
        var libraryLookup = libraries.ToLookup(link => link.ItemId);
        var externalLookup = externalIds.ToLookup(link => link.ItemId);

        var values = ids.Select(id =>
        {
            var collection = entities[id];
            var libraryIds = libraryLookup[id].Select(link => link.LibraryId).Order().ToArray();
            return new MediaOrganizationTarget
            {
                Id = id,
                Kind = collection.Kind,
                Name = collection.Name,
                ScopeKind = libraryIds.Length == 0 ? MediaCollectionScopeKind.Unmanaged : MediaCollectionScopeKind.Library,
                LibraryId = libraryIds.Length == 1 ? libraryIds[0] : null,
                LibraryIds = libraryIds,
                ParentCollectionId = collection.ParentId,
                IndexNumber = collection.IndexNumber,
                ExternalIds = externalLookup[id]
                    .OrderBy(externalId => externalId.ProviderKey)
                    .Select(externalId => new MetadataExternalIdValue(
                        externalId.ProviderKey,
                        externalId.ExternalId,
                        externalId.CanonicalUri,
                        externalId.IsPrimary,
                        externalId.DateVerified, externalId.ResourceType))
                    .ToList()
            };
        }).ToList();

        return new PagedResult<MediaOrganizationTarget>
        {
            Items = values,
            TotalCount = totalCount,
            Skip = cursor?.Offset ?? 0,
            Take = query.Take,
            NextCursor = hasMore ? OrganizationTargetCursor.Create(query, keys[^1], totalCount, (cursor?.Offset ?? 0) + keys.Count) : null
        };
    }

    public async Task<MediaOrganizationSuggestionTaskResult> RefreshSuggestionsAsync(
        MediaOrganizationSuggestionRefreshRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ids = ValidateIds(request.Items.Select(item => item.ItemId), nameof(request.Items));
        if (context.HasPendingChanges)
        {
            throw new InvalidOperationException(
                "Pending database changes must be saved before organization suggestions are replaced.");
        }

        await using var transaction = await OrganizationWriteTransaction.CreateAsync(context, cancellationToken);
        try
        {
            var found = await context.MediaItems
                .AsNoTracking()
                .Where(item => ids.Contains(item.Id))
                .Select(item => item.Id)
                .ToListAsync(cancellationToken);
            EnsureAllFound(ids, found, "suggestion input");

            MediaOrganizationSuggestionTask task;
            if (request.TaskId is { } taskId)
            {
                task = await context.MediaOrganizationSuggestionTasks
                    .Include(value => value.Items)
                    .SingleOrDefaultAsync(value => value.Id == taskId, cancellationToken)
                    ?? throw new InvalidOperationException($"Suggestion task '{taskId}' was not found.");
                if (task.Status is not (MediaOrganizationSuggestionTaskStatus.Pending or
                    MediaOrganizationSuggestionTaskStatus.Running))
                {
                    throw new InvalidOperationException($"Suggestion task '{taskId}' is already terminal.");
                }
            }
            else
            {
                task = new MediaOrganizationSuggestionTask
                {
                    Trigger = request.Trigger,
                    Status = MediaOrganizationSuggestionTaskStatus.Running,
                    StartedAt = DateTimeOffset.UtcNow
                };
                context.MediaOrganizationSuggestionTasks.Add(task);
            }

            foreach (var item in request.Items) ValidateSuggestionRefreshItem(item);
            var existingEvidence = new Dictionary<Guid, MediaOrganizationEvidence>();
            foreach (var batch in ids.Chunk(400))
            {
                var rows = await context.MediaOrganizationEvidences
                    .Where(value => batch.Contains(value.ItemId)).ToListAsync(cancellationToken);
                foreach (var row in rows) existingEvidence.Add(row.ItemId, row);
                await context.MediaOrganizationSuggestions.Where(value => batch.Contains(value.ItemId))
                    .ExecuteDeleteAsync(cancellationToken);
            }
            var taskItems = task.Items.ToDictionary(value => value.ItemId);
            foreach (var item in request.Items)
            {
                if (!existingEvidence.TryGetValue(item.ItemId, out var evidence))
                {
                    context.MediaOrganizationEvidences.Add(new MediaOrganizationEvidence
                    {
                        ItemId = item.ItemId,
                        Fingerprint = item.EvidenceFingerprint.Trim(),
                        PayloadJson = item.EvidencePayloadJson,
                        DateObserved = DateTimeOffset.UtcNow
                    });
                }
                else
                {
                    evidence.Fingerprint = item.EvidenceFingerprint.Trim();
                    evidence.PayloadJson = item.EvidencePayloadJson;
                    evidence.DateObserved = DateTimeOffset.UtcNow;
                }

                context.MediaOrganizationSuggestions.AddRange(item.Suggestions.Select(value =>
                    CreateSuggestion(item.ItemId, item.EvidenceFingerprint, value)));

                if (!taskItems.TryGetValue(item.ItemId, out var taskItem))
                {
                    taskItem = new MediaOrganizationSuggestionTaskItem
                    {
                        ItemId = item.ItemId,
                        Task = task
                    };
                    task.Items.Add(taskItem);
                    taskItems.Add(item.ItemId, taskItem);
                }

                taskItem.Status = item.ErrorMessage is null
                    ? MediaOrganizationSuggestionItemStatus.Completed
                    : MediaOrganizationSuggestionItemStatus.Failed;
                taskItem.ErrorMessage = NormalizeOptional(item.ErrorMessage);
                taskItem.DateModified = DateTimeOffset.UtcNow;
            }

            task.ProcessedCount = task.Items.Count(value =>
                value.Status == MediaOrganizationSuggestionItemStatus.Completed);
            task.FailedCount = task.Items.Count(value =>
                value.Status == MediaOrganizationSuggestionItemStatus.Failed);
            if (request.CompleteTask)
            {
                task.Status = task.FailedCount == 0
                    ? MediaOrganizationSuggestionTaskStatus.Completed
                    : task.ProcessedCount == 0
                        ? MediaOrganizationSuggestionTaskStatus.Failed
                        : MediaOrganizationSuggestionTaskStatus.CompletedWithErrors;
                task.CompletedAt = DateTimeOffset.UtcNow;
            }
            else
            {
                task.Status = MediaOrganizationSuggestionTaskStatus.Running;
                task.StartedAt ??= DateTimeOffset.UtcNow;
            }

            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new MediaOrganizationSuggestionTaskResult
            {
                TaskId = task.Id,
                Status = task.Status,
                ProcessedCount = task.ProcessedCount,
                FailedCount = task.FailedCount
            };
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            context.ChangeTracker.Clear();
        }
    }

    public Task<MediaOrganizationPreviewResult> PreviewAsync(
        MediaOrganizationPreviewRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ReadPreviewAsync(() => BuildPreviewAsync(request, cancellationToken), cancellationToken);
    }

    public async Task<PagedResult<MediaOrganizationOperationSummary>> GetHistoryAsync(
        MediaOrganizationHistoryQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidatePage(0, query.Take, 200, nameof(query));
        var cursor = OrganizationHistoryCursor.Read(query);
        var operations = context.MediaOrganizationOperations.AsNoTracking();
        if (query.Kind is { } kind)
        {
            operations = operations.Where(operation => operation.Kind == kind);
        }

        var totalCount = cursor?.Total ?? await operations.CountAsync(cancellationToken);
        if (cursor is not null) operations = cursor.Apply(operations);
        var values = await operations
            .OrderByDescending(operation => operation.DateCreated)
            .ThenByDescending(operation => operation.Id)
            .Take(query.Take + 1)
            .Select(operation => new MediaOrganizationOperationSummary
            {
                Id = operation.Id,
                Kind = operation.Kind,
                Status = operation.Status,
                RelatedOperationId = operation.RelatedOperationId,
                Description = operation.Description,
                AppliedCount = operation.AppliedCount,
                ExcludedCount = operation.ExcludedCount,
                DateCreated = operation.DateCreated
            })
            .ToListAsync(cancellationToken);
        var hasMore = values.Count > query.Take;
        if (hasMore) values.RemoveAt(values.Count - 1);
        return new PagedResult<MediaOrganizationOperationSummary>
        {
            Items = values,
            TotalCount = totalCount,
            Skip = cursor?.Offset ?? 0,
            Take = query.Take,
            NextCursor = hasMore ? OrganizationHistoryCursor.Create(query, values[^1], totalCount, (cursor?.Offset ?? 0) + values.Count) : null
        };
    }

    private IQueryable<MediaItem> BuildInboxCandidateQuery()
    {
        var structuralConflictItems = BuildStructureConflictIdQuery();

        return context.MediaItems.AsNoTracking().Where(item =>
            (item.PrimaryCategory == null && item.Versions.Any()) ||
            EF.Property<MediaItemKind>(item, "ItemKind") == MediaItemKind.Audio ||
            EF.Property<MediaItemKind>(item, "ItemKind") == MediaItemKind.Video ||
            (GroupableKinds.Contains(EF.Property<MediaItemKind>(item, "ItemKind")) && item.Membership == null) ||
            structuralConflictItems.Contains(item.Id));
    }

    private IQueryable<MediaItem> BuildAllPlayableQuery() =>
        context.MediaItems.AsNoTracking().Where(item =>
            AudioKinds.Contains(EF.Property<MediaItemKind>(item, "ItemKind")) ||
            VideoKinds.Contains(EF.Property<MediaItemKind>(item, "ItemKind")));

    private IQueryable<MediaItem> BuildInboxSourceQuery(MediaOrganizationQuery query) =>
        query.IncludeAllPlayable || query.OnlyUnclassified ? BuildAllPlayableQuery() : BuildInboxCandidateQuery();

    private IQueryable<MediaItem> ApplyInboxQuery(
        IQueryable<MediaItem> items,
        MediaOrganizationQuery query)
    {
        if (query.ItemIds is { } itemIds)
        {
            var values = itemIds.Distinct().ToArray();
            items = items.Where(item => values.Contains(item.Id));
        }

        if (!string.IsNullOrWhiteSpace(query.SearchText))
        {
            var search = query.SearchText.Trim();
            items = items.Where(item =>
                item.Name.Contains(search) ||
                (item.SortName != null && item.SortName.Contains(search)) ||
                item.Versions.SelectMany(version => version.Parts).Select(part => part.File).Any(file => file.Path.Contains(search)));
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

        if (query.Family is MediaOrganizationFamily.Audio)
        {
            items = items.Where(item => item.Versions.Any(v => v.MediaClass == MediaType.Audio));
        }
        else if (query.Family is MediaOrganizationFamily.Video)
        {
            items = items.Where(item => item.Versions.Any(v => v.MediaClass == MediaType.Video));
        }

        if (query.Kinds is { Count: > 0 } kinds)
        {
            var values = kinds.Distinct().ToArray();
            items = items.Where(item => values.Contains(EF.Property<MediaItemKind>(item, "ItemKind")));
        }

        if (query.Confidences is { Count: > 0 } confidences)
        {
            var values = confidences.Distinct().ToArray();
            var includesNone = values.Contains(MediaOrganizationConfidence.None);
            var matchingBestConfidenceItemIds = context.MediaOrganizationSuggestions
                .GroupBy(suggestion => suggestion.ItemId)
                .Where(group => values.Contains(group.Max(suggestion => suggestion.Confidence)))
               .Select(group => group.Key);
            items = items.Where(item =>
                matchingBestConfidenceItemIds.Contains(item.Id) ||
                (includesNone && !context.MediaOrganizationSuggestions.Any(suggestion =>
                    suggestion.ItemId == item.Id)));
        }

        if (query.PrimaryCategory is { } primary) items = items.Where(i => i.PrimaryCategory == primary);
        if (query.ContentForm is { } form) items = items.Where(i => i.ContentForm == form);
        if (query.OnlyUnclassified) items = items.Where(i => i.PrimaryCategory == null);

        if (query.IssueKinds is { Count: > 0 } issues)
        {
            var wantsUngrouped = issues.Contains(MediaOrganizationIssueKind.Ungrouped);
            var wantsUnconfirmed = issues.Contains(MediaOrganizationIssueKind.UnconfirmedCategory);
            var wantsStructureConflict = issues.Contains(MediaOrganizationIssueKind.StructureConflict);
            var structuralConflictItems = BuildStructureConflictIdQuery();
            items = items.Where(item =>
                (wantsUngrouped && GroupableKinds.Contains(EF.Property<MediaItemKind>(item, "ItemKind")) &&
                    item.Membership == null) ||
                (wantsUnconfirmed &&
                    (item.PrimaryCategory == null && item.Versions.Any())) ||
                (wantsStructureConflict && structuralConflictItems.Contains(item.Id)));
        }

        if (!query.IncludeResolved)
        {
            items = items.Where(item => item.PrimaryCategory == null || !context.MediaOrganizationResolutions.Any(resolution =>
                resolution.ItemId == item.Id &&
                (resolution.Kind == MediaOrganizationResolutionKind.KeepIndependent ||
                 resolution.Kind == MediaOrganizationResolutionKind.KeepCurrent) &&
                (context.MediaOrganizationEvidences.Any(evidence =>
                     evidence.ItemId == item.Id &&
                     evidence.Fingerprint == resolution.EvidenceFingerprint) ||
                 (resolution.EvidenceFingerprint == string.Empty &&
                  !context.MediaOrganizationEvidences.Any(evidence => evidence.ItemId == item.Id) &&
                  (item.DateLastSaved == null || item.DateLastSaved <= resolution.DateModified)))));
        }

        return items;
    }

    private async Task<Dictionary<Guid, MediaOrganizationInboxItem>> LoadInboxItemsAsync(
        IReadOnlyCollection<Guid> ids,
        bool includeEvidenceDetails,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var entities = await LoadItemsAsync(ids, includeEvidenceDetails, cancellationToken);
        var evidences = await context.MediaOrganizationEvidences
            .AsNoTracking()
            .Where(evidence => ids.Contains(evidence.ItemId))
            .ToDictionaryAsync(evidence => evidence.ItemId, cancellationToken);
        var resolutions = await context.MediaOrganizationResolutions
            .AsNoTracking()
            .Where(resolution => ids.Contains(resolution.ItemId))
            .ToDictionaryAsync(resolution => resolution.ItemId, cancellationToken);
        var suggestions = await context.MediaOrganizationSuggestions
            .AsNoTracking()
            .Where(suggestion => ids.Contains(suggestion.ItemId))
            .OrderBy(suggestion => suggestion.ItemId)
            .ThenBy(suggestion => suggestion.SortOrder)
            .ThenByDescending(suggestion => suggestion.Confidence)
            .ToListAsync(cancellationToken);
        var suggestionsByItem = suggestions
            .GroupBy(suggestion => suggestion.ItemId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<MediaOrganizationSuggestionValue>)group
                    .Select(ToSuggestionValue)
                    .ToList());
        var structureConflictIds = await GetStructureConflictIdsAsync(ids, cancellationToken);

        return entities.ToDictionary(pair => pair.Key, pair =>
        {
            var item = pair.Value;
            var resolution = resolutions.GetValueOrDefault(item.Id);
            var collection = GetCollection(item);
            var season = GetSeason(item);
            var snapshot = CreateSnapshot(item, resolution);
            return new MediaOrganizationInboxItem
            {
                ItemId = item.Id,
                Name = item.Name,
                Path = GetPrimaryMediaFile(item)?.Path,
                ThumbnailPath = item.GetThumbnailPath(),
                PrimaryCategory = item.PrimaryCategory, ContentForm = item.ContentForm,
                ItemKind = item.Kind,
                Family = MediaVersionSelection.Select(item)?.MediaClass switch { MediaType.Video => MediaOrganizationFamily.Video, MediaType.Audio => MediaOrganizationFamily.Audio, _ => GetFamily(item.Kind) },
                LibraryIds = item.LibraryMemberships.Select(link => link.LibraryId).Order().ToArray(),
                RootId = GetPrimaryMediaFile(item)?.Discovery?.RootId,
                CollectionId = collection?.Id,
                CollectionName = collection?.Name,
                SeasonId = season?.Id,
                SeasonName = season?.Name,
                Artist = MediaCreditProjection.Artist(item),
                Album = (item as Audio)?.AlbumTitle,
                IndexNumber = GetDisplayIndex(item),
                ParentIndexNumber = GetDisplayParentIndex(item),
                DateLastSaved = item.DateLastSaved,
                Revision = Fingerprint(snapshot),
                EvidenceFingerprint = evidences.GetValueOrDefault(item.Id)?.Fingerprint,
                Resolution = resolution?.Kind ?? MediaOrganizationResolutionKind.None,
                ResolutionOrigin = resolution?.Origin ?? MediaOrganizationResolutionOrigin.User,
                Issues = GetIssues(
                    item.Kind,
                    item.PrimaryCategory,
                    (item.Membership == null ? (Guid?)null : item.Membership.ParentId),
                    structureConflictIds.Contains(item.Id)),
                Suggestions = suggestionsByItem.GetValueOrDefault(item.Id, [])
            };
        });
    }

    private async Task<Dictionary<Guid, MediaItem>> LoadItemsAsync(
        IReadOnlyCollection<Guid> ids,
        bool includeTagsAndExternalIds,
        CancellationToken cancellationToken)
    {
        IQueryable<MediaItem> query = context.MediaItems
            .AsNoTrackingWithIdentityResolution()
            .Where(item => ids.Contains(item.Id))
            .Include(item => item.Membership).ThenInclude(membership => membership!.Parent)
            .Include(item => item.Ancestry).ThenInclude(ancestry => ancestry!.Root)
            .Include(item => item.LibraryMemberships)
            .Include(item => item.RelatedPeople).ThenInclude(link => link.Person)
            .Include(item => item.Artwork).ThenInclude(image => image.Asset)
            .Include(item => item.Images).ThenInclude(image => image.MediaFile)
            .Include(item => item.OutgoingRelations)
            .Include(item => item.IncomingRelations)
            .Include(item => item.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File)
                .ThenInclude(file => file.Discovery!).ThenInclude(state => state.Root);
        if (includeTagsAndExternalIds)
        {
            query = query
                .Include(item => item.Tags)
                    .ThenInclude(link => link.Tag)
                .Include(item => item.MetadataExternalIds);
        }

        return await query.ToDictionaryAsync(item => item.Id, cancellationToken);
    }

    private async Task<Dictionary<Guid, IReadOnlyList<MediaOrganizationGroupedNeighborEvidence>>>
        LoadGroupedNeighborEvidenceAsync(
            IEnumerable<MediaItem> inputItems,
            CancellationToken cancellationToken)
    {
        var inputs = inputItems.ToArray();
        if (inputs.Length == 0)
        {
            return [];
        }

        var libraryIds = inputs
            .SelectMany(item => item.LibraryMemberships.Select(link => link.LibraryId))
            .Distinct()
            .ToArray();
        var includeUnmanaged = inputs.Any(item => item.LibraryMemberships.Count == 0);
        IQueryable<MediaItem> groupedQuery = context.MediaItems
            .AsNoTrackingWithIdentityResolution()
            .Where(item => GroupableKinds.Contains(EF.Property<MediaItemKind>(item, "ItemKind")) &&
                item.Membership != null);
        if (includeUnmanaged && libraryIds.Length > 0)
        {
            groupedQuery = groupedQuery.Where(item =>
                !item.LibraryMemberships.Any() ||
                item.LibraryMemberships.Any(link => libraryIds.Contains(link.LibraryId)));
        }
        else if (includeUnmanaged)
        {
            groupedQuery = groupedQuery.Where(item => !item.LibraryMemberships.Any());
        }
        else
        {
            groupedQuery = groupedQuery.Where(item => item.LibraryMemberships.Any(link => libraryIds.Contains(link.LibraryId)));
        }

        var grouped = await groupedQuery
            .Include(item => item.LibraryMemberships)
            .Include(item => item.RelatedPeople).ThenInclude(link => link.Person)
            .Include(item => item.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File)
                .ThenInclude(file => file.Discovery!).ThenInclude(state => state.Root)
            .Include(item => item.Tags)
                .ThenInclude(link => link.Tag)
            .ToListAsync(cancellationToken);
        var result = new Dictionary<Guid, IReadOnlyList<MediaOrganizationGroupedNeighborEvidence>>();
        foreach (var input in inputs)
        {
            var inputDirectory = OrganizationDirectoryKey(GetPrimaryMediaFile(input)?.Path);
            var inputTags = input.Tags
                .Select(link => NormalizeEvidenceTag(link.Tag.Name))
                .Where(tag => tag is not null)
                .Select(tag => tag!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var byCollection = new Dictionary<Guid, GroupedNeighborAccumulator>();
            foreach (var neighbor in grouped)
            {
                if (neighbor.Id == input.Id || !(input.LibraryMemberships.Count == 0
                    ? neighbor.LibraryMemberships.Count == 0
                    : neighbor.LibraryMemberships.Any(link => input.LibraryMemberships.Any(source => source.LibraryId == link.LibraryId))))
                {
                    continue;
                }

                var collectionId = GetGroupedCollectionId(neighbor);
                if (collectionId is null)
                {
                    continue;
                }

                var sameDirectory = inputDirectory is not null &&
                    string.Equals(
                        inputDirectory,
                        OrganizationDirectoryKey(GetPrimaryMediaFile(neighbor)?.Path),
                        OperatingSystem.IsWindows()
                            ? StringComparison.OrdinalIgnoreCase
                            : StringComparison.Ordinal);
                var sharedTags = neighbor.Tags
                    .Select(link => NormalizeEvidenceTag(link.Tag.Name))
                    .Where(tag => tag is not null && inputTags.Contains(tag))
                    .Select(tag => tag!)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (!sameDirectory && sharedTags.Length == 0)
                {
                    continue;
                }

                if (!byCollection.TryGetValue(collectionId.Value, out var accumulator))
                {
                    accumulator = new GroupedNeighborAccumulator();
                    byCollection.Add(collectionId.Value, accumulator);
                }

                accumulator.SameDirectory |= sameDirectory;
                accumulator.SharedTags.UnionWith(sharedTags);
            }

            result[input.Id] = byCollection
                .OrderBy(pair => pair.Key)
                .Select(pair => new MediaOrganizationGroupedNeighborEvidence
                {
                    CollectionId = pair.Key,
                    SameDirectory = pair.Value.SameDirectory,
                    SharedTags = pair.Value.SharedTags.Order(StringComparer.OrdinalIgnoreCase).ToArray()
                })
                .ToArray();
        }

        return result;
    }

    private static Guid? GetGroupedCollectionId(MediaItem item) => item.Kind switch
    {
        MediaItemKind.Music or MediaItemKind.AudioBook or MediaItemKind.RadioEpisode or MediaItemKind.Movie =>
            (item.Membership == null ? (Guid?)null : item.Membership.ParentId),
        MediaItemKind.TvEpisode when item.Ancestry?.Kind == MediaItemKind.TvSeries => item.Ancestry.RootId,
        _ => null
    };

    private static string? OrganizationDirectoryKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var directory = Path.GetDirectoryName(path);
            return string.IsNullOrWhiteSpace(directory) ? null : PathNormalizer.Normalize(directory);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string? NormalizeEvidenceTag(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<HashSet<Guid>> GetStructureConflictIdsAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken)
    {
        return (await BuildStructureConflictIdQuery()
            .Where(id => ids.Contains(id))
            .ToListAsync(cancellationToken)).ToHashSet();
    }

    private IQueryable<Guid> BuildStructureConflictIdQuery()
    {
        return context.MediaMemberships.Where(edge =>
            (EF.Property<MediaItemKind>(edge.Child, "ItemKind") == MediaItemKind.Music && EF.Property<MediaItemKind>(edge.Parent, "ItemKind") != MediaItemKind.MusicAlbum) ||
            (EF.Property<MediaItemKind>(edge.Child, "ItemKind") == MediaItemKind.AudioBook && EF.Property<MediaItemKind>(edge.Parent, "ItemKind") != MediaItemKind.AudioBookSeries) ||
            (EF.Property<MediaItemKind>(edge.Child, "ItemKind") == MediaItemKind.RadioEpisode && EF.Property<MediaItemKind>(edge.Parent, "ItemKind") != MediaItemKind.Radio) ||
            (EF.Property<MediaItemKind>(edge.Child, "ItemKind") == MediaItemKind.Movie && EF.Property<MediaItemKind>(edge.Parent, "ItemKind") != MediaItemKind.MovieSeries) ||
            (EF.Property<MediaItemKind>(edge.Child, "ItemKind") == MediaItemKind.TvEpisode &&
                ((EF.Property<MediaItemKind>(edge.Parent, "ItemKind") != MediaItemKind.TvSeries && EF.Property<MediaItemKind>(edge.Parent, "ItemKind") != MediaItemKind.TvSeason) ||
                 (EF.Property<MediaItemKind>(edge.Parent, "ItemKind") == MediaItemKind.TvSeries && edge.Parent.Membership != null) ||
                 (EF.Property<MediaItemKind>(edge.Parent, "ItemKind") == MediaItemKind.TvSeason && edge.Parent.Membership != null && EF.Property<MediaItemKind>(edge.Parent.Membership.Parent, "ItemKind") != MediaItemKind.TvSeries))))
            .Select(edge => edge.ChildId);
    }
    private async Task<MediaOrganizationPreviewResult> BuildPreviewAsync(
        MediaOrganizationPreviewRequest request,
        CancellationToken cancellationToken)
    {
        var assignments = ValidatePreviewRequest(request);
        var drafts = request.DraftTargets.ToDictionary(
            draft => draft.DraftKey.Trim(),
            StringComparer.Ordinal);
        var ids = assignments.Select(assignment => assignment.ItemId).ToArray();
        var entities = await LoadItemsAsync(ids, includeTagsAndExternalIds: false, cancellationToken);
        var evidences = await context.MediaOrganizationEvidences
            .AsNoTracking()
            .Where(evidence => ids.Contains(evidence.ItemId))
            .ToDictionaryAsync(evidence => evidence.ItemId, cancellationToken);
        var resolutions = await context.MediaOrganizationResolutions
            .AsNoTracking()
            .Where(resolution => ids.Contains(resolution.ItemId))
            .ToDictionaryAsync(resolution => resolution.ItemId, cancellationToken);

        var existingTargetIds = assignments
            .SelectMany(assignment => new[]
            {
                assignment.CollectionTarget?.ExistingId,
                assignment.SeasonTarget?.ExistingId
            })
            .Concat(drafts.Values.Select(draft => draft.Parent?.ExistingId))
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        var existingTargets = await context.MediaItems
            .AsNoTracking()
            .Where(item => existingTargetIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);

        var results = new Dictionary<Guid, MediaOrganizationPreviewItem>();
        foreach (var assignment in assignments)
        {
            var validation = await ValidateAssignmentAsync(
                assignment,
                drafts,
                entities,
                evidences,
                resolutions,
                existingTargets,
                cancellationToken);
            results[assignment.ItemId] = EnrichPreviewItem(
                validation,
                assignment,
                entities.GetValueOrDefault(assignment.ItemId),
                drafts,
                existingTargets);
        }

        MarkSharedDraftConflicts(assignments, drafts, results);
        var orderedResults = assignments.Select(assignment => results[assignment.ItemId]).ToList();
        var draftTargets = await BuildPreviewDraftTargetsAsync(
            request,
            orderedResults,
            cancellationToken);
        return new MediaOrganizationPreviewResult
        {
            PreviewToken = CreatePreviewToken(request, await ReadReferencedRevisionsAsync(request, cancellationToken)),
            Items = orderedResults,
            DraftTargets = draftTargets
        };
    }

    private async Task<MediaOrganizationPreviewItem> ValidateAssignmentAsync(
        MediaOrganizationAssignment assignment,
        IReadOnlyDictionary<string, MediaOrganizationDraftTarget> drafts,
        IReadOnlyDictionary<Guid, MediaItem> entities,
        IReadOnlyDictionary<Guid, MediaOrganizationEvidence> evidences,
        IReadOnlyDictionary<Guid, MediaOrganizationResolution> resolutions,
        IReadOnlyDictionary<Guid, MediaItem> existingTargets,
        CancellationToken cancellationToken)
    {
        if (!entities.TryGetValue(assignment.ItemId, out var item))
        {
            return Conflict(
                assignment,
                MediaItemKind.Unknown,
                MediaOrganizationConflictKind.MissingItem,
                $"Media item '{assignment.ItemId}' was not found.");
        }

        var currentCollection = GetCollection(item);
        var currentSeason = GetSeason(item);
        var snapshot = CreateSnapshot(item, resolutions.GetValueOrDefault(item.Id));
        if (!string.Equals(assignment.ExpectedRevision, Fingerprint(snapshot), StringComparison.Ordinal))
        {
            return Conflict(
                assignment,
                item.Kind,
                MediaOrganizationConflictKind.StaleItem,
                "The media item changed after it was loaded.",
                currentCollection?.Id,
                currentSeason?.Id);
        }

        if (assignment.ExpectedEvidenceFingerprint is { } expectedEvidence &&
            !string.Equals(
                expectedEvidence,
                evidences.GetValueOrDefault(item.Id)?.Fingerprint,
                StringComparison.Ordinal))
        {
            return Conflict(
                assignment,
                item.Kind,
                MediaOrganizationConflictKind.StaleEvidence,
                "The organization evidence changed after the draft was created.",
                currentCollection?.Id,
                currentSeason?.Id);
        }

        if (!IsPlayableKind(assignment.TargetKind))
        {
            return Conflict(
                assignment,
                item.Kind,
                MediaOrganizationConflictKind.InvalidTarget,
                $"'{assignment.TargetKind}' is not a playable media category.",
                currentCollection?.Id,
                currentSeason?.Id);
        }

        if (GetFamily(item.Kind) != GetFamily(assignment.TargetKind))
        {
            return Conflict(
                assignment,
                item.Kind,
                MediaOrganizationConflictKind.CrossFamilyCategory,
                "Audio and video categories cannot be crossed.",
                currentCollection?.Id,
                currentSeason?.Id);
        }

        if (assignment.TargetKind == MediaItemKind.Music &&
            (assignment.Resolution == MediaOrganizationResolutionKind.KeepIndependent ||
             (assignment.Resolution == MediaOrganizationResolutionKind.KeepCurrent ? currentCollection is null : assignment.CollectionTarget is null)))
            return Conflict(assignment, item.Kind, MediaOrganizationConflictKind.InvalidTarget, MusicAlbumRules.Required);

        if (assignment.Resolution is MediaOrganizationResolutionKind.KeepIndependent or
            MediaOrganizationResolutionKind.KeepCurrent)
        {
            if (assignment.CollectionTarget is not null || assignment.SeasonTarget is not null ||
                assignment.TargetKind != item.Kind)
            {
                return Conflict(
                    assignment,
                    item.Kind,
                    MediaOrganizationConflictKind.InvalidTarget,
                    "Keep decisions cannot change category or collection.",
                    currentCollection?.Id,
                    currentSeason?.Id);
            }

            return Valid(assignment, item.Kind, currentCollection?.Id, currentSeason?.Id, []);
        }

        var requiredCollectionKind = GetCollectionKind(assignment.TargetKind);
        if (requiredCollectionKind is null &&
            (assignment.CollectionTarget is not null || assignment.SeasonTarget is not null))
        {
            return Conflict(
                assignment,
                item.Kind,
                MediaOrganizationConflictKind.InvalidTarget,
                $"Category '{assignment.TargetKind}' does not support a collection target.",
                currentCollection?.Id,
                currentSeason?.Id);
        }

        var collectionValidation = await ValidateTargetAsync(
            assignment.CollectionTarget,
            requiredCollectionKind,
            drafts,
            existingTargets,
            cancellationToken);
        if (!collectionValidation.IsValid)
        {
            return Conflict(
                assignment,
                item.Kind,
                collectionValidation.ConflictKind,
                collectionValidation.Message!,
                currentCollection?.Id,
                currentSeason?.Id);
        }

        if (assignment.SeasonTarget is not null && assignment.TargetKind != MediaItemKind.TvEpisode)
        {
            return Conflict(
                assignment,
                item.Kind,
                MediaOrganizationConflictKind.InvalidTarget,
                "Only TV episodes can target a season.",
                currentCollection?.Id,
                currentSeason?.Id);
        }

        var seasonValidation = await ValidateTargetAsync(
            assignment.SeasonTarget,
            assignment.SeasonTarget is null ? null : MediaItemKind.TvSeason,
            drafts,
            existingTargets,
            cancellationToken);
        if (!seasonValidation.IsValid)
        {
            return Conflict(
                assignment,
                item.Kind,
                seasonValidation.ConflictKind,
                seasonValidation.Message!,
                currentCollection?.Id,
                currentSeason?.Id);
        }

        if (assignment.SeasonTarget is not null && assignment.CollectionTarget is null)
        {
            return Conflict(
                assignment,
                item.Kind,
                MediaOrganizationConflictKind.InvalidTarget,
                "A TV season target requires a TV series target.",
                currentCollection?.Id,
                currentSeason?.Id);
        }

        if (!SeasonBelongsToCollection(
                assignment.CollectionTarget,
                assignment.SeasonTarget,
                drafts,
                existingTargets))
        {
            return Conflict(
                assignment,
                item.Kind,
                MediaOrganizationConflictKind.InvalidTarget,
                "The selected season does not belong to the selected TV series.",
                currentCollection?.Id,
                currentSeason?.Id);
        }

        var changes = BuildChanges(assignment, item, currentCollection?.Id, currentSeason?.Id);
        return Valid(assignment, item.Kind, currentCollection?.Id, currentSeason?.Id, changes);
    }

    private async Task<TargetValidation> ValidateTargetAsync(
        MediaOrganizationTargetRef? target,
        MediaItemKind? requiredKind,
        IReadOnlyDictionary<string, MediaOrganizationDraftTarget> drafts,
        IReadOnlyDictionary<Guid, MediaItem> existingTargets,
        CancellationToken cancellationToken)
    {
        if (target is null)
        {
            return TargetValidation.Valid;
        }

        if ((target.ExistingId is null) == string.IsNullOrWhiteSpace(target.DraftKey))
        {
            return TargetValidation.Invalid(
                MediaOrganizationConflictKind.InvalidTarget,
                "A target must specify exactly one existing id or draft key.");
        }

        if (target.ExistingId is { } existingId)
        {
            if (!existingTargets.TryGetValue(existingId, out var collection) ||
                (requiredKind is { } expectedKind && collection.Kind != expectedKind))
            {
                return TargetValidation.Invalid(
                    MediaOrganizationConflictKind.InvalidTarget,
                    $"Collection target '{existingId}' was missing or had the wrong type.");
            }

            return TargetValidation.Valid;
        }

        var draftKey = target.DraftKey!.Trim();
        if (!drafts.TryGetValue(draftKey, out var draft) ||
            (requiredKind is { } expectedDraftKind && draft.Kind != expectedDraftKind))
        {
            return TargetValidation.Invalid(
                MediaOrganizationConflictKind.InvalidTarget,
                $"Draft target '{draftKey}' was missing or had the wrong type.");
        }

        return TargetValidation.Valid;
    }

    private static IReadOnlyList<MediaOrganizationAssignment> ValidatePreviewRequest(
        MediaOrganizationPreviewRequest request,
        bool requireExpectedRevision = true)
    {
        if (request.Assignments.Count == 0)
        {
            throw new ArgumentException("At least one assignment is required.", nameof(request));
        }

        var itemIds = new HashSet<Guid>();
        foreach (var assignment in request.Assignments)
        {
            ArgumentNullException.ThrowIfNull(assignment);
            if (assignment.ItemId == Guid.Empty || !itemIds.Add(assignment.ItemId))
            {
                throw new ArgumentException(
                    "Assignments require distinct, non-empty media item ids.",
                    nameof(request));
            }

            if (requireExpectedRevision && string.IsNullOrWhiteSpace(assignment.ExpectedRevision))
            {
                throw new ArgumentException("Every assignment requires an expected revision.", nameof(request));
            }

            ValidateTargetRef(assignment.CollectionTarget, nameof(request));
            ValidateTargetRef(assignment.SeasonTarget, nameof(request));
        }

        var draftKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var draft in request.DraftTargets)
        {
            ArgumentNullException.ThrowIfNull(draft);
            var key = NormalizeDraftKey(draft.DraftKey);
            if (!draftKeys.Add(key))
            {
                throw new ArgumentException($"Duplicate draft target key '{key}'.", nameof(request));
            }

            if (!CollectionKinds.Contains(draft.Kind))
            {
                throw new ArgumentOutOfRangeException(nameof(request), draft.Kind, "Invalid draft target kind.");
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(draft.Name);
            ValidateTargetRef(draft.Parent, nameof(request));
            _ = NormalizeDraftExternalIds(draft.ExternalIds, nameof(request));
            if (draft.Kind == MediaItemKind.TvSeason)
            {
                if (draft.Parent is null)
                {
                    throw new ArgumentException("A TV season draft requires a parent series.", nameof(request));
                }

                ValidateIndex(draft.IndexNumber, "season");
            }
            else if (draft.Parent is not null || draft.IndexNumber is not null)
            {
                throw new ArgumentException(
                    "Only TV season drafts can have a parent or season number.",
                    nameof(request));
            }
        }

        return request.Assignments;
    }

    private static void MarkSharedDraftConflicts(
        IReadOnlyCollection<MediaOrganizationAssignment> assignments,
        IReadOnlyDictionary<string, MediaOrganizationDraftTarget> drafts,
        IDictionary<Guid, MediaOrganizationPreviewItem> results)
    {
        foreach (var draftKey in drafts.Keys)
        {
            var consumers = assignments
                .Where(assignment =>
                    string.Equals(assignment.CollectionTarget?.DraftKey?.Trim(), draftKey, StringComparison.Ordinal) ||
                    string.Equals(assignment.SeasonTarget?.DraftKey?.Trim(), draftKey, StringComparison.Ordinal))
                .ToList();
            var hasConflictingConsumer = consumers.Any(assignment => !results[assignment.ItemId].IsValid);
            if (!hasConflictingConsumer)
            {
                continue;
            }

            foreach (var assignment in consumers)
            {
                var current = results[assignment.ItemId];
                results[assignment.ItemId] = current with
                {
                    IsValid = false,
                    ConflictKind = MediaOrganizationConflictKind.DraftConflict,
                    ConflictMessage = $"Draft target '{draftKey}' has a conflicting dependent item."
                };
            }
        }
    }

    public async Task<MediaOrganizationCommitResult> CommitAsync(
        MediaOrganizationCommitRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PreviewToken);
        if (context.HasPendingChanges)
        {
            throw new InvalidOperationException(
                "Pending database changes must be saved before media can be organized.");
        }

        context.ChangeTracker.Clear();
        await using var transaction = await OrganizationWriteTransaction.CreateAsync(context, cancellationToken);
        try
        {
            var result = await CommitCoreAsync(
                request.PreviewRequest,
                request.PreviewToken,
                MediaOrganizationOperationKind.Organize,
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            context.ChangeTracker.Clear();
        }
    }

    public async Task<MediaOrganizationAutoResolveResult> AutoResolveAsync(
        MediaOrganizationAutoResolveRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ItemIds.Count == 0)
        {
            return new MediaOrganizationAutoResolveResult();
        }

        var ids = ValidateIds(request.ItemIds, nameof(request.ItemIds));
        var found = await context.MediaItems.AsNoTracking()
            .Where(item => ids.Contains(item.Id))
            .Select(item => item.Id)
            .ToListAsync(cancellationToken);
        EnsureAllFound(ids, found, "automatic organization");

        var inbox = await LoadInboxItemsAsync(ids, includeEvidenceDetails: false, cancellationToken);
        var assignments = new List<MediaOrganizationAssignment>(ids.Length);
        var drafts = new Dictionary<string, MediaOrganizationDraftTarget>(StringComparer.Ordinal);
        var appliedIds = new HashSet<Guid>();
        var independentIds = new HashSet<Guid>();
        var needsAttention = 0;

        foreach (var itemId in ids)
        {
            var item = inbox[itemId];
            if (item.ResolutionOrigin == MediaOrganizationResolutionOrigin.User &&
                item.Resolution != MediaOrganizationResolutionKind.None)
            {
                continue;
            }

            var bestConfidence = item.Suggestions
                .Select(suggestion => suggestion.Confidence)
                .DefaultIfEmpty(MediaOrganizationConfidence.None)
                .Max();
            var best = item.Suggestions
                .Where(suggestion => suggestion.Confidence == bestConfidence)
                .ToArray();
            if (bestConfidence is MediaOrganizationConfidence.Exact or MediaOrganizationConfidence.High &&
                best.Length == 1 &&
                TryCreateAutomaticAssignment(item, best[0], drafts, out var assignment))
            {
                assignments.Add(assignment);
                appliedIds.Add(itemId);
                continue;
            }

            if (item.Suggestions.Count == 0 &&
                CanRemainIndependent(item.ItemKind) &&
                item.Issues.All(issue => issue == MediaOrganizationIssueKind.Ungrouped))
            {
                assignments.Add(new MediaOrganizationAssignment
                {
                    ItemId = item.ItemId,
                    ExpectedRevision = item.Revision,
                    ExpectedEvidenceFingerprint = item.EvidenceFingerprint,
                    TargetKind = item.ItemKind,
                    Resolution = MediaOrganizationResolutionKind.KeepIndependent,
                    ResolutionOrigin = MediaOrganizationResolutionOrigin.SystemDefault
                });
                independentIds.Add(itemId);
                continue;
            }

            needsAttention++;
        }

        if (assignments.Count == 0)
        {
            return new MediaOrganizationAutoResolveResult
            {
                NeedsAttentionCount = needsAttention
            };
        }

        if (context.HasPendingChanges)
        {
            throw new InvalidOperationException(
                "Pending database changes must be saved before media can be organized automatically.");
        }

        var previewRequest = new MediaOrganizationPreviewRequest
        {
            Assignments = assignments,
            DraftTargets = drafts.Values.ToArray(),
            Description = "Automatic local organization"
        };
        context.ChangeTracker.Clear();
        await using var transaction = await OrganizationWriteTransaction.CreateAsync(context, cancellationToken);
        try
        {
            var preview = await BuildPreviewAsync(previewRequest, cancellationToken);
            var validIds = preview.Items.Where(item => item.IsValid).Select(item => item.ItemId).ToHashSet();
            var committed = await CommitCoreAsync(
                previewRequest,
                preview.PreviewToken,
                MediaOrganizationOperationKind.AutoOrganize,
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new MediaOrganizationAutoResolveResult
            {
                OperationId = committed.OperationId,
                AppliedCount = appliedIds.Count(validIds.Contains),
                KeptIndependentCount = independentIds.Count(validIds.Contains),
                NeedsAttentionCount = needsAttention + committed.ExcludedCount,
                ConflictCount = committed.ExcludedCount
            };
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            context.ChangeTracker.Clear();
        }
    }

    public Task<MediaOrganizationPreviewResult> PreviewImportAsync(
        MediaOrganizationImportPreviewRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ReadPreviewAsync(() => PreviewImportCoreAsync(request, cancellationToken), cancellationToken);
    }

    private async Task<T> ReadPreviewAsync<T>(
        Func<Task<T>> read, CancellationToken token)
    {
        if (context.Database.CurrentTransaction is not null) return await read();
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var result = await read();
        await transaction.CommitAsync(token);
        return result;
    }

    private async Task<MediaOrganizationPreviewResult> PreviewImportCoreAsync(
        MediaOrganizationImportPreviewRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidatePreviewRequest(request.Organization, requireExpectedRevision: false);
        var items = ValidateImportItems(request.Items, allowUnpreparedDerived: true);
        var assignments = request.Organization.Assignments.ToDictionary(value => value.ItemId);
        if (assignments.Keys.Except(items.Keys).Any() || items.Keys.Except(assignments.Keys).Any())
        {
            throw new ArgumentException(
                "Every imported item must have exactly one organization assignment.",
                nameof(request));
        }

        var normalizedPaths = items.Values
            .Select(item => RequirePrimaryMediaFile(item).NormalizedPath)
            .ToArray();
        var existingPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var batch in normalizedPaths.Distinct().Chunk(400))
            existingPaths.UnionWith(await FileLocationLookup.Files(context, batch).AsNoTracking()
                .Where(file => file.VersionParts.Any())
                .Select(file => file.NormalizedPath).ToListAsync(cancellationToken));
        var drafts = request.Organization.DraftTargets.ToDictionary(
            draft => draft.DraftKey.Trim(),
            StringComparer.Ordinal);
        var existingTargetIds = request.Organization.Assignments
            .SelectMany(assignment => new[]
            {
                assignment.CollectionTarget?.ExistingId,
                assignment.SeasonTarget?.ExistingId
            })
            .Concat(drafts.Values.Select(draft => draft.Parent?.ExistingId))
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        var existingTargets = await context.MediaItems.AsNoTracking()
            .Where(item => existingTargetIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        var rootIds = items.Values
            .Select(item => RequirePrimaryMediaFile(item).Discovery?.RootId)
            .Where(rootId => rootId is not null)
            .Select(rootId => rootId!.Value)
            .Distinct()
            .ToArray();
        var rootLibraries = await context.MediaLibraryRoots.AsNoTracking()
            .Where(root => rootIds.Contains(root.Id))
            .Select(root => new { root.Id, root.MediaLibraryId, root.MediaLibrary.ItemKind })
            .ToDictionaryAsync(root => root.Id, cancellationToken);
        var results = new List<MediaOrganizationPreviewItem>(items.Count);
        foreach (var item in items.Values)
        {
            var importFile = RequirePrimaryMediaFile(item);
            var assignment = assignments[item.Id];
            var currentRevision = Fingerprint(CreateSnapshot(item, null));
            var rootLibrary = importFile.Discovery?.RootId is { } rootId
                ? rootLibraries.GetValueOrDefault(rootId)
                : null;
            MediaOrganizationPreviewItem result;
            if (existingPaths.Contains(importFile.NormalizedPath))
            {
                result = Conflict(
                    assignment,
                    item.Kind,
                    MediaOrganizationConflictKind.InvalidTarget,
                    "The imported path already exists in the media library.");
            }
            else if (!string.IsNullOrWhiteSpace(assignment.ExpectedRevision) &&
                !string.Equals(currentRevision, assignment.ExpectedRevision, StringComparison.Ordinal))
            {
                result = Conflict(
                    assignment,
                    item.Kind,
                    MediaOrganizationConflictKind.StaleItem,
                    "The import preview changed after it was created.");
            }
            else if (!IsPlayableKind(item.Kind) || !IsPlayableKind(assignment.TargetKind))
            {
                result = Conflict(
                    assignment,
                    item.Kind,
                    MediaOrganizationConflictKind.InvalidTarget,
                    "Only playable audio and video items can be imported.");
            }
            else if (GetFamily(item.Kind) != GetFamily(assignment.TargetKind))
            {
                result = Conflict(
                    assignment,
                    item.Kind,
                    MediaOrganizationConflictKind.CrossFamilyCategory,
                    "The detected media family does not match the selected category.");
            }
            else if (assignment.TargetKind == MediaItemKind.Music && assignment.CollectionTarget is null)
            {
                result = Conflict(assignment, item.Kind, MediaOrganizationConflictKind.InvalidTarget, MusicAlbumRules.Required);
            }
            else if (importFile.Discovery?.RootId is not null && rootLibrary is null)
            {
                result = Conflict(
                    assignment,
                    item.Kind,
                    MediaOrganizationConflictKind.InvalidTarget,
                    "The imported file references an unavailable library record.");
            }
            else if ((assignment.Resolution is MediaOrganizationResolutionKind.KeepIndependent or
                MediaOrganizationResolutionKind.KeepCurrent) &&
                (assignment.TargetKind != item.Kind || assignment.CollectionTarget is not null ||
                 assignment.SeasonTarget is not null))
            {
                result = Conflict(
                    assignment,
                    item.Kind,
                    MediaOrganizationConflictKind.InvalidTarget,
                    "Keep decisions cannot change category or collection.");
            }
            else
            {
                var requiredCollectionKind = GetCollectionKind(assignment.TargetKind);
                if (requiredCollectionKind is null &&
                    (assignment.CollectionTarget is not null || assignment.SeasonTarget is not null))
                {
                    result = Conflict(
                        assignment,
                        item.Kind,
                        MediaOrganizationConflictKind.InvalidTarget,
                        $"Category '{assignment.TargetKind}' does not support a collection target.");
                    results.Add(EnrichPreviewItem(result, assignment, item, drafts, existingTargets));
                    continue;
                }

                var collectionValidation = await ValidateTargetAsync(
                    assignment.CollectionTarget,
                    requiredCollectionKind,
                    drafts,
                    existingTargets,
                    cancellationToken);
                var seasonValidation = await ValidateTargetAsync(
                    assignment.SeasonTarget,
                    assignment.SeasonTarget is null ? null : MediaItemKind.TvSeason,
                    drafts,
                    existingTargets,
                    cancellationToken);
                if (!collectionValidation.IsValid)
                {
                    result = Conflict(
                        assignment,
                        item.Kind,
                        collectionValidation.ConflictKind,
                        collectionValidation.Message!);
                }
                else if (!seasonValidation.IsValid ||
                    (assignment.SeasonTarget is not null &&
                        (assignment.TargetKind != MediaItemKind.TvEpisode ||
                         assignment.CollectionTarget is null ||
                         !SeasonBelongsToCollection(
                             assignment.CollectionTarget,
                             assignment.SeasonTarget,
                             drafts,
                             existingTargets))))
                {
                    result = Conflict(
                        assignment,
                        item.Kind,
                        seasonValidation.IsValid
                            ? MediaOrganizationConflictKind.InvalidTarget
                            : seasonValidation.ConflictKind,
                        seasonValidation.Message ?? "The TV season target is incompatible with the series target.");
                }
                else
                {
                    result = Valid(
                        assignment,
                        item.Kind,
                        null,
                        null,
                        BuildChanges(assignment, item, null, null));
                }
            }

            results.Add(EnrichPreviewItem(result, assignment, item, drafts, existingTargets));
        }

        MarkImportDraftConflicts(request.Organization, results);
        var draftTargets = await BuildPreviewDraftTargetsAsync(
            request.Organization,
            results,
            cancellationToken);
        return new MediaOrganizationPreviewResult
        {
            PreviewToken = CreateImportPreviewToken(request.Organization, items.Values,
                await ReadReferencedRevisionsAsync(request.Organization, cancellationToken),
                await ReadImportInventoryFingerprintAsync(items.Values, cancellationToken)),
            Items = results,
            DraftTargets = draftTargets
        };
    }

    public async Task<MediaOrganizationCommitResult> CommitImportAsync(
        MediaOrganizationImportCommitRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PreviewToken);
        if (context.HasPendingChanges)
        {
            throw new InvalidOperationException(
                "Pending database changes must be saved before media can be imported.");
        }

        ProbeDerivedArtworkPreparation.Prepare(context, request.PreviewRequest.Items, cancellationToken);
        context.ChangeTracker.Clear();
        await using var transaction = await OrganizationWriteTransaction.CreateAsync(context, cancellationToken);
        try
        {
            var preview = await PreviewImportAsync(request.PreviewRequest, cancellationToken);
            if (!string.Equals(preview.PreviewToken, request.PreviewToken, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The import preview token is invalid.");
            }

            var validIds = preview.Items.Where(item => item.IsValid).Select(item => item.ItemId).ToHashSet();
            if (validIds.Count == 0)
            {
                await transaction.CommitAsync(cancellationToken);
                return new MediaOrganizationCommitResult
                {
                    ExcludedCount = preview.ConflictCount,
                    Conflicts = preview.Items.Where(item => !item.IsValid).ToList()
                };
            }

            var importedItems = ValidateImportItems(request.PreviewRequest.Items);
            var acceptedItems = importedItems.Values.Where(item => validIds.Contains(item.Id)).ToArray();
            foreach (var item in acceptedItems) PrepareImportedItem(item);
            var discoveredFiles = await LoadDiscoveredFilesAsync(acceptedItems, cancellationToken);
            foreach (var item in acceptedItems)
            {
                AdoptDiscoveredFiles(item, discoveredFiles);
                // Draft files are a construction buffer. Persist playback ownership only
                // through version parts, including files adopted from the discovery inventory.
                foreach (var part in item.Versions.SelectMany(version => version.Parts))
                {
                    part.AssociationSource = MediaFileAssociationSource.User;
                    part.AssociationConfidence = MediaOrganizationConfidence.Exact;
                }
                foreach (var image in item.Artwork)
                    image.Asset = await new ArtworkAssetStore(context).ResolveAsync(image.Asset, cancellationToken);
                await ProbeDerivedArtworkPreparation.ResolveImagesAsync(context, item, cancellationToken);
                context.MediaItems.Add(item);
            }

            await context.SaveChangesAsync(cancellationToken);
            context.ChangeTracker.Clear();
            var persistedInputs = new Dictionary<Guid, MediaOrganizationSuggestionInput>();
            foreach (var batch in validIds.Chunk(MaximumSuggestionInputPageSize))
            {
                var batchInputs = await GetSuggestionInputsAsync(
                    new MediaOrganizationSuggestionInputQuery
                    {
                        ItemIds = batch,
                        Take = batch.Length
                    },
                    cancellationToken);
                foreach (var input in batchInputs.Items)
                {
                    persistedInputs.Add(input.ItemId, input);
                }
            }
            foreach (var input in persistedInputs.Values)
            {
                var evidenceFingerprint = CreateImportEvidenceFingerprint(input);
                context.MediaOrganizationEvidences.Add(new MediaOrganizationEvidence
                {
                    ItemId = input.ItemId,
                    Fingerprint = evidenceFingerprint,
                    PayloadJson = JsonSerializer.Serialize(new
                    {
                        source = "import",
                        input.Path,
                        input.ItemKind,
                        input.Artist,
                        input.Album,
                        input.IndexNumber,
                        input.ParentIndexNumber,
                        input.ExternalIds
                    }),
                    DateObserved = DateTimeOffset.UtcNow
                });
            }

            await context.SaveChangesAsync(cancellationToken);
            var validRequest = new MediaOrganizationPreviewRequest
            {
                Assignments = request.PreviewRequest.Organization.Assignments
                    .Where(assignment => validIds.Contains(assignment.ItemId))
                    .Select(assignment => WithExpectedRevision(assignment,
                        persistedInputs[assignment.ItemId].Revision))
                    .ToList(),
                DraftTargets = request.PreviewRequest.Organization.DraftTargets,
                Description = request.PreviewRequest.Organization.Description
            };
            var persistedPreview = await BuildPreviewAsync(validRequest, cancellationToken);
            var committed = await CommitCoreAsync(
                validRequest,
                persistedPreview.PreviewToken,
                MediaOrganizationOperationKind.Import,
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new MediaOrganizationCommitResult
            {
                OperationId = committed.OperationId,
                CommittedCount = committed.CommittedCount,
                ExcludedCount = preview.ConflictCount + committed.ExcludedCount,
                Conflicts = preview.Items.Where(item => !item.IsValid)
                    .Concat(committed.Conflicts)
                    .ToList(),
                CreatedTargets = committed.CreatedTargets
            };
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            context.ChangeTracker.Clear();
        }
    }

    private async Task<MediaOrganizationCommitResult> CommitCoreAsync(
        MediaOrganizationPreviewRequest request,
        string previewToken,
        MediaOrganizationOperationKind operationKind,
        CancellationToken cancellationToken)
    {
        var preview = await BuildPreviewAsync(request, cancellationToken);
        if (!string.Equals(preview.PreviewToken, previewToken, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The organization preview token is invalid.");
        }

        var conflicts = preview.Items.Where(item => !item.IsValid).ToList();
        var validIds = preview.Items.Where(item => item.IsValid).Select(item => item.ItemId).ToHashSet();
        if (validIds.Count == 0)
        {
            return new MediaOrganizationCommitResult
            {
                ExcludedCount = conflicts.Count,
                Conflicts = conflicts
            };
        }

        var validAssignments = request.Assignments
            .Where(assignment => validIds.Contains(assignment.ItemId))
            .ToList();
        var entities = await LoadItemsAsync(validIds, includeTagsAndExternalIds: false, cancellationToken);
        var resolutions = await context.MediaOrganizationResolutions
            .AsNoTracking()
            .Where(resolution => validIds.Contains(resolution.ItemId))
            .ToDictionaryAsync(resolution => resolution.ItemId, cancellationToken);
        var evidence = await context.MediaOrganizationEvidences
            .AsNoTracking()
            .Where(value => validIds.Contains(value.ItemId))
            .ToDictionaryAsync(value => value.ItemId, cancellationToken);
        var drafts = request.DraftTargets.ToDictionary(
            draft => draft.DraftKey.Trim(),
            StringComparer.Ordinal);
        var createdTargets = await CreateReferencedDraftTargetsAsync(
            validAssignments,
            drafts,
            entities,
            cancellationToken);
        var albumIds = validAssignments.Where(assignment => assignment.TargetKind == MediaItemKind.Music &&
                assignment.Resolution is not (MediaOrganizationResolutionKind.KeepIndependent or MediaOrganizationResolutionKind.KeepCurrent))
            .Select(assignment => ResolveTargetId(assignment.CollectionTarget, createdTargets)).OfType<Guid>().Distinct().ToArray();
        var albumNames = new Dictionary<Guid, string>();
        foreach (var batch in albumIds.Chunk(400))
        {
            var names = await context.MediaItems.IgnoreAutoIncludes().AsNoTracking()
                .TagWith("Koukei organization: album name batch")
                .Where(item => batch.Contains(item.Id)).Select(item => new { item.Id, item.Name }).ToListAsync(cancellationToken);
            foreach (var name in names) albumNames.Add(name.Id, name.Name);
        }
        EnsureAllFound(albumIds, albumNames.Keys.ToArray(), "album target");
        var operation = new MediaOrganizationOperation
        {
            Kind = operationKind,
            Status = conflicts.Count == 0
                ? MediaOrganizationOperationStatus.Completed
                : MediaOrganizationOperationStatus.PartiallyCompleted,
            Description = NormalizeOptional(request.Description),
            AppliedCount = validAssignments.Count,
            ExcludedCount = conflicts.Count
        };
        var beforeSnapshots = validAssignments.ToDictionary(assignment => assignment.ItemId,
            assignment => CreateSnapshot(entities[assignment.ItemId], resolutions.GetValueOrDefault(assignment.ItemId)));

        foreach (var assignment in validAssignments)
        {
            var item = entities[assignment.ItemId];
            var before = beforeSnapshots[item.Id];
            var collectionId = ResolveTargetId(assignment.CollectionTarget, createdTargets);
            var seasonId = ResolveTargetId(assignment.SeasonTarget, createdTargets);
            if (assignment.Resolution is not (MediaOrganizationResolutionKind.KeepIndependent or
                MediaOrganizationResolutionKind.KeepCurrent))
            {
                await ApplyItemAssignmentSqlAsync(
                    before,
                    assignment,
                    collectionId,
                    seasonId,
                    assignment.TargetKind == MediaItemKind.Music && collectionId is { } albumId ? albumNames[albumId] : null,
                    cancellationToken);
            }

            var evidenceFingerprint = evidence.GetValueOrDefault(item.Id)?.Fingerprint ??
                assignment.ExpectedEvidenceFingerprint ?? string.Empty;
            await UpsertResolutionAsync(
                item.Id,
                assignment.Resolution,
                assignment.ResolutionOrigin,
                evidenceFingerprint,
                operation.Id,
                cancellationToken);
        }

        // Capture the completed transaction state, including revisions changed by
        // a later assignment affecting another endpoint of the same relation.
        var afterSnapshots = await LoadSnapshotsAsync(validIds, cancellationToken);
        foreach (var assignment in validAssignments)
        {
            var before = beforeSnapshots[assignment.ItemId];
            var after = afterSnapshots[assignment.ItemId];
            operation.Items.Add(new MediaOrganizationOperationItem
            {
                ItemId = assignment.ItemId,
                BeforeSnapshotJson = JsonSerializer.Serialize(before, SnapshotJsonOptions),
                AfterSnapshotJson = JsonSerializer.Serialize(after, SnapshotJsonOptions),
                ExpectedAfterFingerprint = Fingerprint(after)
            });
        }

        foreach (var created in createdTargets.Values.DistinctBy(value => value.Id))
        {
            // Membership changes also revise the collection; capture the completed aggregate.
            var structureSnapshot = await LoadStructureSnapshotAsync(created.Id, cancellationToken);
            operation.Structures.Add(new MediaOrganizationOperationStructure
            {
                CollectionId = created.Id,
                CollectionKind = created.Kind,
                WasCreated = true,
                SnapshotJson = JsonSerializer.Serialize(structureSnapshot, SnapshotJsonOptions),
                ExpectedFingerprint = Fingerprint(structureSnapshot)
            });
        }

        context.MediaOrganizationOperations.Add(operation);
        await context.SaveChangesAsync(cancellationToken);
        return new MediaOrganizationCommitResult
        {
            OperationId = operation.Id,
            CommittedCount = validAssignments.Count,
            ExcludedCount = conflicts.Count,
            Conflicts = conflicts,
            CreatedTargets = createdTargets.ToDictionary(pair => pair.Key, pair => pair.Value.Id)
        };
    }

    private async Task<Dictionary<string, MediaItem>> CreateReferencedDraftTargetsAsync(
        IReadOnlyCollection<MediaOrganizationAssignment> assignments,
        IReadOnlyDictionary<string, MediaOrganizationDraftTarget> drafts,
        IReadOnlyDictionary<Guid, MediaItem> items,
        CancellationToken cancellationToken)
    {
        var referencedKeys = assignments
            .SelectMany(assignment => new[]
            {
                assignment.CollectionTarget?.DraftKey,
                assignment.SeasonTarget?.DraftKey
            })
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key!.Trim())
            .ToHashSet(StringComparer.Ordinal);
        foreach (var key in referencedKeys.ToArray())
        {
            if (drafts.TryGetValue(key, out var draft) &&
                !string.IsNullOrWhiteSpace(draft.Parent?.DraftKey))
            {
                referencedKeys.Add(draft.Parent.DraftKey.Trim());
            }
        }

        var created = new Dictionary<string, MediaItem>(StringComparer.Ordinal);
        foreach (var key in referencedKeys.Where(key => drafts[key].Kind != MediaItemKind.TvSeason))
        {
            var draft = drafts[key];
            var collection = CreateTopLevelCollection(draft.Kind, draft.Name);
            AddExternalIds(
                collection,
                await ResolveDraftExternalIdsAsync(key, draft, season: false, cancellationToken));
            context.MediaItems.Add(collection);
            created.Add(key, collection);
        }

        await context.SaveChangesAsync(cancellationToken);
        foreach (var key in referencedKeys.Where(key => drafts[key].Kind == MediaItemKind.TvSeason))
        {
            var draft = drafts[key];
            var parentId = ResolveTargetId(draft.Parent, created)
                ?? throw new InvalidOperationException($"TV season draft '{key}' has no parent series.");
            if (!await context.TvSeries.AnyAsync(series => series.Id == parentId, cancellationToken))
            {
                throw new InvalidOperationException(
                    $"TV season draft '{key}' references missing TV series '{parentId}'.");
            }

            if (draft.IndexNumber is { } indexNumber && await context.TvSeasons.AnyAsync(
                    season => (season.Membership == null ? (Guid?)null : season.Membership.ParentId) == parentId && season.IndexNumber == indexNumber,
                    cancellationToken))
            {
                throw new InvalidOperationException(
                    $"TV series '{parentId}' already contains season number '{indexNumber}'.");
            }

            var season = new TvSeason
            {
                Name = NormalizeName(draft.Name),
                SortName = NormalizeName(draft.Name).ToUpperInvariant(),
                Membership =Koukei.Data.Entities.MediaMembership.Create(parentId),
                IndexNumber = draft.IndexNumber
            };
            AddExternalIds(
                season,
                await ResolveDraftExternalIdsAsync(key, draft, season: true, cancellationToken));
            context.TvSeasons.Add(season);
            created.Add(key, season);
        }

        await context.SaveChangesAsync(cancellationToken);
        return created;
    }

    private async Task ApplyItemAssignmentSqlAsync(
        OrganizationItemSnapshot before,
        MediaOrganizationAssignment assignment,
        Guid? collectionId,
        Guid? seasonId,
        string? collectionName,
        CancellationToken cancellationToken)
    {
        if (before.Kind != assignment.TargetKind)
        {
            var changed = await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "MediaItems"
                SET "ItemKind" = {(int)assignment.TargetKind},
                    "ParentIndexNumber" = NULL,
                    "AlbumTitle" = CASE WHEN "ItemKind" = 12 AND EXISTS (SELECT 1 FROM MediaMembership WHERE ChildId = MediaItems.Id) THEN NULL ELSE "AlbumTitle" END,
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
                WHERE "Id" = {assignment.ItemId}
                """, cancellationToken);
            if (changed != 1)
            {
                throw new InvalidOperationException($"Media item '{assignment.ItemId}' could not be reclassified.");
            }
            await new MediaRelationStore(context).PruneInvalidAsync(assignment.ItemId, cancellationToken);
        }

        var directParent = assignment.TargetKind switch
        {
            MediaItemKind.TvEpisode => seasonId ?? collectionId,
            MediaItemKind.Music or MediaItemKind.AudioBook or MediaItemKind.RadioEpisode or MediaItemKind.Movie => collectionId,
            _ => (Guid?)null
        };
        await MediaMembershipWriter.SetAsync(context, assignment.ItemId, directParent, cancellationToken);
        switch (assignment.TargetKind)
        {
            case MediaItemKind.Music:
                if (collectionId is null) throw new InvalidOperationException(MusicAlbumRules.Required);
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "MediaItems"
                    SET "AlbumTitle" = {collectionName},
                        "TrackNumber" = {assignment.IndexNumber}, "IndexNumber" = {assignment.IndexNumber},
                        "ParentIndexNumber" = {assignment.ParentIndexNumber}
                    WHERE "Id" = {assignment.ItemId}
                    """, cancellationToken);
                break;
            case MediaItemKind.AudioBook:
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "MediaItems"
                    SET "VolumeNumber" = {assignment.IndexNumber},
                        "IndexNumber" = {assignment.IndexNumber}, "ParentIndexNumber" = NULL
                    WHERE "Id" = {assignment.ItemId}
                    """, cancellationToken);
                break;
            case MediaItemKind.RadioEpisode:
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "MediaItems"
                    SET "EpisodeNumber" = {assignment.IndexNumber},
                        "SeasonNumber" = {assignment.ParentIndexNumber}, "IndexNumber" = {assignment.IndexNumber},
                        "ParentIndexNumber" = {assignment.ParentIndexNumber}
                    WHERE "Id" = {assignment.ItemId}
                    """, cancellationToken);
                break;
            case MediaItemKind.Movie:
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "MediaItems"
                    SET "ParentIndexNumber" = NULL
                    WHERE "Id" = {assignment.ItemId}
                    """, cancellationToken);
                break;
            case MediaItemKind.TvEpisode:
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "MediaItems"
                    SET "IndexNumber" = {assignment.IndexNumber},
                        "ParentIndexNumber" = {assignment.ParentIndexNumber}
                    WHERE "Id" = {assignment.ItemId}
                    """, cancellationToken);
                break;
            default:
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "MediaItems"
                    SET "ParentIndexNumber" = NULL
                    WHERE "Id" = {assignment.ItemId}
                    """, cancellationToken);
                break;
        }

        var now = DateTimeOffset.UtcNow;
        await context.MediaItems
            .Where(item => item.Id == assignment.ItemId)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(item => item.DateLastSaved, now),
                cancellationToken);
    }

    private async Task UpsertResolutionAsync(
        Guid itemId,
        MediaOrganizationResolutionKind resolutionKind,
        MediaOrganizationResolutionOrigin resolutionOrigin,
        string evidenceFingerprint,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var organizationStatus = resolutionOrigin == MediaOrganizationResolutionOrigin.User
            ? MediaOrganizationStatus.UserResolved
            : MediaOrganizationStatus.Resolved;
        await context.MediaItems
            .Where(item => item.Id == itemId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.OrganizationStatus, organizationStatus)
                .SetProperty(item => item.Revision, item => item.Revision + 1)
                .SetProperty(item => item.DateLastSaved, now), cancellationToken);
        var affected = await context.MediaOrganizationResolutions
            .Where(resolution => resolution.ItemId == itemId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(resolution => resolution.Kind, resolutionKind)
                .SetProperty(resolution => resolution.Origin, resolutionOrigin)
                .SetProperty(resolution => resolution.EvidenceFingerprint, evidenceFingerprint)
                .SetProperty(resolution => resolution.OperationId, operationId)
                .SetProperty(resolution => resolution.DateModified, now),
                cancellationToken);
        if (affected == 0)
        {
            context.MediaOrganizationResolutions.Add(new MediaOrganizationResolution
            {
                ItemId = itemId,
                Kind = resolutionKind,
                Origin = resolutionOrigin,
                EvidenceFingerprint = evidenceFingerprint,
                OperationId = operationId,
                DateModified = now
            });
            await context.SaveChangesAsync(cancellationToken);
        }
    }

    public Task<MediaOrganizationUndoPreview> PreviewUndoAsync(
        Guid operationId,
        IReadOnlyCollection<Guid>? itemIds = null,
        CancellationToken cancellationToken = default) =>
        ReadPreviewAsync(() => PreviewUndoCoreAsync(operationId, itemIds, cancellationToken), cancellationToken);

    private async Task<MediaOrganizationUndoPreview> PreviewUndoCoreAsync(
        Guid operationId,
        IReadOnlyCollection<Guid>? itemIds = null,
        CancellationToken cancellationToken = default)
    {
        if (operationId == Guid.Empty)
        {
            throw new ArgumentException("Operation id cannot be empty.", nameof(operationId));
        }

        var operation = await context.MediaOrganizationOperations
            .AsNoTracking()
            .Include(value => value.Items)
            .Include(value => value.Structures)
            .SingleOrDefaultAsync(value => value.Id == operationId, cancellationToken)
            ?? throw new InvalidOperationException($"Organization operation '{operationId}' was not found.");
        var selectedIds = itemIds is null
            ? operation.Items.Select(item => item.ItemId).ToHashSet()
            : ValidateIds(itemIds, nameof(itemIds)).ToHashSet();
        var unknown = selectedIds.Except(operation.Items.Select(item => item.ItemId)).ToArray();
        if (unknown.Length > 0)
        {
            throw new ArgumentException(
                $"Items are not part of operation '{operationId}': {string.Join(", ", unknown)}",
                nameof(itemIds));
        }

        var conflicts = new List<MediaOrganizationPreviewItem>();
        var revertible = new List<Guid>();
        var operationItems = operation.Items.ToDictionary(item => item.ItemId);
        var originalSnapshots = selectedIds.ToDictionary(id => id,
            id => DeserializeSnapshot(operationItems[id].BeforeSnapshotJson));
        var currentSnapshots = await LoadSnapshotsAsync(selectedIds, cancellationToken, requireAll: false);
        var existingAlbumIds = await LoadUndoAlbumIdsAsync(originalSnapshots.Values, cancellationToken);
        var restoreParentKinds = new Dictionary<Guid, MediaItemKind>();
        var restoreParentIds = originalSnapshots.Values.Where(x => x.Kind != MediaItemKind.Music)
            .Select(x => x.ParentId).OfType<Guid>().Distinct().ToArray();
        foreach (var batch in restoreParentIds.Chunk(400))
        {
            var parents = await context.MediaItems.IgnoreAutoIncludes().AsNoTracking()
                .TagWith("Koukei organization: undo parent types batch")
                .Where(x => batch.Contains(x.Id))
                .Select(x => new { x.Id, Kind = EF.Property<MediaItemKind>(x, "ItemKind") }).ToListAsync(cancellationToken);
            foreach (var parent in parents) restoreParentKinds.Add(parent.Id, parent.Kind);
        }
        foreach (var itemId in selectedIds)
        {
            var operationItem = operationItems[itemId];
            var after = DeserializeSnapshot(operationItem.AfterSnapshotJson);
            var current = currentSnapshots.GetValueOrDefault(itemId);
            var before = originalSnapshots[itemId];
            if (before.Kind == MediaItemKind.Music && (before.ParentId is null ||
                !existingAlbumIds.Contains(before.ParentId.Value)))
            {
                conflicts.Add(new MediaOrganizationPreviewItem { ItemId = itemId, CurrentKind = after.Kind,
                    TargetKind = before.Kind, IsValid = false, ConflictKind = MediaOrganizationConflictKind.InvalidTarget,
                    ConflictMessage = MusicAlbumRules.Required });
            }
            else if (before.Kind != MediaItemKind.Music && before.ParentId is { } restoreParent &&
                (!restoreParentKinds.TryGetValue(restoreParent, out var parentKind) ||
                    !MediaHierarchyStore.Allows(parentKind, before.Kind)))
            {
                conflicts.Add(new MediaOrganizationPreviewItem
                {
                    ItemId = itemId, CurrentKind = current?.Kind ?? MediaItemKind.Unknown, TargetKind = before.Kind,
                    IsValid = false, ConflictKind = MediaOrganizationConflictKind.InvalidTarget,
                    ConflictMessage = "The original parent no longer exists or cannot contain this media type."
                });
            }
            else if (current is null)
            {
                conflicts.Add(new MediaOrganizationPreviewItem
                {
                    ItemId = itemId,
                    CurrentKind = MediaItemKind.Unknown,
                    TargetKind = after.Kind,
                    IsValid = false,
                    ConflictKind = MediaOrganizationConflictKind.MissingItem,
                    ConflictMessage = "The media item no longer exists."
                });
            }
            else if (!string.Equals(
                Fingerprint(current),
                operationItem.ExpectedAfterFingerprint,
                StringComparison.Ordinal))
            {
                conflicts.Add(new MediaOrganizationPreviewItem
                {
                    ItemId = itemId,
                    CurrentKind = current.Kind,
                    TargetKind = DeserializeSnapshot(operationItem.BeforeSnapshotJson).Kind,
                    CurrentCollectionId = current.CollectionId,
                    CurrentSeasonId = current.SeasonId,
                    IsValid = false,
                    ConflictKind = MediaOrganizationConflictKind.StructureChanged,
                    ConflictMessage = "The media item changed after the operation completed."
                });
            }
            else
            {
                revertible.Add(itemId);
            }
        }

        var restoreSnapshots = revertible.ToDictionary(id => id,
            id => originalSnapshots[id]);
        var relatedIds = restoreSnapshots.Values.SelectMany(snapshot => snapshot.Relations)
            .SelectMany(relation => new[] { relation.SourceId, relation.TargetId }).Distinct().ToArray();
        var currentKinds = new Dictionary<Guid, MediaItemKind>();
        foreach (var batch in relatedIds.Chunk(400))
        {
            var kinds = await context.MediaItems.IgnoreAutoIncludes().AsNoTracking().Where(item => batch.Contains(item.Id))
                .Select(item => new { item.Id, Kind = EF.Property<MediaItemKind>(item, "ItemKind") }).ToListAsync(cancellationToken);
            foreach (var item in kinds) currentKinds.Add(item.Id, item.Kind);
        }
        bool changed;
        do
        {
            changed = false;
            foreach (var itemId in revertible.ToArray())
            {
                var before = restoreSnapshots[itemId];
                bool TryKind(Guid id, out MediaItemKind kind)
                {
                    if (restoreSnapshots.TryGetValue(id, out var restoring)) { kind = restoring.Kind; return true; }
                    return currentKinds.TryGetValue(id, out kind);
                }
                if (before.Relations.All(relation => TryKind(relation.SourceId, out var sourceKind) &&
                    TryKind(relation.TargetId, out var targetKind) && MediaRelationStore.Allows(relation.Kind, sourceKind, targetKind))) continue;
                revertible.Remove(itemId); restoreSnapshots.Remove(itemId); changed = true;
                conflicts.Add(new MediaOrganizationPreviewItem
                {
                    ItemId = itemId, CurrentKind = DeserializeSnapshot(operationItems[itemId].AfterSnapshotJson).Kind,
                    TargetKind = before.Kind, IsValid = false, ConflictKind = MediaOrganizationConflictKind.InvalidTarget,
                    ConflictMessage = "organization.undo.related-types"
                });
            }
        } while (changed);

        var deletableStructures = new List<Guid>();
        var retainedStructures = new List<Guid>();
        var revertibleSet = revertible.ToHashSet();
        foreach (var structure in operation.Structures.Where(value => value.WasCreated))
        {
            var current = await TryLoadStructureSnapshotAsync(structure.CollectionId, cancellationToken);
            if (current is null ||
                !string.Equals(Fingerprint(current), structure.ExpectedFingerprint, StringComparison.Ordinal))
            {
                retainedStructures.Add(structure.CollectionId);
                continue;
            }

            var memberIds = await GetCollectionMemberIdsAsync(
                structure.CollectionKind,
                structure.CollectionId,
                cancellationToken);
            var canRemoveMembers = memberIds.All(memberId =>
                revertibleSet.Contains(memberId) &&
                OperationMovesItemOutOfStructure(
                    operationItems[memberId],
                    structure.CollectionId));
            var externalChildren = structure.CollectionKind == MediaItemKind.TvSeries
                ? await context.TvSeasons.AsNoTracking().AnyAsync(season =>
                    (season.Membership == null ? (Guid?)null : season.Membership.ParentId) == structure.CollectionId &&
                    !operation.Structures.Any(value => value.WasCreated && value.CollectionId == season.Id),
                    cancellationToken)
                : false;
            if (canRemoveMembers && !externalChildren)
            {
                deletableStructures.Add(structure.CollectionId);
            }
            else
            {
                retainedStructures.Add(structure.CollectionId);
            }
        }

        var referenceRequest = new MediaOrganizationPreviewRequest
        {
            Assignments = selectedIds.Select(id => new MediaOrganizationAssignment
            {
                ItemId = id,
                CollectionTarget = originalSnapshots[id].ParentId is { } parent ? new() { ExistingId = parent } : null,
                SeasonTarget = originalSnapshots[id].RootAncestorId is { } root ? new() { ExistingId = root } : null
            }).ToArray()
        };
        var extraReferences = originalSnapshots.Values.SelectMany(snapshot => snapshot.Relations)
            .SelectMany(relation => new[] { relation.SourceId, relation.TargetId })
            .Concat(operation.Structures.Select(x => x.CollectionId)).Distinct().ToArray();
        var references = await ReadReferencedRevisionsAsync(referenceRequest, cancellationToken, extraReferences);
        var previewToken = Fingerprint(new
        {
            Contract = "media-organization-undo-preview-v1",
            operation.Id, operation.Kind, operation.Status, operation.RelatedOperationId,
            History = operation.Items.OrderBy(x => x.ItemId).Select(x => new
                { x.ItemId, x.BeforeSnapshotJson, x.AfterSnapshotJson, x.ExpectedAfterFingerprint }),
            Structures = operation.Structures.OrderBy(x => x.CollectionId).Select(x => new
                { x.CollectionId, x.CollectionKind, x.WasCreated, x.SnapshotJson, x.ExpectedFingerprint }),
            Selected = selectedIds.Order(),
            Current = currentSnapshots.OrderBy(x => x.Key).Select(x => new { Id = x.Key, Snapshot = Fingerprint(x.Value) }),
            References = references,
            Revertible = revertible.Order(), Conflicts = conflicts.OrderBy(x => x.ItemId),
            Deletable = deletableStructures.Order(), Retained = retainedStructures.Order()
        });
        return new MediaOrganizationUndoPreview
        {
            PreviewToken = previewToken,
            SelectedItemIds = selectedIds.Order().ToArray(),
            OperationId = operationId,
            RevertibleItemIds = revertible,
            Conflicts = conflicts,
            DeletableStructureIds = deletableStructures,
            RetainedStructureIds = retainedStructures
        };
    }

    public async Task<MediaOrganizationCommitResult> UndoAsync(
        MediaOrganizationUndoRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PreviewToken);
        if (context.HasPendingChanges)
        {
            throw new InvalidOperationException(
                "Pending database changes must be saved before an organization operation is undone.");
        }

        context.ChangeTracker.Clear();
        await using var transaction = await OrganizationWriteTransaction.CreateAsync(context, cancellationToken);
        try
        {
            var preview = await PreviewUndoAsync(request.OperationId, request.ItemIds, cancellationToken);
            if (!string.Equals(preview.PreviewToken, request.PreviewToken, StringComparison.Ordinal))
                throw new InvalidOperationException("The organization undo preview changed after confirmation.");
            var source = await context.MediaOrganizationOperations
                .Include(operation => operation.Items)
                .Include(operation => operation.Structures)
                .SingleAsync(operation => operation.Id == request.OperationId, cancellationToken);
            var sourceItems = source.Items.ToDictionary(item => item.ItemId);
            var undo = new MediaOrganizationOperation
            {
                Kind = MediaOrganizationOperationKind.Undo,
                Status = preview.Conflicts.Count == 0
                    ? MediaOrganizationOperationStatus.Completed
                    : MediaOrganizationOperationStatus.PartiallyCompleted,
                RelatedOperationId = source.Id,
                Description = NormalizeOptional(request.Description) ?? $"Undo {source.Id}",
                AppliedCount = preview.RevertibleItemIds.Count,
                ExcludedCount = preview.Conflicts.Count
            };

            var currentSnapshots = await LoadSnapshotsAsync(preview.RevertibleItemIds, cancellationToken);
            var originalSnapshots = preview.RevertibleItemIds.ToDictionary(itemId => itemId,
                itemId => DeserializeSnapshot(sourceItems[itemId].BeforeSnapshotJson));
            var existingAlbumIds = await LoadUndoAlbumIdsAsync(originalSnapshots.Values, cancellationToken);
            if (originalSnapshots.Values.Any(snapshot => snapshot.Kind == MediaItemKind.Music &&
                (snapshot.ParentId is null || !existingAlbumIds.Contains(snapshot.ParentId.Value))))
                throw new InvalidOperationException(MusicAlbumRules.Required);
            var evidenceFingerprints = new Dictionary<Guid, string>();
            if (source.Kind == MediaOrganizationOperationKind.AutoOrganize)
                foreach (var batch in preview.RevertibleItemIds.Chunk(400))
                {
                    var evidence = await context.MediaOrganizationEvidences.AsNoTracking()
                        .TagWith("Koukei organization: undo evidence batch")
                        .Where(value => batch.Contains(value.ItemId))
                        .Select(value => new { value.ItemId, value.Fingerprint }).ToListAsync(cancellationToken);
                    foreach (var value in evidence) evidenceFingerprints.Add(value.ItemId, value.Fingerprint);
                }
            foreach (var itemId in preview.RevertibleItemIds)
            {
                var before = originalSnapshots[itemId];
                await RestoreSnapshotFieldsAsync(before, cancellationToken);
                if (source.Kind == MediaOrganizationOperationKind.AutoOrganize)
                {
                    await UpsertResolutionAsync(
                        itemId,
                        MediaOrganizationResolutionKind.KeepCurrent,
                        MediaOrganizationResolutionOrigin.User,
                        evidenceFingerprints.GetValueOrDefault(itemId) ?? string.Empty,
                        undo.Id,
                        cancellationToken);
                }
            }

            // A restored edge is only valid once both selected endpoints have
            // their original types. Never make validity depend on selection order.
            foreach (var before in originalSnapshots.Values)
            {
                await new MediaRelationStore(context).RestoreAsync(before.ItemId, before.Relations, cancellationToken);
            }
            if (source.Kind != MediaOrganizationOperationKind.AutoOrganize)
                foreach (var before in originalSnapshots.Values)
                    await context.MediaItems.Where(item => item.Id == before.ItemId)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.DateLastSaved, before.DateLastSaved), cancellationToken);
            var restoredSnapshots = await LoadSnapshotsAsync(preview.RevertibleItemIds, cancellationToken);
            foreach (var itemId in preview.RevertibleItemIds)
            {
                var current = currentSnapshots[itemId];
                var restored = restoredSnapshots[itemId];
                undo.Items.Add(new MediaOrganizationOperationItem
                {
                    ItemId = itemId,
                    BeforeSnapshotJson = JsonSerializer.Serialize(current, SnapshotJsonOptions),
                    AfterSnapshotJson = JsonSerializer.Serialize(restored, SnapshotJsonOptions),
                    ExpectedAfterFingerprint = Fingerprint(restored)
                });
            }

            foreach (var structure in source.Structures
                .Where(value => value.WasCreated && preview.DeletableStructureIds.Contains(value.CollectionId))
                .OrderByDescending(value => value.CollectionKind == MediaItemKind.TvSeason))
            {
                // Preview checked the fingerprint inside this transaction. Restoring members above
                // legitimately changes the owner's revision and audit time, so only recheck emptiness.
                var current = await TryLoadStructureSnapshotAsync(structure.CollectionId, cancellationToken);
                if (current is null ||
                    await HasCollectionMembersAsync(
                        structure.CollectionKind,
                        structure.CollectionId,
                        cancellationToken) ||
                    (structure.CollectionKind == MediaItemKind.TvSeries && await context.TvSeasons
                        .AnyAsync(season => (season.Membership == null ? (Guid?)null : season.Membership.ParentId) == structure.CollectionId, cancellationToken)))
                {
                    continue;
                }

                await context.Database.ExecuteSqlInterpolatedAsync(
                    $"DELETE FROM \"MediaItems\" WHERE \"Id\" = {structure.CollectionId}",
                    cancellationToken);
            }

            context.MediaOrganizationOperations.Add(undo);
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new MediaOrganizationCommitResult
            {
                OperationId = undo.Id,
                CommittedCount = preview.RevertibleItemIds.Count,
                ExcludedCount = preview.Conflicts.Count,
                Conflicts = preview.Conflicts
            };
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            context.ChangeTracker.Clear();
        }
    }

    private IQueryable<MediaItem> CreateMemberQuery(MediaItemKind collectionKind, Guid collectionId)
    {
        return collectionKind switch
        {
            MediaItemKind.MusicAlbum => context.MusicTracks
                .Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == collectionId).Cast<MediaItem>(),
            MediaItemKind.AudioBookSeries => context.AudioBooks
                .Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == collectionId).Cast<MediaItem>(),
            MediaItemKind.Radio => context.RadioEpisodes
                .Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == collectionId).Cast<MediaItem>(),
            MediaItemKind.MovieSeries => context.Movies
                .Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == collectionId).Cast<MediaItem>(),
            MediaItemKind.TvSeries => context.TvEpisodes
                .Where(item => (item.Ancestry == null ? (Guid?)null : item.Ancestry.RootId) == collectionId).Cast<MediaItem>(),
            MediaItemKind.TvSeason => context.TvEpisodes
                .Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == collectionId).Cast<MediaItem>(),
            _ => throw new ArgumentOutOfRangeException(
                nameof(collectionKind),
                collectionKind,
                "Unsupported collection kind.")
        };
    }

    private async Task<Dictionary<Guid, OrganizationItemSnapshot>> LoadSnapshotsAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken, bool requireAll = true)
    {
        var snapshots = new Dictionary<Guid, OrganizationItemSnapshot>();
        foreach (var batch in ids.Distinct().Chunk(400))
        {
            var items = await context.MediaItems.IgnoreAutoIncludes().AsNoTrackingWithIdentityResolution()
                .TagWith("Koukei organization: snapshot item batch")
                .Where(item => batch.Contains(item.Id))
                .Include(item => item.Membership).ThenInclude(membership => membership!.Parent)
                .Include(item => item.Ancestry).ThenInclude(ancestry => ancestry!.Root)
                .Include(item => item.OutgoingRelations).Include(item => item.IncomingRelations)
                .AsSplitQuery().ToListAsync(cancellationToken);
            if (requireAll) EnsureAllFound(batch, items.Select(item => item.Id), "snapshot");
            var resolutions = await context.MediaOrganizationResolutions.AsNoTracking()
                .TagWith("Koukei organization: snapshot resolution batch")
                .Where(value => batch.Contains(value.ItemId)).ToDictionaryAsync(value => value.ItemId, cancellationToken);
            foreach (var item in items) snapshots.Add(item.Id, CreateSnapshot(item, resolutions.GetValueOrDefault(item.Id)));
        }
        return snapshots;
    }

    private static OrganizationItemSnapshot CreateSnapshot(
        MediaItem item,
        MediaOrganizationResolution? resolution)
    {
        return new OrganizationItemSnapshot
        {
            Revision = item.Revision,
            ItemId = item.Id,
            Kind = item.Kind,
            Relations = item.OutgoingRelations.Concat(item.IncomingRelations).OrderBy(x => x.Id)
                .Select(x => new MediaRelationValue(x.Id, x.SourceId, x.TargetId, x.Kind, x.SortOrder)).ToList(),
            ParentId = (item.Membership == null ? (Guid?)null : item.Membership.ParentId),
            RootAncestorId = (item.Ancestry == null ? (Guid?)null : item.Ancestry.RootId),
            ParentKind = (item.Membership == null ? null : item.Membership.Parent)?.Kind,
            RootKind = item.Ancestry?.Kind,
            IndexNumber = item.IndexNumber,
            ParentIndexNumber = item.ParentIndexNumber,
            EpisodeNumberText = (item as TvEpisode)?.EpisodeNumberText,
            EpisodeType = (item as TvEpisode)?.EpisodeType,
            AirsBeforeSeasonNumber = (item as TvEpisode)?.AirsBeforeSeasonNumber,
            AirsBeforeEpisodeNumber = (item as TvEpisode)?.AirsBeforeEpisodeNumber,
            AirsAfterSeasonNumber = (item as TvEpisode)?.AirsAfterSeasonNumber,
            AirsAfterEpisodeNumber = (item as TvEpisode)?.AirsAfterEpisodeNumber,
            DateLastSaved = item.DateLastSaved,
            AlbumTitle = (item as Audio)?.AlbumTitle,
            MusicReleaseDate = (item as Music)?.ReleaseDate,
            TrackNumber = (item as Music)?.TrackNumber,
            AudioBookReleaseDate = (item as AudioBook)?.ReleaseDate,
            VolumeNumber = (item as AudioBook)?.VolumeNumber,
            AudioRecordingDate = (item as AudioRecording)?.RecordingDate,
            AirDateBinary = ToProviderDateTimeOffset((item as RadioEpisode)?.AirDate),
            SeasonNumber = (item as RadioEpisode)?.SeasonNumber,
            EpisodeNumber = (item as RadioEpisode)?.EpisodeNumber,
            MoviePremiereDate = (item as Movie)?.PremiereDate,
            TvEpisodePremiereDateBinary = ToProviderDateTimeOffset((item as TvEpisode)?.PremiereDate),
            VideoRecordingDate = (item as VideoRecording)?.RecordingDate,
            ResolutionKind = resolution?.Kind ?? MediaOrganizationResolutionKind.None,
            ResolutionOrigin = resolution?.Origin ?? MediaOrganizationResolutionOrigin.User,
            ResolutionEvidenceFingerprint = resolution?.EvidenceFingerprint,
            ResolutionOperationId = resolution?.OperationId,
            ResolutionDateModified = resolution?.DateModified
        };
    }

    private async Task<HashSet<Guid>> LoadUndoAlbumIdsAsync(
        IEnumerable<OrganizationItemSnapshot> snapshots, CancellationToken cancellationToken)
    {
        var ids = snapshots.Where(snapshot => snapshot.Kind == MediaItemKind.Music)
            .Select(snapshot => snapshot.ParentId).OfType<Guid>().Distinct().ToArray();
        var found = new HashSet<Guid>();
        foreach (var batch in ids.Chunk(400))
            found.UnionWith(await context.MusicAlbums.IgnoreAutoIncludes().AsNoTracking()
                .TagWith("Koukei organization: undo album batch")
                .Where(album => batch.Contains(album.Id)).Select(album => album.Id).ToListAsync(cancellationToken));
        return found;
    }

    private async Task RestoreSnapshotFieldsAsync(
        OrganizationItemSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        var affected = await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "MediaItems"
            SET "ItemKind" = {(int)snapshot.Kind},
                "Revision" = "Revision" + 1,
                "IndexNumber" = {snapshot.IndexNumber},
                "ParentIndexNumber" = {snapshot.ParentIndexNumber},
                "EpisodeNumberText" = {snapshot.EpisodeNumberText},
                "EpisodeType" = {snapshot.EpisodeType},
                "AirsBeforeSeasonNumber" = {snapshot.AirsBeforeSeasonNumber},
                "AirsBeforeEpisodeNumber" = {snapshot.AirsBeforeEpisodeNumber},
                "AirsAfterSeasonNumber" = {snapshot.AirsAfterSeasonNumber},
                "AirsAfterEpisodeNumber" = {snapshot.AirsAfterEpisodeNumber},
                "AlbumTitle" = {snapshot.AlbumTitle},
                "MusicReleaseDate" = {snapshot.MusicReleaseDate},
                "TrackNumber" = {snapshot.TrackNumber},
                "AudioBookReleaseDate" = {snapshot.AudioBookReleaseDate},
                "VolumeNumber" = {snapshot.VolumeNumber},
                "RecordingDate" = {snapshot.AudioRecordingDate},
                "AirDate" = {snapshot.AirDateBinary},
                "SeasonNumber" = {snapshot.SeasonNumber},
                "EpisodeNumber" = {snapshot.EpisodeNumber},
                "MoviePremiereDate" = {snapshot.MoviePremiereDate},
                "TvEpisodePremiereDate" = {snapshot.TvEpisodePremiereDateBinary},
                "VideoRecording_RecordingDate" = {snapshot.VideoRecordingDate}
            WHERE "Id" = {snapshot.ItemId}
            """, cancellationToken);
        if (affected != 1)
        {
            throw new InvalidOperationException($"Media item '{snapshot.ItemId}' could not be restored.");
        }
        await MediaMembershipWriter.SetAsync(context, snapshot.ItemId, snapshot.ParentId, cancellationToken);

        if (snapshot.ResolutionKind == MediaOrganizationResolutionKind.None)
        {
            await context.MediaOrganizationResolutions
                .Where(resolution => resolution.ItemId == snapshot.ItemId)
                .ExecuteDeleteAsync(cancellationToken);
        }
        else
        {
            var now = snapshot.ResolutionDateModified ?? DateTimeOffset.UtcNow;
            var affectedResolution = await context.MediaOrganizationResolutions
                .Where(resolution => resolution.ItemId == snapshot.ItemId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(resolution => resolution.Kind, snapshot.ResolutionKind)
                    .SetProperty(resolution => resolution.Origin, snapshot.ResolutionOrigin)
                    .SetProperty(
                        resolution => resolution.EvidenceFingerprint,
                        snapshot.ResolutionEvidenceFingerprint ?? string.Empty)
                    .SetProperty(resolution => resolution.OperationId, snapshot.ResolutionOperationId)
                    .SetProperty(resolution => resolution.DateModified, now),
                    cancellationToken);
            if (affectedResolution == 0)
            {
                context.MediaOrganizationResolutions.Add(new MediaOrganizationResolution
                {
                    ItemId = snapshot.ItemId,
                    Kind = snapshot.ResolutionKind,
                    Origin = snapshot.ResolutionOrigin,
                    EvidenceFingerprint = snapshot.ResolutionEvidenceFingerprint ?? string.Empty,
                    OperationId = snapshot.ResolutionOperationId,
                    DateModified = now
                });
                await context.SaveChangesAsync(cancellationToken);
            }
        }
    }

    private async Task<OrganizationStructureSnapshot> LoadStructureSnapshotAsync(
        Guid collectionId,
        CancellationToken cancellationToken)
    {
        return await TryLoadStructureSnapshotAsync(collectionId, cancellationToken)
            ?? throw new InvalidOperationException($"Collection '{collectionId}' was not found.");
    }

    private async Task<OrganizationStructureSnapshot?> TryLoadStructureSnapshotAsync(
        Guid collectionId,
        CancellationToken cancellationToken)
    {
        var collection = await context.MediaItems
            .AsNoTrackingWithIdentityResolution()
            .Include(item => item.Tags).ThenInclude(link => link.Tag)
            .Include(item => item.Genres).ThenInclude(link => link.Genre)
            .Include(item => item.RelatedPeople).ThenInclude(link => link.Person)
            .Include(item => item.Studios).ThenInclude(link => link.Studio)
            .Include(item => item.Ratings).ThenInclude(link => link.Rating)
            .Include(item => item.Artwork).ThenInclude(image => image.Asset)
            .Include(item => item.MetadataExternalIds)
            .Include(item => item.LibraryMemberships)
            .SingleOrDefaultAsync(item => item.Id == collectionId, cancellationToken);
        if (collection is null)
        {
            return null;
        }

        return new OrganizationStructureSnapshot
        {
            Revision = collection.Revision,
            CollectionId = collection.Id,
            Kind = collection.Kind,
            Name = collection.Name,
            SortName = collection.SortName,
            Overview = collection.Overview,
            ParentId = (collection.Membership == null ? (Guid?)null : collection.Membership.ParentId),
            RootAncestorId = (collection.Ancestry == null ? (Guid?)null : collection.Ancestry.RootId),
            IndexNumber = collection.IndexNumber,
            DateLastSaved = collection.DateLastSaved,
            LibraryIds = collection.LibraryMemberships.Select(link => link.LibraryId).Order().ToArray(),
            RelatedFingerprint = Fingerprint(new
            {
                Tags = collection.Tags.Select(link => link.Tag.Name).OrderBy(value => value),
                Genres = collection.Genres.Select(link => link.Genre.Name).OrderBy(value => value),
                People = collection.RelatedPeople
                    .OrderBy(link => link.GroupOrder).ThenBy(link => link.SortOrder)
                    .ThenBy(link => link.Person.Name)
                    .Select(link => new { link.Person.Name, link.Role, link.GroupOrder, link.SortOrder }),
                Studios = collection.Studios
                    .OrderBy(link => link.SortOrder)
                    .ThenBy(link => link.Studio.Name)
                    .Select(link => new { link.Studio.Name, link.SortOrder }),
                Ratings = collection.Ratings
                    .OrderBy(link => link.Rating.Source)
                    .Select(link => new { link.Rating.Source, link.Value }),
                // Cache generation must not prevent undo; only persistent artwork is user metadata.
                Artwork = collection.Artwork.OrderBy(image => image.ImageType).ThenBy(image => image.ImageIndex)
                    .Select(image => new { image.Asset.ContentHash, image.ImageType, image.ImageIndex, image.ProviderKey, image.IsUserSelected }),
                ExternalIds = collection.MetadataExternalIds
                    .OrderBy(value => value.ProviderKey)
                    .ThenBy(value => value.ExternalId)
                    .Select(value => new
                    {
                        value.ProviderKey,
                        value.ExternalId,
                        value.CanonicalUri,
                        value.IsPrimary
                    })
            })
        };
    }

    private async Task<IReadOnlyList<Guid>> GetCollectionMemberIdsAsync(
        MediaItemKind collectionKind,
        Guid collectionId,
        CancellationToken cancellationToken)
    {
        return await CreateMemberQuery(collectionKind, collectionId)
            .Select(item => item.Id)
            .ToListAsync(cancellationToken);
    }

    private Task<bool> HasCollectionMembersAsync(
        MediaItemKind collectionKind,
        Guid collectionId,
        CancellationToken cancellationToken)
    {
        return CreateMemberQuery(collectionKind, collectionId).AnyAsync(cancellationToken);
    }

    private static bool OperationMovesItemOutOfStructure(
        MediaOrganizationOperationItem operationItem,
        Guid structureId)
    {
        var before = DeserializeSnapshot(operationItem.BeforeSnapshotJson);
        var after = DeserializeSnapshot(operationItem.AfterSnapshotJson);
        var afterContains = after.CollectionId == structureId || after.SeasonId == structureId;
        var beforeContains = before.CollectionId == structureId || before.SeasonId == structureId;
        return afterContains && !beforeContains;
    }

    private static OrganizationItemSnapshot DeserializeSnapshot(string json)
    {
        return JsonSerializer.Deserialize<OrganizationItemSnapshot>(json, SnapshotJsonOptions)
            ?? throw new InvalidOperationException("An organization history snapshot was invalid.");
    }

    private static string Fingerprint<T>(T value)
    {
        var payload = JsonSerializer.Serialize(value, SnapshotJsonOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    private static long? ToProviderDateTimeOffset(DateTimeOffset? value)
    {
        if (value is null)
        {
            return null;
        }

        return (long)DateTimeOffsetBinaryConverter.ConvertToProvider(value.Value)!;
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
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Invalid top-level collection kind.")
        };
        collection.Name = normalizedName;
        collection.SortName = normalizedName.ToUpperInvariant();
        return collection;
    }

    private async Task<IReadOnlyList<MetadataExternalIdValue>> ResolveDraftExternalIdsAsync(
        string draftKey,
        MediaOrganizationDraftTarget draft,
        bool season,
        CancellationToken cancellationToken)
    {
        var explicitValues = NormalizeDraftExternalIds(draft.ExternalIds, nameof(draft));
        if (explicitValues.Count > 0)
        {
            return explicitValues;
        }

        List<MetadataExternalIdValue> inferred;
        if (season)
        {
            inferred = await context.MediaOrganizationSuggestions
                .AsNoTracking()
                .Where(suggestion => suggestion.SeasonDraftKey == draftKey &&
                    suggestion.SeasonProviderKey != null &&
                    suggestion.SeasonProviderExternalId != null)
                .Select(suggestion => new MetadataExternalIdValue(
                    suggestion.SeasonProviderKey!,
                    suggestion.SeasonProviderExternalId!,
                    null,
                    true,
                    null,
                    null))
                .ToListAsync(cancellationToken);
        }
        else
        {
            inferred = await context.MediaOrganizationSuggestions
                .AsNoTracking()
                .Where(suggestion => suggestion.CollectionDraftKey == draftKey &&
                    suggestion.ProviderKey != null &&
                    suggestion.ProviderExternalId != null)
                .Select(suggestion => new MetadataExternalIdValue(
                    suggestion.ProviderKey!,
                    suggestion.ProviderExternalId!,
                    null,
                    true,
                    null,
                    null))
                .ToListAsync(cancellationToken);
        }

        return NormalizeDraftExternalIds(inferred, nameof(draft));
    }

    private async Task<IReadOnlyList<MediaOrganizationDraftTarget>> BuildPreviewDraftTargetsAsync(
        MediaOrganizationPreviewRequest request,
        IReadOnlyCollection<MediaOrganizationPreviewItem> results,
        CancellationToken cancellationToken)
    {
        var validIds = results.Where(item => item.IsValid).Select(item => item.ItemId).ToHashSet();
        var referencedKeys = request.Assignments
            .Where(assignment => validIds.Contains(assignment.ItemId))
            .SelectMany(assignment => new[]
            {
                assignment.CollectionTarget?.DraftKey,
                assignment.SeasonTarget?.DraftKey
            })
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key!.Trim())
            .ToHashSet(StringComparer.Ordinal);
        var drafts = request.DraftTargets.ToDictionary(
            draft => draft.DraftKey.Trim(),
            StringComparer.Ordinal);
        foreach (var key in referencedKeys.ToArray())
        {
            if (drafts.GetValueOrDefault(key)?.Parent?.DraftKey is { } parentKey &&
                !string.IsNullOrWhiteSpace(parentKey))
            {
                referencedKeys.Add(parentKey.Trim());
            }
        }

        var values = new List<MediaOrganizationDraftTarget>();
        foreach (var draft in request.DraftTargets.Where(draft =>
                     referencedKeys.Contains(draft.DraftKey.Trim())))
        {
            var key = draft.DraftKey.Trim();
            values.Add(new MediaOrganizationDraftTarget
            {
                DraftKey = key,
                Kind = draft.Kind,
                Name = draft.Name.Trim(),
                Parent = draft.Parent,
                IndexNumber = draft.IndexNumber,
                ExternalIds = await ResolveDraftExternalIdsAsync(
                    key,
                    draft,
                    draft.Kind == MediaItemKind.TvSeason,
                    cancellationToken)
            });
        }

        return values;
    }

    private static IReadOnlyList<MetadataExternalIdValue> NormalizeDraftExternalIds(
        IReadOnlyList<MetadataExternalIdValue>? values,
        string parameterName)
    {
        ArgumentNullException.ThrowIfNull(values, parameterName);
        var normalized = values.Select(value =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value.ProviderKey, parameterName);
            ArgumentException.ThrowIfNullOrWhiteSpace(value.ExternalId, parameterName);
            var providerKey = value.ProviderKey.Trim().ToLowerInvariant();
            var externalId = value.ExternalId.Trim();
            var resourceType = value.ResourceType?.Trim().ToLowerInvariant();
            if (resourceType is { Length: 0 or > 128 })
                throw new ArgumentException("Draft resource types must be nonempty and at most 128 characters.", parameterName);
            if (providerKey.Length > 128 || externalId.Length > 512)
            {
                throw new ArgumentException("Draft external identifiers exceed the supported length.", parameterName);
            }

            return value with
            {
                ProviderKey = providerKey,
                ExternalId = externalId,
                ResourceType = resourceType,
                CanonicalUri = NormalizeOptional(value.CanonicalUri)
            };
        }).ToArray();
        var conflicts = normalized
            .GroupBy(value => value.ProviderKey, StringComparer.Ordinal)
            .Where(group => group.Select(value => value.ExternalId)
                .Distinct(StringComparer.Ordinal).Skip(1).Any() ||
                group.Where(value => value.ResourceType is not null).Select(value => value.ResourceType)
                    .Distinct(StringComparer.Ordinal).Skip(1).Any())
            .Select(group => group.Key)
            .ToArray();
        if (conflicts.Length > 0)
        {
            throw new ArgumentException(
                $"A draft target has conflicting identifiers for: {string.Join(", ", conflicts)}.",
                parameterName);
        }

        return normalized
            .GroupBy(value => value.ProviderKey, StringComparer.Ordinal)
             .Select(group =>
            {
                var selected = group.OrderByDescending(value => value.IsPrimary).First();
                return selected.ResourceType is null
                    ? selected with { ResourceType = group.FirstOrDefault(value => value.ResourceType is not null)?.ResourceType }
                    : selected;
            })
            .OrderBy(value => value.ProviderKey, StringComparer.Ordinal)
            .ToArray();
    }

    private static void AddExternalIds(
        MediaItem item,
        IReadOnlyList<MetadataExternalIdValue> externalIds)
    {
        foreach (var value in externalIds)
        {
            item.MetadataExternalIds.Add(new MediaMetadataExternalId
            {
                ProviderKey = value.ProviderKey,
                ExternalId = value.ExternalId,
                ResourceType = value.ResourceType,
                CanonicalUri = value.CanonicalUri,
                IsPrimary = value.IsPrimary,
                DateVerified = value.DateVerified ?? DateTimeOffset.UtcNow
            });
        }
    }

    private static MediaItem? GetCollection(MediaItem item)
    {
        return item switch
        {
            Music music when (music.Membership == null ? (Guid?)null : music.Membership.ParentId) is not null => (item.Membership == null ? null : item.Membership.Parent),
            AudioBook audioBook when (audioBook.Membership == null ? (Guid?)null : audioBook.Membership.ParentId) is not null => (item.Membership == null ? null : item.Membership.Parent),
            RadioEpisode episode when (episode.Membership == null ? (Guid?)null : episode.Membership.ParentId) is not null => (item.Membership == null ? null : item.Membership.Parent),
            Movie movie when (movie.Membership == null ? (Guid?)null : movie.Membership.ParentId) is not null => (item.Membership == null ? null : item.Membership.Parent),
            TvEpisode when item.Ancestry?.Root is TvSeries series => series,
            _ => null
        };
    }

    private static MediaItem? GetSeason(MediaItem item)
    {
        return item is TvEpisode { Membership: { Parent: TvSeason } } ? (item.Membership == null ? null : item.Membership.Parent) : null;
    }

    private static int? GetDisplayIndex(MediaItem item)
    {
        return item switch
        {
            Music music => music.TrackNumber,
            AudioBook audioBook => audioBook.VolumeNumber,
            RadioEpisode episode => episode.EpisodeNumber,
            _ => item.IndexNumber
        };
    }

    private static int? GetDisplayParentIndex(MediaItem item)
    {
        return item is RadioEpisode episode ? episode.SeasonNumber : item.ParentIndexNumber;
    }

    private static Guid? ResolveTargetId(
        MediaOrganizationTargetRef? target,
        IReadOnlyDictionary<string, MediaItem> createdTargets)
    {
        if (target is null)
        {
            return null;
        }

        if (target.ExistingId is { } existingId)
        {
            return existingId;
        }

        var key = target.DraftKey?.Trim();
        return key is not null && createdTargets.TryGetValue(key, out var created)
            ? created.Id
            : null;
    }

    private static bool SeasonBelongsToCollection(
        MediaOrganizationTargetRef? collection,
        MediaOrganizationTargetRef? season,
        IReadOnlyDictionary<string, MediaOrganizationDraftTarget> drafts,
        IReadOnlyDictionary<Guid, MediaItem> existingTargets)
    {
        if (season is null)
        {
            return true;
        }

        MediaOrganizationTargetRef? parent;
        if (season.ExistingId is { } seasonId)
        {
            parent = existingTargets.GetValueOrDefault(seasonId) is TvSeason existingSeason
                ? new MediaOrganizationTargetRef { ExistingId = (existingSeason.Membership == null ? (Guid?)null : existingSeason.Membership.ParentId) }
                : null;
        }
        else
        {
            var key = season.DraftKey!.Trim();
            parent = drafts.GetValueOrDefault(key)?.Parent;
        }

        return TargetRefsEqual(collection, parent);
    }

    private static bool TargetRefsEqual(
        MediaOrganizationTargetRef? left,
        MediaOrganizationTargetRef? right)
    {
        return left is not null && right is not null &&
            left.ExistingId == right.ExistingId &&
            string.Equals(left.DraftKey?.Trim(), right.DraftKey?.Trim(), StringComparison.Ordinal);
    }

    private static IReadOnlyList<string> BuildChanges(
        MediaOrganizationAssignment assignment,
        MediaItem item,
        Guid? currentCollectionId,
        Guid? currentSeasonId)
    {
        var changes = new List<string>();
        if (item.Kind != assignment.TargetKind)
        {
            changes.Add($"Category: {item.Kind} -> {assignment.TargetKind}");
        }

        if (assignment.Resolution is MediaOrganizationResolutionKind.KeepIndependent or
            MediaOrganizationResolutionKind.KeepCurrent)
        {
            changes.Add(assignment.Resolution == MediaOrganizationResolutionKind.KeepIndependent
                ? "Keep independent"
                : "Keep current organization");
            return changes;
        }

        if (currentCollectionId != assignment.CollectionTarget?.ExistingId ||
            assignment.CollectionTarget?.DraftKey is not null)
        {
            changes.Add("Collection target changed");
        }

        if (currentSeasonId != assignment.SeasonTarget?.ExistingId ||
            assignment.SeasonTarget?.DraftKey is not null)
        {
            changes.Add("Season target changed");
        }

        if (GetDisplayIndex(item) != assignment.IndexNumber)
        {
            changes.Add("Item number changed");
        }

        if (GetDisplayParentIndex(item) != assignment.ParentIndexNumber)
        {
            changes.Add("Parent number changed");
        }

        return changes;
    }

    private static MediaOrganizationPreviewItem EnrichPreviewItem(
        MediaOrganizationPreviewItem value,
        MediaOrganizationAssignment assignment,
        MediaItem? item,
        IReadOnlyDictionary<string, MediaOrganizationDraftTarget> drafts,
        IReadOnlyDictionary<Guid, MediaItem> existingTargets)
    {
        var currentCollection = item is null ? null : GetCollection(item);
        var currentSeason = item is null ? null : GetSeason(item);
        var isKeep = assignment.Resolution is MediaOrganizationResolutionKind.KeepIndependent or
            MediaOrganizationResolutionKind.KeepCurrent;
        var targetCollectionName = isKeep
            ? currentCollection?.Name
            : ResolvePreviewTargetName(assignment.CollectionTarget, drafts, existingTargets);
        var targetSeasonName = isKeep
            ? currentSeason?.Name
            : ResolvePreviewTargetName(assignment.SeasonTarget, drafts, existingTargets);
        var currentIndex = item is null ? null : GetDisplayIndex(item);
        var currentParentIndex = item is null ? null : GetDisplayParentIndex(item);
        var targetIndex = isKeep ? currentIndex : assignment.IndexNumber;
        var targetParentIndex = isKeep ? currentParentIndex : assignment.ParentIndexNumber;
        var changes = value.IsValid
            ? BuildValueChanges(
                assignment,
                item,
                currentCollection?.Name,
                targetCollectionName,
                currentSeason?.Name,
                targetSeasonName,
                currentIndex,
                targetIndex,
                currentParentIndex,
                targetParentIndex)
            : value.Changes;
        return value with
        {
            CurrentCollectionName = currentCollection?.Name,
            TargetCollectionId = isKeep ? currentCollection?.Id : assignment.CollectionTarget?.ExistingId,
            TargetCollectionName = targetCollectionName,
            TargetCollectionDraftKey = isKeep ? null : assignment.CollectionTarget?.DraftKey?.Trim(),
            CurrentSeasonName = currentSeason?.Name,
            TargetSeasonId = isKeep ? currentSeason?.Id : assignment.SeasonTarget?.ExistingId,
            TargetSeasonName = targetSeasonName,
            TargetSeasonDraftKey = isKeep ? null : assignment.SeasonTarget?.DraftKey?.Trim(),
            CurrentIndexNumber = currentIndex,
            TargetIndexNumber = targetIndex,
            CurrentParentIndexNumber = currentParentIndex,
            TargetParentIndexNumber = targetParentIndex,
            Changes = changes
        };
    }

    private static string? ResolvePreviewTargetName(
        MediaOrganizationTargetRef? target,
        IReadOnlyDictionary<string, MediaOrganizationDraftTarget> drafts,
        IReadOnlyDictionary<Guid, MediaItem> existingTargets)
    {
        if (target?.ExistingId is { } id)
        {
            return existingTargets.GetValueOrDefault(id)?.Name;
        }

        return string.IsNullOrWhiteSpace(target?.DraftKey)
            ? null
            : drafts.GetValueOrDefault(target.DraftKey.Trim())?.Name;
    }

    private static IReadOnlyList<string> BuildValueChanges(
        MediaOrganizationAssignment assignment,
        MediaItem? item,
        string? currentCollectionName,
        string? targetCollectionName,
        string? currentSeasonName,
        string? targetSeasonName,
        int? currentIndex,
        int? targetIndex,
        int? currentParentIndex,
        int? targetParentIndex)
    {
        if (assignment.Resolution is MediaOrganizationResolutionKind.KeepIndependent or
            MediaOrganizationResolutionKind.KeepCurrent)
        {
            return
            [
                assignment.Resolution == MediaOrganizationResolutionKind.KeepIndependent
                    ? "Keep independent"
                    : "Keep current organization"
            ];
        }

        var changes = new List<string>();
        if (item is not null && item.Kind != assignment.TargetKind)
        {
            changes.Add($"Category: {item.Kind} -> {assignment.TargetKind}");
        }

        var currentCollectionId = item is null ? null : GetCollection(item)?.Id;
        if (currentCollectionId != assignment.CollectionTarget?.ExistingId ||
            assignment.CollectionTarget?.DraftKey is not null)
        {
            changes.Add($"Collection: {DisplayPreviewValue(currentCollectionName)} -> " +
                DisplayPreviewValue(targetCollectionName));
        }

        var currentSeasonId = item is null ? null : GetSeason(item)?.Id;
        if (currentSeasonId != assignment.SeasonTarget?.ExistingId ||
            assignment.SeasonTarget?.DraftKey is not null)
        {
            changes.Add($"Season: {DisplayPreviewValue(currentSeasonName)} -> " +
                DisplayPreviewValue(targetSeasonName));
        }

        if (currentIndex != targetIndex)
        {
            changes.Add($"Item number: {DisplayPreviewValue(currentIndex)} -> {DisplayPreviewValue(targetIndex)}");
        }

        if (currentParentIndex != targetParentIndex)
        {
            changes.Add($"Parent number: {DisplayPreviewValue(currentParentIndex)} -> " +
                DisplayPreviewValue(targetParentIndex));
        }

        return changes;
    }

    private static string DisplayPreviewValue(object? value) => value?.ToString() ?? "(none)";

    private static MediaOrganizationPreviewItem Valid(
        MediaOrganizationAssignment assignment,
        MediaItemKind currentKind,
        Guid? currentCollectionId,
        Guid? currentSeasonId,
        IReadOnlyList<string> changes)
    {
        return new MediaOrganizationPreviewItem
        {
            ItemId = assignment.ItemId,
            IsValid = true,
            CurrentKind = currentKind,
            TargetKind = assignment.TargetKind,
            CurrentCollectionId = currentCollectionId,
            TargetCollectionId = assignment.CollectionTarget?.ExistingId,
            TargetCollectionDraftKey = assignment.CollectionTarget?.DraftKey?.Trim(),
            CurrentSeasonId = currentSeasonId,
            TargetSeasonId = assignment.SeasonTarget?.ExistingId,
            TargetSeasonDraftKey = assignment.SeasonTarget?.DraftKey?.Trim(),
            Changes = changes
        };
    }

    private static MediaOrganizationPreviewItem Conflict(
        MediaOrganizationAssignment assignment,
        MediaItemKind currentKind,
        MediaOrganizationConflictKind conflictKind,
        string message,
        Guid? currentCollectionId = null,
        Guid? currentSeasonId = null)
    {
        return new MediaOrganizationPreviewItem
        {
            ItemId = assignment.ItemId,
            IsValid = false,
            ConflictKind = conflictKind,
            ConflictMessage = message,
            CurrentKind = currentKind,
            TargetKind = assignment.TargetKind,
            CurrentCollectionId = currentCollectionId,
            TargetCollectionId = assignment.CollectionTarget?.ExistingId,
            TargetCollectionDraftKey = assignment.CollectionTarget?.DraftKey?.Trim(),
            CurrentSeasonId = currentSeasonId,
            TargetSeasonId = assignment.SeasonTarget?.ExistingId,
            TargetSeasonDraftKey = assignment.SeasonTarget?.DraftKey?.Trim()
        };
    }

    private static IReadOnlyList<MediaOrganizationIssueKind> GetIssues(
        MediaItemKind kind, string? primaryCategory,
        Guid? parentId,
        bool structureConflict)
    {
        var issues = new List<MediaOrganizationIssueKind>(2);
        if (primaryCategory is null)
        {
            issues.Add(MediaOrganizationIssueKind.UnconfirmedCategory);
        }

        if (GroupableKinds.Contains(kind) && parentId is null)
        {
            issues.Add(MediaOrganizationIssueKind.Ungrouped);
        }

        if (structureConflict)
        {
            issues.Add(MediaOrganizationIssueKind.StructureConflict);
        }

        return issues;
    }

    private static MediaOrganizationSuggestionValue ToSuggestionValue(
        MediaOrganizationSuggestion suggestion)
    {
        return new MediaOrganizationSuggestionValue
        {
            Id = suggestion.Id,
            TargetKind = suggestion.TargetKind,
            ExistingCollectionId = suggestion.ExistingCollectionId,
            CollectionDraftKey = suggestion.CollectionDraftKey,
            CollectionName = suggestion.CollectionName,
            ExistingSeasonId = suggestion.ExistingSeasonId,
            SeasonDraftKey = suggestion.SeasonDraftKey,
            SeasonName = suggestion.SeasonName,
            IndexNumber = suggestion.IndexNumber,
            ParentIndexNumber = suggestion.ParentIndexNumber,
            Confidence = suggestion.Confidence,
            Reason = suggestion.Reason,
            ReasonCode = suggestion.ReasonCode,
            EvidenceJson = suggestion.EvidenceJson,
            ProviderKey = suggestion.ProviderKey,
            ProviderExternalId = suggestion.ProviderExternalId,
            SeasonProviderKey = suggestion.SeasonProviderKey,
            SeasonProviderExternalId = suggestion.SeasonProviderExternalId,
            SortOrder = suggestion.SortOrder
        };
    }

    private static MediaOrganizationSuggestion CreateSuggestion(
        Guid itemId,
        string evidenceFingerprint,
        MediaOrganizationSuggestionValue value)
    {
        ValidateSuggestionTarget(value.ExistingCollectionId, value.CollectionDraftKey, "collection");
        ValidateSuggestionTarget(value.ExistingSeasonId, value.SeasonDraftKey, "season");
        if (!IsPlayableKind(value.TargetKind))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value.TargetKind, "Invalid suggestion category.");
        }

        return new MediaOrganizationSuggestion
        {
            ItemId = itemId,
            EvidenceFingerprint = evidenceFingerprint.Trim(),
            TargetKind = value.TargetKind,
            ExistingCollectionId = value.ExistingCollectionId,
            CollectionDraftKey = NormalizeOptional(value.CollectionDraftKey),
            CollectionName = NormalizeOptional(value.CollectionName),
            ExistingSeasonId = value.ExistingSeasonId,
            SeasonDraftKey = NormalizeOptional(value.SeasonDraftKey),
            SeasonName = NormalizeOptional(value.SeasonName),
            IndexNumber = value.IndexNumber,
            ParentIndexNumber = value.ParentIndexNumber,
            Confidence = value.Confidence,
            Reason = NormalizeName(value.Reason),
            ReasonCode = NormalizeOptional(value.ReasonCode) ?? "organization.candidate",
            EvidenceJson = NormalizeOptional(value.EvidenceJson) ?? "{}",
            ProviderKey = NormalizeOptional(value.ProviderKey),
            ProviderExternalId = NormalizeOptional(value.ProviderExternalId),
            SeasonProviderKey = NormalizeOptional(value.SeasonProviderKey),
            SeasonProviderExternalId = NormalizeOptional(value.SeasonProviderExternalId),
            SortOrder = value.SortOrder,
            DateCreated = DateTimeOffset.UtcNow
        };
    }

    private static void ValidateSuggestionRefreshItem(MediaOrganizationSuggestionRefreshItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.ItemId == Guid.Empty)
        {
            throw new ArgumentException("Suggestion item id cannot be empty.", nameof(item));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(item.EvidenceFingerprint);
        try
        {
            using var _ = JsonDocument.Parse(item.EvidencePayloadJson);
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("Evidence payload must be valid JSON.", nameof(item), exception);
        }
    }

    private static void ValidateSuggestionTarget(Guid? existingId, string? draftKey, string description)
    {
        if (existingId == Guid.Empty || (existingId is not null && !string.IsNullOrWhiteSpace(draftKey)))
        {
            throw new ArgumentException(
                $"A suggested {description} target must use at most one valid id or draft key.");
        }
    }

    private static void ValidateTargetRef(MediaOrganizationTargetRef? target, string parameterName)
    {
        if (target is null)
        {
            return;
        }

        if ((target.ExistingId is null) == string.IsNullOrWhiteSpace(target.DraftKey) ||
            target.ExistingId == Guid.Empty)
        {
            throw new ArgumentException(
                "A target must specify exactly one non-empty existing id or draft key.",
                parameterName);
        }
    }

    private static Guid[] ValidateIds(IEnumerable<Guid> ids, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var values = new HashSet<Guid>();
        foreach (var id in ids)
        {
            if (id == Guid.Empty || !values.Add(id))
            {
                throw new ArgumentException("Ids must be distinct and non-empty.", parameterName);
            }
        }

        return values.ToArray();
    }

    private static void EnsureAllFound(
        IReadOnlyCollection<Guid> expected,
        IEnumerable<Guid> found,
        string description)
    {
        var foundSet = found.ToHashSet();
        if (foundSet.Count == expected.Count)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Missing {description} items: {string.Join(", ", expected.Where(id => !foundSet.Contains(id)))}");
    }

    private static Dictionary<Guid, MediaItem> ValidateImportItems(IReadOnlyList<MediaProbeRequest> probes, bool allowUnpreparedDerived = false)
    {
        ArgumentNullException.ThrowIfNull(probes);
        var byId = new Dictionary<Guid, MediaItem>();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var probe in probes)
        {
            ArgumentNullException.ThrowIfNull(probe);
            var item = MediaItemFactory.CreateFromProbe(probe, allowUnpreparedDerived: allowUnpreparedDerived);
            if (item.Id == Guid.Empty || !byId.TryAdd(item.Id, item))
            {
                throw new ArgumentException("Import ids must be distinct and non-empty.", nameof(probes));
            }

            var file = RequirePrimaryMediaFile(item);
            ArgumentException.ThrowIfNullOrWhiteSpace(file.Path);
            var normalized = PathNormalizer.Normalize(file.Path);
            if (!paths.Add(normalized))
            {
                throw new ArgumentException("Import paths must be distinct.", nameof(probes));
            }

            item.DateLastSaved ??= item.DateCreated;
        }

        return byId;
    }

    private async Task<IReadOnlyDictionary<string, MediaFile>> LoadDiscoveredFilesAsync(
        IReadOnlyCollection<MediaItem> items, CancellationToken token)
    {
        var paths = items.SelectMany(GetVersionFiles).Select(file => file.NormalizedPath).Distinct(StringComparer.Ordinal).ToArray();
        var known = new Dictionary<string, MediaFile>(StringComparer.Ordinal);
        foreach (var batch in paths.Chunk(400))
        {
            var files = await FileLocationLookup.Files(context, batch)
                .TagWith("Koukei import: discovered file batch")
                .Include(file => file.MediaStreams).Include(file => file.ImageInfo).Include(file => file.DocumentInfo)
                .AsSplitQuery().ToListAsync(token);
            if (files.Count == 0) continue;
            var ids = files.Select(file => file.Id).ToArray();
            if (await context.VersionParts.Where(part => ids.Contains(part.FileId))
                .TagWith("Koukei import: discovered ownership batch").AnyAsync(token))
                throw new InvalidOperationException("The discovered file was associated after preview.");
            foreach (var file in files) known.Add(file.NormalizedPath, file);
        }
        return known;
    }

    private void AdoptDiscoveredFiles(MediaItem item, IReadOnlyDictionary<string, MediaFile> known)
    {
        var replacements = new Dictionary<Guid, MediaFile>();
        foreach (var candidate in GetVersionFiles(item).ToArray())
        {
            if (!known.TryGetValue(candidate.NormalizedPath, out var stored)) continue;
            var previousId = candidate.Id;
            candidate.Id = stored.Id;
            candidate.ContentRevision = stored.ContentRevision;
            candidate.DateDiscovered = stored.DateDiscovered;
            candidate.FileSize ??= stored.FileSize;
            candidate.FileModifiedAt ??= stored.FileModifiedAt;
            candidate.FileCreatedAt ??= stored.FileCreatedAt;
            candidate.FileIdentity ??= stored.FileIdentity;
            candidate.Hash ??= stored.Hash;
            candidate.SetLocation(stored.StorageRoot, stored.RelativePath);
            context.Entry(stored).CurrentValues.SetValues(candidate);
            context.MediaStreams.RemoveRange(stored.MediaStreams);
            context.RemoveRange(stored.ImageInfo); context.RemoveRange(stored.DocumentInfo);
            stored.MediaStreams = candidate.MediaStreams;
            stored.AttachmentLinks = candidate.AttachmentLinks;
            stored.ImageInfo = candidate.ImageInfo; stored.DocumentInfo = candidate.DocumentInfo;
            foreach (var stream in stored.MediaStreams) { stream.MediaFile = stored; stream.MediaFileId = stored.Id; }
            foreach (var info in stored.ImageInfo) { info.MediaFile = stored; info.MediaFileId = stored.Id; }
            foreach (var info in stored.DocumentInfo) { info.MediaFile = stored; info.MediaFileId = stored.Id; }
            replacements.Add(previousId, stored);
        }
        foreach (var part in item.Versions.SelectMany(version => version.Parts))
            if (replacements.TryGetValue(part.FileId, out var file)) { part.FileId = file.Id; part.File = file; }
        foreach (var link in GetVersionFiles(item).SelectMany(file => file.AttachmentLinks).ToArray())
        {
            if (replacements.TryGetValue(link.OwnerFileId, out var owner)) { link.OwnerFileId = owner.Id; link.OwnerFile = owner; }
            if (replacements.TryGetValue(link.AttachmentFileId, out var attached)) { link.AttachmentFileId = attached.Id; link.AttachmentFile = attached; }
        }
    }

    private static void PrepareImportedItem(MediaItem item)
    {
        var primaryFile = RequirePrimaryMediaFile(item);
        foreach (var file in GetVersionFiles(item))
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(file.Path);
            file.Path = Path.GetFullPath(file.Path.Trim());
            
            file.FileName = string.IsNullOrWhiteSpace(file.FileName)
                ? Path.GetFileName(file.Path)
                : file.FileName.Trim();
            file.Extension = string.IsNullOrWhiteSpace(file.Extension)
                ? Path.GetExtension(file.Path)
                : file.Extension.Trim();
            file.Container = string.IsNullOrWhiteSpace(file.Container) ? null : file.Container.Trim();
            file.FileSize = file.FileSize is >= 0 ? file.FileSize : null;
            foreach (var stream in file.MediaStreams)
            {
                stream.MediaFile = file;
                stream.MediaFileId = file.Id;
            }
        }

        item.Name = string.IsNullOrWhiteSpace(item.Name)
            ? Path.GetFileNameWithoutExtension(primaryFile.Path)
            : item.Name.Trim();
        item.SortName = string.IsNullOrWhiteSpace(item.SortName) ? item.Name : item.SortName.Trim();
        
        if (item.GetDefaultFileId() is null) item.SetDefaultFileId(primaryFile.Id);
    }

    private static void MarkImportDraftConflicts(
        MediaOrganizationPreviewRequest request,
        IList<MediaOrganizationPreviewItem> results)
    {
        var byId = results.Select((value, index) => new { value.ItemId, index })
            .ToDictionary(value => value.ItemId, value => value.index);
        foreach (var key in request.DraftTargets.Select(draft => draft.DraftKey.Trim()))
        {
            var consumers = request.Assignments.Where(assignment =>
                string.Equals(assignment.CollectionTarget?.DraftKey?.Trim(), key, StringComparison.Ordinal) ||
                string.Equals(assignment.SeasonTarget?.DraftKey?.Trim(), key, StringComparison.Ordinal)).ToList();
            if (consumers.All(assignment => results[byId[assignment.ItemId]].IsValid))
            {
                continue;
            }

            foreach (var assignment in consumers)
            {
                var index = byId[assignment.ItemId];
                results[index] = results[index] with
                {
                    IsValid = false,
                    ConflictKind = MediaOrganizationConflictKind.DraftConflict,
                    ConflictMessage = $"Draft target '{key}' has a conflicting dependent item."
                };
            }
        }
    }

    private static MediaOrganizationAssignment WithExpectedRevision(
        MediaOrganizationAssignment assignment,
        string revision)
    {
        return new MediaOrganizationAssignment
        {
            ItemId = assignment.ItemId,
            ExpectedRevision = revision,
            ExpectedEvidenceFingerprint = assignment.ExpectedEvidenceFingerprint,
            TargetKind = assignment.TargetKind,
            CollectionTarget = assignment.CollectionTarget,
            SeasonTarget = assignment.SeasonTarget,
            IndexNumber = assignment.IndexNumber,
            ParentIndexNumber = assignment.ParentIndexNumber,
            Resolution = assignment.Resolution,
            ResolutionOrigin = assignment.ResolutionOrigin
        };
    }

    private static string CreateImportEvidenceFingerprint(MediaOrganizationSuggestionInput input)
    {
        return Fingerprint(new
        {
            Contract = "media-organization-import-evidence-v1",
            input.ItemId,
            input.Path,
            input.ItemKind,
            input.Artist,
            input.Album,
            input.ProductionYear,
            input.IndexNumber,
            input.ParentIndexNumber,
            Tags = input.Tags.OrderBy(value => value, StringComparer.Ordinal),
            ExternalIds = input.ExternalIds
                .OrderBy(value => value.ProviderKey, StringComparer.Ordinal)
                .ThenBy(value => value.ExternalId, StringComparer.Ordinal)
        });
    }

    private sealed record OrganizationReferencedRevision(Guid Id, long Revision, int Kind, Guid? ParentId);

    private async Task<IReadOnlyList<OrganizationReferencedRevision>> ReadReferencedRevisionsAsync(
        MediaOrganizationPreviewRequest request, CancellationToken token, IReadOnlyCollection<Guid>? extraReferences = null)
    {
        var sourceJson = JsonSerializer.Serialize(request.Assignments.Select(x => x.ItemId)
            .Distinct().Select(id => id.ToString().ToUpperInvariant()));
        var targetJson = JsonSerializer.Serialize(request.Assignments.SelectMany(x => new[]
            { x.CollectionTarget?.ExistingId, x.SeasonTarget?.ExistingId })
            .Concat(request.DraftTargets.Select(x => x.Parent?.ExistingId)).OfType<Guid>()
            .Concat(extraReferences ?? [])
            .Distinct().Select(id => id.ToString().ToUpperInvariant()));
        // Selected works retain their per-item snapshot conflict policy. Protect all
        // other affected aggregates with the token, including old/new ancestors and
        // horizontal endpoints that may be changed when a work changes type.
        var rows = await context.Database.SqlQuery<OrganizationReferencedRevision>($"""
            WITH RECURSIVE selected(Id) AS (SELECT value FROM json_each({sourceJson})),
            targets(Id) AS (SELECT value FROM json_each({targetJson})),
            seeds(Id) AS (
                SELECT Id FROM targets
                UNION SELECT edge.ParentId FROM MediaMembership edge JOIN selected s ON edge.ChildId = s.Id
                UNION SELECT r.SourceId FROM MediaRelations r JOIN selected s ON r.TargetId = s.Id
                UNION SELECT r.TargetId FROM MediaRelations r JOIN selected s ON r.SourceId = s.Id
                UNION SELECT r.OwnerItemId FROM MediaRelatedVideos r JOIN selected s ON r.VideoItemId = s.Id
                UNION SELECT r.VideoItemId FROM MediaRelatedVideos r JOIN selected s ON r.OwnerItemId = s.Id
            ), affected(Id) AS (
                SELECT Id FROM seeds UNION SELECT edge.ParentId FROM MediaMembership edge JOIN affected a ON edge.ChildId = a.Id
            ) SELECT item.Id, item.Revision, item.ItemKind AS Kind, edge.ParentId
              FROM MediaItems item JOIN affected a ON item.Id = a.Id
              LEFT JOIN MediaMembership edge ON edge.ChildId = item.Id
              WHERE item.Id NOT IN (SELECT Id FROM selected) OR item.Id IN (SELECT Id FROM targets)
            """).ToListAsync(token);
        return rows.OrderBy(x => x.Id).ToArray();
    }

    private static string CreatePreviewToken(
        MediaOrganizationPreviewRequest request,
        IReadOnlyList<OrganizationReferencedRevision> references)
    {
        return Fingerprint(new { Contract = "media-organization-preview-v2", Request = request, References = references });
    }

    private Task<string> ReadImportInventoryFingerprintAsync(IEnumerable<MediaItem> items, CancellationToken token)
    {
        var files = items.SelectMany(GetVersionFiles).ToArray();
        return ImportInventorySnapshotReader.ReadAsync(context, files.Select(x => x.NormalizedPath),
            files.Select(x => x.Discovery?.RootId).OfType<Guid>(), files.Select(x => x.Discovery?.LibraryId).OfType<Guid>(), token);
    }

    private static string CreateImportPreviewToken(
        MediaOrganizationPreviewRequest request,
        IEnumerable<MediaItem> items,
        IReadOnlyList<OrganizationReferencedRevision> references,
        string inventoryFingerprint)
    {
        return Fingerprint(new
        {
            Contract = "media-organization-import-preview-v4",
            Inventory = inventoryFingerprint,
            Request = request,
            References = references,
            Items = items
                .OrderBy(item => item.Id)
                .Select(item => new
                {
                    item.Id,
                    Revision = CreateImportItemFingerprint(item),
                    NormalizedPath = PathNormalizer.Normalize(RequirePrimaryMediaFile(item).Path)
                })
        });
    }

    private static string CreateImportItemFingerprint(MediaItem item)
    {
        var file = RequirePrimaryMediaFile(item);
        return Fingerprint(new
        {
            item.Id,
            item.Kind,
            item.Name,
            item.SortName,
            file.Path,
            Attachments = file.AttachmentLinks
                .OrderBy(attachment => attachment.Role)
                .ThenBy(attachment => attachment.Id)
                .Select(attachment => new
                {
                    attachment.Id,
                    attachment.Role,
                    attachment.AttachmentFile.Path,
                    attachment.AttachmentFile.NormalizedPath,
                    attachment.AttachmentFile.FileSize,
                    attachment.AttachmentFile.FileModifiedAt,
                    attachment.AttachmentFile.Hash,
                    attachment.AttachmentFile.Availability
                }),
            file.Container,
            file.FileSize,
            file.SourceType,
            item.DateCreated,
            LastModified = file.FileModifiedAt,
            RootId = file.Discovery?.RootId,
            Availability = file.Availability,
            Artist = MediaCreditProjection.Artist(item),
            Album = (item as Audio)?.AlbumTitle,
            Streams = file.MediaStreams
                .OrderBy(stream => stream.StreamIndex)
                .Select(stream => new
                {
                    stream.StreamIndex,
                    stream.Type,
                    stream.Duration,
                    stream.Codec,
                    stream.Language,
                    stream.BitRate,
                    stream.IsDefault,
                    stream.IsForced,
                    stream.Title,
                    Channels = (stream as AudioStreamInfo)?.Channels,
                    ChannelLayout = (stream as AudioStreamInfo)?.ChannelLayout,
                    SampleRate = (stream as AudioStreamInfo)?.SampleRate,
                    BitDepth = (stream as AudioStreamInfo)?.BitDepth,
                    Width = (stream as VideoStreamInfo)?.Width,
                    Height = (stream as VideoStreamInfo)?.Height,
                    FrameRate = (stream as VideoStreamInfo)?.FrameRate,
                    CodecProfile = (stream as VideoStreamInfo)?.CodecProfile,
                    PixelFormat = (stream as VideoStreamInfo)?.PixelFormat,
                    Rotation = (stream as VideoStreamInfo)?.Rotation,
                    ColorDepth = (stream as VideoStreamInfo)?.ColorDepth,
                    IsHdr = (stream as VideoStreamInfo)?.IsHdr,
                    IsDolbyVision = (stream as VideoStreamInfo)?.IsDolbyVision
                }),
            // Background thumbnail generation is independent of the import draft's semantic content.
            Artwork = item.Artwork.OrderBy(image => image.ImageType).ThenBy(image => image.ImageIndex)
                .Select(image => new { image.Asset.ContentHash, image.ImageType, image.ImageIndex, image.ProviderKey, image.IsUserSelected })
        });
    }

    private static IEnumerable<MediaFile> GetVersionFiles(MediaItem item) =>
        item.Versions.SelectMany(version => version.Parts).Select(part => part.File).DistinctBy(file => file.Id);

    private static MediaFile? GetPrimaryMediaFile(MediaItem item) =>
        item.Versions.OrderByDescending(version => version.IsDefault).ThenBy(version => version.Id)
            .SelectMany(version => version.Parts.OrderBy(part => part.SortOrder).ThenBy(part => part.Id))
            .Select(part => part.File)
            .FirstOrDefault(file => file is not null);

    private static MediaFile RequirePrimaryMediaFile(MediaItem item) =>
        GetPrimaryMediaFile(item) ??
        throw new ArgumentException("Media organization imports require a playable media file.", nameof(item));

    private static MediaOrganizationFamily GetFamily(MediaItemKind kind)
    {
        if (AudioKinds.Contains(kind))
        {
            return MediaOrganizationFamily.Audio;
        }

        if (VideoKinds.Contains(kind))
        {
            return MediaOrganizationFamily.Video;
        }

        return MediaOrganizationFamily.Unknown;
    }

    private static bool IsPlayableKind(MediaItemKind kind)
    {
        return kind == MediaItemKind.Generic || GetFamily(kind) != MediaOrganizationFamily.Unknown;
    }

    private static MediaItemKind? GetCollectionKind(MediaItemKind playableKind)
    {
        return playableKind switch
        {
            MediaItemKind.Music => MediaItemKind.MusicAlbum,
            MediaItemKind.AudioBook => MediaItemKind.AudioBookSeries,
            MediaItemKind.RadioEpisode => MediaItemKind.Radio,
            MediaItemKind.Movie => MediaItemKind.MovieSeries,
            MediaItemKind.TvEpisode => MediaItemKind.TvSeries,
            _ => null
        };
    }

    private static bool CanRemainIndependent(MediaItemKind kind)
    {
        return IsPlayableKind(kind) && kind is not MediaItemKind.Audio and
            not MediaItemKind.Video and not MediaItemKind.TvEpisode;
    }

    private static bool TryCreateAutomaticAssignment(
        MediaOrganizationInboxItem item,
        MediaOrganizationSuggestionValue suggestion,
        IDictionary<string, MediaOrganizationDraftTarget> drafts,
        out MediaOrganizationAssignment assignment)
    {
        assignment = null!;
        var collectionKind = GetCollectionKind(suggestion.TargetKind);
        var collectionTarget = CreateAutomaticTargetRef(
            suggestion.ExistingCollectionId,
            suggestion.CollectionDraftKey);
        if (collectionKind is not null && collectionTarget is null)
        {
            return false;
        }

        if (suggestion.CollectionDraftKey is { Length: > 0 } collectionDraftKey)
        {
            if (string.IsNullOrWhiteSpace(suggestion.CollectionName))
            {
                return false;
            }

            drafts.TryAdd(collectionDraftKey, new MediaOrganizationDraftTarget
            {
                DraftKey = collectionDraftKey,
                Kind = collectionKind!.Value,
                Name = suggestion.CollectionName,
                ExternalIds = CreateAutomaticExternalIds(
                    suggestion.ProviderKey,
                    suggestion.ProviderExternalId)
            });
        }

        var seasonTarget = CreateAutomaticTargetRef(
            suggestion.ExistingSeasonId,
            suggestion.SeasonDraftKey);
        if (suggestion.SeasonDraftKey is { Length: > 0 } seasonDraftKey)
        {
            if (collectionTarget is null || string.IsNullOrWhiteSpace(suggestion.SeasonName))
            {
                return false;
            }

            drafts.TryAdd(seasonDraftKey, new MediaOrganizationDraftTarget
            {
                DraftKey = seasonDraftKey,
                Kind = MediaItemKind.TvSeason,
                Name = suggestion.SeasonName,
                Parent = collectionTarget,
                IndexNumber = suggestion.ParentIndexNumber,
                ExternalIds = CreateAutomaticExternalIds(
                    suggestion.SeasonProviderKey,
                    suggestion.SeasonProviderExternalId)
            });
        }

        assignment = new MediaOrganizationAssignment
        {
            ItemId = item.ItemId,
            ExpectedRevision = item.Revision,
            ExpectedEvidenceFingerprint = item.EvidenceFingerprint,
            TargetKind = suggestion.TargetKind,
            CollectionTarget = collectionTarget,
            SeasonTarget = seasonTarget,
            IndexNumber = suggestion.IndexNumber,
            ParentIndexNumber = suggestion.ParentIndexNumber,
            Resolution = MediaOrganizationResolutionKind.Applied,
            ResolutionOrigin = MediaOrganizationResolutionOrigin.Automatic
        };
        return true;
    }

    private static MediaOrganizationTargetRef? CreateAutomaticTargetRef(
        Guid? existingId,
        string? draftKey)
    {
        if (existingId is { } id)
        {
            return new MediaOrganizationTargetRef { ExistingId = id };
        }

        return string.IsNullOrWhiteSpace(draftKey)
            ? null
            : new MediaOrganizationTargetRef { DraftKey = draftKey };
    }

    private static IReadOnlyList<MetadataExternalIdValue> CreateAutomaticExternalIds(
        string? providerKey,
        string? externalId)
    {
        return string.IsNullOrWhiteSpace(providerKey) || string.IsNullOrWhiteSpace(externalId)
            ? []
            : [new MetadataExternalIdValue(providerKey, externalId, IsPrimary: true)];
    }

    private static void ValidatePage(int skip, int take, int maximumTake, string parameterName)
    {
        if (skip < 0 || take is <= 0 || take > maximumTake)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                $"Skip must be non-negative and take must be between 1 and {maximumTake}.");
        }
    }

    private static void ValidateIndex(int? index, string description)
    {
        if (index is < 0 or > 9999)
        {
            throw new ArgumentOutOfRangeException(
                nameof(index),
                index,
                $"The {description} number must be between 0 and 9999.");
        }
    }

    private static string NormalizeName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return value.Trim();
    }

    private static string NormalizeDraftKey(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return value.Trim();
    }

    private static string? NormalizeOptional(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private sealed record InboxSummaryRow(
        Guid Id,
        MediaItemKind Kind,
        string? PrimaryCategory,
        MediaType? MediaClass,
        Guid? ParentId,
        Guid? RootAncestorId);

    private sealed class GroupedNeighborAccumulator
    {
        public bool SameDirectory { get; set; }

        public HashSet<string> SharedTags { get; } = new(StringComparer.OrdinalIgnoreCase);
    }


    private readonly record struct TargetValidation(
        bool IsValid,
        MediaOrganizationConflictKind ConflictKind,
        string? Message)
    {
        public static TargetValidation Valid { get; } =
            new(true, MediaOrganizationConflictKind.None, null);

        public static TargetValidation Invalid(
            MediaOrganizationConflictKind conflictKind,
            string message) => new(false, conflictKind, message);
    }

    private sealed class OrganizationItemSnapshot
    {
        public long Revision { get; init; }
        public List<MediaRelationValue> Relations { get; init; } = [];
        public Guid ItemId { get; init; }
        public MediaItemKind Kind { get; init; }
        public Guid? ParentId { get; init; }
        public Guid? RootAncestorId { get; init; }
        public MediaItemKind? ParentKind { get; init; }
        public MediaItemKind? RootKind { get; init; }
        public int? IndexNumber { get; init; }
        public int? ParentIndexNumber { get; init; }
        public string? EpisodeNumberText { get; init; }
        public string? EpisodeType { get; init; }
        public int? AirsBeforeSeasonNumber { get; init; }
        public int? AirsBeforeEpisodeNumber { get; init; }
        public int? AirsAfterSeasonNumber { get; init; }
        public int? AirsAfterEpisodeNumber { get; init; }
        public DateTimeOffset? DateLastSaved { get; init; }
        public string? AlbumTitle { get; init; }
        public DateOnly? MusicReleaseDate { get; init; }
        public int? TrackNumber { get; init; }
        public DateOnly? AudioBookReleaseDate { get; init; }
        public int? VolumeNumber { get; init; }
        public DateTime? AudioRecordingDate { get; init; }
        public long? AirDateBinary { get; init; }
        public int? SeasonNumber { get; init; }
        public int? EpisodeNumber { get; init; }
        public DateOnly? MoviePremiereDate { get; init; }
        public long? TvEpisodePremiereDateBinary { get; init; }
        public Guid? SeasonId => Kind == MediaItemKind.TvEpisode && ParentKind == MediaItemKind.TvSeason ? ParentId : null;
        public DateTime? VideoRecordingDate { get; init; }
        public MediaOrganizationResolutionKind ResolutionKind { get; init; }
        public MediaOrganizationResolutionOrigin ResolutionOrigin { get; init; }
        public string? ResolutionEvidenceFingerprint { get; init; }
        public Guid? ResolutionOperationId { get; init; }
        public DateTimeOffset? ResolutionDateModified { get; init; }

        public Guid? CollectionId => Kind switch
        {
            MediaItemKind.Music => ParentId,
            MediaItemKind.AudioBook => ParentId,
            MediaItemKind.RadioEpisode => ParentId,
            MediaItemKind.Movie => ParentId,
            MediaItemKind.TvEpisode when RootKind == MediaItemKind.TvSeries => RootAncestorId,
            _ => null
        };
    }

    private sealed class OrganizationStructureSnapshot
    {
        public long Revision { get; init; }
        public Guid CollectionId { get; init; }
        public MediaItemKind Kind { get; init; }
        public string Name { get; init; } = string.Empty;
        public string? SortName { get; init; }
        public string? Overview { get; init; }
        public Guid? ParentId { get; init; }
        public Guid? RootAncestorId { get; init; }
        public int? IndexNumber { get; init; }
        public DateTimeOffset? DateLastSaved { get; init; }
        public Guid[] LibraryIds { get; init; } = [];
        public string RelatedFingerprint { get; init; } = string.Empty;
    }
}
