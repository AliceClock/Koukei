using System.Collections.Frozen;
using System.Collections.Immutable;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Audio.Radio;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed class MetadataStore(KoukeiDbContext context)
{
    internal bool HasTransaction => context.Database.CurrentTransaction is not null;
    private static readonly MetadataRefreshJobStatus[] ActiveJobStatuses =
    [
        MetadataRefreshJobStatus.Pending,
        MetadataRefreshJobStatus.Running
    ];

    private static readonly MetadataRefreshJobStatus[] TerminalJobStatuses =
    [
        MetadataRefreshJobStatus.Completed,
        MetadataRefreshJobStatus.CompletedWithErrors,
        MetadataRefreshJobStatus.Failed,
        MetadataRefreshJobStatus.Canceled,
        MetadataRefreshJobStatus.Interrupted
    ];

    private static readonly MetadataRefreshItemStatus[] TerminalItemStatuses =
    [
        MetadataRefreshItemStatus.Completed,
        MetadataRefreshItemStatus.Skipped,
        MetadataRefreshItemStatus.Failed,
        MetadataRefreshItemStatus.Canceled
    ];

    public async Task<bool> CanResolvePeopleAsync(Guid itemId, IReadOnlyList<MetadataPersonValue> values, CancellationToken token)
    {
        try { await new MetadataPersonResolver(context).ResolveAsync(itemId, values, token); return true; }
        catch (MetadataPersonIdentityException) { return false; }
    }

    public Task<MediaItemKind?> GetItemKindAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        context.MediaItems.AsNoTracking().TagWith("Koukei metadata: item kind")
            .Where(item => item.Id == itemId)
            .Select(item => (MediaItemKind?)EF.Property<MediaItemKind>(item, "ItemKind"))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<MetadataRefreshContextSnapshot>> GetRefreshContextsAsync(
        IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        cancellationToken.ThrowIfCancellationRequested();
        var result = new List<MetadataRefreshContextSnapshot>();
        foreach (var batch in itemIds.Distinct().Chunk(400))
        {
            var items = await context.MediaItems.AsNoTracking()
                .TagWith("Koukei refresh: context items")
                .Where(item => batch.Contains(item.Id))
                .Select(item => new { item.Id, Kind = EF.Property<MediaItemKind>(item, "ItemKind") }).ToListAsync(cancellationToken);
            if (items.Count == 0) continue;
            var ids = items.Select(item => item.Id).ToArray();
            var memberships = await context.LibraryMemberships.AsNoTracking()
                .TagWith("Koukei refresh: context libraries")
                .Where(link => ids.Contains(link.ItemId))
                .Select(link => new { link.ItemId, link.LibraryId }).ToListAsync(cancellationToken);
            var libraries = memberships.ToLookup(link => link.ItemId, link => link.LibraryId);
            var byId = items.ToDictionary(item => item.Id);
            foreach (var id in batch)
                if (byId.TryGetValue(id, out var item))
                    result.Add(new(id, item.Kind, libraries[id].Order().ToArray()));
        }
        return result;
    }

    public async Task<MetadataItemSnapshot?> GetItemSnapshotAsync(
        Guid itemId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
        var snapshot = await ReadItemSnapshotAsync(itemId, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return snapshot;
    }

    private async Task<MetadataItemSnapshot?> ReadItemSnapshotAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var item = await context.MediaItems
            .AsNoTracking()
            .Include(entity => entity.LibraryMemberships)
            .Include(entity => entity.Genres).ThenInclude(link => link.Genre)
            .Include(entity => entity.Tags).ThenInclude(link => link.Tag)
            .Include(entity => entity.RelatedPeople).ThenInclude(link => link.Person)
            .Include(entity => entity.Studios).ThenInclude(link => link.Studio)
            .Include(entity => entity.Ratings).ThenInclude(link => link.Rating)
            .Include(entity => entity.Images).ThenInclude(image => image.MediaFile)
            .Include(entity => entity.Artwork).ThenInclude(image => image.Asset)
            .Include(entity => entity.MetadataExternalIds)
            .Include(entity => entity.MetadataFieldLocks)
            .Include(entity => entity.MetadataFieldSources)
            .Include(entity => entity.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File)
            .Include(entity => entity.MetadataDocument!).ThenInclude(document => document.File)
            .AsSplitQuery()
            .FirstOrDefaultAsync(entity => entity.Id == itemId, cancellationToken);

        if (item is null) return null;
        var ids = item.RelatedPeople.Select(x => x.PersonId).Distinct().ToArray();
        var profiles = await context.Set<CreditMetadataProfile>().AsNoTracking().Where(x => x.PersonId != null && ids.Contains(x.PersonId.Value))
            .Include(x => x.Identities).ToListAsync(cancellationToken);
        var identities = profiles.ToDictionary(x => x.PersonId!.Value, x => (IReadOnlyDictionary<string, string>)x.Identities
            .GroupBy(i => i.ProviderKey).Where(g => g.Select(i => i.ExternalId).Distinct().Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().ExternalId));
        var snapshot = ToSnapshot(item, identities);
        snapshot.RelatedRevisions = await ReadRelatedRevisionsAsync(item, item is MusicAlbum, null, cancellationToken);
        if (item is Music)
            snapshot.LibraryRevisions = await ReadLibraryRevisionsAsync(item.Id, cancellationToken);
        snapshot.DatabaseId = await context.DatabaseIdentities.AsNoTracking().Select(x => (Guid?)x.OriginId).SingleOrDefaultAsync(cancellationToken);
        return snapshot;
    }

    private async Task<IReadOnlyDictionary<Guid, long>> ReadRelatedRevisionsAsync(
        MediaItem item, bool includeTracks, Guid? destinationAlbumId, CancellationToken token)
    {
        if (item is not Music && !includeTracks) return new Dictionary<Guid, long>();
        var parentId = item is Music ? item.Membership?.ParentId : null;
        return await context.MediaItems.AsNoTracking()
            .Where(value => value.Id == parentId || value.Id == destinationAlbumId ||
                includeTracks && value is Music && value.Membership != null && value.Membership.ParentId == item.Id)
            .Select(value => new { value.Id, value.Revision }).ToDictionaryAsync(value => value.Id, value => value.Revision, token);
    }

    private Task<Dictionary<Guid, long>> ReadLibraryRevisionsAsync(Guid itemId, CancellationToken token) =>
        context.MediaLibraries.AsNoTracking().Where(library => library.Memberships.Any(link => link.ItemId == itemId))
            .Select(library => new { library.Id, library.Revision })
            .ToDictionaryAsync(library => library.Id, library => library.Revision, token);

    private async Task SaveAggregateAsync(Guid itemId, long expectedRevision, Func<Task> operation, CancellationToken token)
    {
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before changing metadata.");
        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "metadata_fields_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            var revision = await context.MediaItems.AsNoTracking().Where(item => item.Id == itemId)
                .Select(item => (long?)item.Revision).SingleOrDefaultAsync(token)
                ?? throw new InvalidOperationException("The media item no longer exists.");
            if (expectedRevision <= 0 || revision != expectedRevision) throw new MetadataConcurrencyException(itemId);
            await operation();
            if (owned is not null) await transaction.CommitAsync(token);
            else await transaction.ReleaseSavepointAsync(savepoint, token);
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

    public async Task SetExternalIdsAsync(
        Guid itemId,
        long expectedRevision,
        IReadOnlyList<MetadataExternalIdValue> externalIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(externalIds);
        var normalized = NormalizeExternalIds(externalIds);

        await SaveAggregateAsync(itemId, expectedRevision, async () =>
        {
        if (!await context.MediaItems.AnyAsync(entity => entity.Id == itemId, cancellationToken))
        {
            throw new InvalidOperationException($"Media item '{itemId}' does not exist.");
        }

        var existing = await context.MediaMetadataExternalIds
            .Where(entity => entity.ItemId == itemId)
            .ToListAsync(cancellationToken);
        context.MediaMetadataExternalIds.RemoveRange(existing);
        context.MediaMetadataExternalIds.AddRange(normalized.Select(value => ToEntity(itemId,
            value.ResourceType is null && existing.FirstOrDefault(old => old.ProviderKey == value.ProviderKey && old.ExternalId == value.ExternalId) is { } retained
                ? value with { ResourceType = retained.ResourceType } : value)));
        await context.SaveChangesAsync(cancellationToken);
        }, cancellationToken);
    }

    public async Task SetFieldLocksAsync(
        Guid itemId,
        long expectedRevision,
        IReadOnlyCollection<MetadataField> lockedFields,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lockedFields);
        var requested = lockedFields.Distinct().ToHashSet();

        await SaveAggregateAsync(itemId, expectedRevision, async () =>
        {
        if (!await context.MediaItems.AnyAsync(entity => entity.Id == itemId, cancellationToken))
        {
            throw new InvalidOperationException($"Media item '{itemId}' does not exist.");
        }

        var existing = await context.MediaMetadataFieldLocks
            .Where(entity => entity.ItemId == itemId)
            .ToListAsync(cancellationToken);
        context.MediaMetadataFieldLocks.RemoveRange(existing.Where(entity => !requested.Contains(entity.Field)));

        var existingFields = existing.Select(entity => entity.Field).ToHashSet();
        var now = DateTimeOffset.UtcNow;
        context.MediaMetadataFieldLocks.AddRange(requested
            .Where(field => !existingFields.Contains(field))
            .Select(field => new MediaMetadataFieldLock
            {
                ItemId = itemId,
                Field = field,
                DateLocked = now
            }));

        await context.SaveChangesAsync(cancellationToken);
        }, cancellationToken);
    }

    private void ClearMetadataTracking()
    {
        // Shared dictionaries stay available across a batch. Editable aggregates and their
        // relationships must be reloaded; failed writes clear the entire tracker instead.
        foreach (var entry in context.ChangeTracker.Entries().ToArray())
            if (entry.Entity is not (Tag or Genre or Rating)) entry.State = EntityState.Detached;
    }

    private string PreparedDatabaseKey => context.Database.GetDbConnection().DataSource is "" or ":memory:"
        ? ":memory:" : Path.GetFullPath(context.Database.GetDbConnection().DataSource);

    public async Task<PreparedMetadataItemUpdate> PrepareItemMetadataAsync(MetadataItemUpdate update, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before applying metadata.");
        static MetadataValue<IReadOnlyList<T>> Copy<T>(MetadataValue<IReadOnlyList<T>> value) => value.IsSpecified
            ? MetadataValue<IReadOnlyList<T>>.From(value.Value?.ToImmutableArray()) : default;
        update = update with
        {
            RelatedRevisions = update.RelatedRevisions.ToFrozenDictionary(), LibraryRevisions = update.LibraryRevisions.ToFrozenDictionary(),
            Genres = Copy(update.Genres), Tags = Copy(update.Tags), Studios = Copy(update.Studios), Ratings = Copy(update.Ratings),
            People = update.People.IsSpecified ? MetadataValue<IReadOnlyList<MetadataPersonValue>>.From(update.People.Value?
                .Select(person => person with { ProviderIds = person.ProviderIds?.ToFrozenDictionary() }).ToImmutableArray()) : default,
            ExternalIdsToUpsert = update.ExternalIdsToUpsert.ToImmutableArray(), ExternalIdProviderKeysToRemove = update.ExternalIdProviderKeysToRemove.ToImmutableArray(),
            FieldSourcesToUpsert = update.FieldSourcesToUpsert.ToImmutableArray(), FieldSourcesToRemove = update.FieldSourcesToRemove.ToImmutableArray(),
            FieldsToLock = update.FieldsToLock.ToImmutableArray(), FieldsToUnlock = update.FieldsToUnlock.ToImmutableArray(),
            ImagesToUpsert = update.ImagesToUpsert.ToImmutableArray(), ImageSlotsToRemove = update.ImageSlotsToRemove.ToImmutableArray()
        };
        ValidateUpdate(update);
        var revision = await context.MediaItems.AsNoTracking().Where(item => item.Id == update.ItemId)
            .Select(item => (long?)item.Revision).SingleOrDefaultAsync(cancellationToken);
        if (revision is null || update.ExpectedRevision <= 0 || revision != update.ExpectedRevision)
            throw new MetadataConcurrencyException(update.ItemId);
        var assetStore = new ArtworkAssetStore(context);
        var databaseId = await context.DatabaseIdentities.AsNoTracking().Select(x => x.OriginId).SingleAsync(cancellationToken);
        var preparedImages = new Dictionary<MetadataImageSlot, PreparedArtworkAsset>();
        try
        {
            foreach (var image in update.ImagesToUpsert.DistinctBy(image => (image.ImageType, image.ImageIndex)))
            {
                if (string.IsNullOrWhiteSpace(image.Path) || string.IsNullOrWhiteSpace(image.ContentType))
                    throw new ArgumentException("Formal artwork requires a stored asset and image format.");
                preparedImages.Add(new(image.ImageType, image.ImageIndex),
                    await assetStore.PrepareAsync(image.Path, image.ContentType, image.Width, image.Height, cancellationToken));
            }
            return new(PreparedDatabaseKey, databaseId, assetStore.Root, update, preparedImages.ToFrozenDictionary());
        }
        catch { foreach (var image in preparedImages.Values) image.Dispose(); throw; }
    }

    public async Task<MetadataItemApplyResult> ApplyItemMetadataAsync(MetadataItemUpdate update, CancellationToken cancellationToken = default)
    {
        using var prepared = await PrepareItemMetadataAsync(update, cancellationToken);
        return await ApplyPreparedItemMetadataAsync(prepared, cancellationToken);
    }

    private async Task ValidatePreparedBindingAsync(PreparedMetadataItemUpdate prepared, CancellationToken cancellationToken)
    {
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before applying metadata.");
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (!comparer.Equals(PreparedDatabaseKey, prepared.DatabaseKey) ||
            !comparer.Equals(new ArtworkAssetStore(context).Root, prepared.AssetRoot) || prepared.DatabaseId !=
            await context.DatabaseIdentities.AsNoTracking().Select(x => x.OriginId).SingleAsync(cancellationToken))
            throw new InvalidOperationException("Prepared metadata belongs to another database or asset store.");
    }

    public async Task ValidatePreparedItemMetadataAsync(PreparedMetadataItemUpdate prepared, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        using var use = prepared.Acquire();
        await ValidatePreparedBindingAsync(prepared, cancellationToken);
        var revision = await context.MediaItems.AsNoTracking().Where(item => item.Id == prepared.Update.ItemId)
            .Select(item => (long?)item.Revision).SingleOrDefaultAsync(cancellationToken);
        if (revision != prepared.Update.ExpectedRevision) throw new MetadataConcurrencyException(prepared.Update.ItemId);
    }

    public async Task<MetadataItemApplyResult> ApplyPreparedItemMetadataAsync(PreparedMetadataItemUpdate prepared, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        using var use = prepared.Acquire();
        await ValidatePreparedBindingAsync(prepared, cancellationToken);
        ClearMetadataTracking();
        var update = prepared.Update; var preparedImages = prepared.Images;

        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "metadata_apply_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, cancellationToken);
        try
        {
        var item = await context.MediaItems
            .Include(entity => entity.Genres).ThenInclude(link => link.Genre)
            .Include(entity => entity.Tags).ThenInclude(link => link.Tag)
            .Include(entity => entity.RelatedPeople).ThenInclude(link => link.Person)
            .Include(entity => entity.Studios).ThenInclude(link => link.Studio)
            .Include(entity => entity.Ratings).ThenInclude(link => link.Rating)
            .Include(entity => entity.Images).ThenInclude(image => image.MediaFile)
            .Include(entity => entity.Artwork).ThenInclude(image => image.Asset)
            .Include(entity => entity.MetadataExternalIds)
            .Include(entity => entity.MetadataFieldLocks)
            .Include(entity => entity.MetadataFieldSources)
            .AsSplitQuery()
            .FirstOrDefaultAsync(entity => entity.Id == update.ItemId, cancellationToken)
            ?? throw new InvalidOperationException($"Media item '{update.ItemId}' does not exist.");

        {
            var storedVersion = await context.MediaItems.AsNoTracking().Where(value => value.Id == item.Id)
                .Select(value => value.Revision).SingleAsync(cancellationToken);
            if (update.ExpectedRevision <= 0 || storedVersion != update.ExpectedRevision || item.Revision != storedVersion)
                throw new MetadataConcurrencyException(item.Id);
        }

        if (item is Music && update.NewAlbumDraftId is { } draftId &&
            await context.MediaItems.AsNoTracking().AnyAsync(value => value.Id == draftId, cancellationToken))
            throw new MetadataConcurrencyException(draftId);

        var albumNameChanged = item is MusicAlbum && update.Name.IsSpecified && update.Name.Value != item.Name;
        var related = await ReadRelatedRevisionsAsync(item, albumNameChanged,
            item is Music ? update.ExistingAlbumId : null, cancellationToken);
        foreach (var entry in related)
            if (!update.RelatedRevisions.TryGetValue(entry.Key, out var expected) || expected <= 0 || expected != entry.Value)
                throw new MetadataConcurrencyException(entry.Key);

        var createdAlbumLibraries = new Dictionary<Guid, long>();
        if (item is Music && update.NewAlbumDraftId is not null)
        {
            createdAlbumLibraries = await ReadLibraryRevisionsAsync(item.Id, cancellationToken);
            if (createdAlbumLibraries.Count > 1)
                throw new InvalidOperationException("Select a destination library before creating an album for a shared track.");
            if (!createdAlbumLibraries.Keys.ToHashSet().SetEquals(update.LibraryRevisions.Keys))
                throw new MetadataConcurrencyException(item.Id);
            foreach (var library in createdAlbumLibraries)
                if (!update.LibraryRevisions.TryGetValue(library.Key, out var expected) || expected <= 0 || expected != library.Value)
                    throw new MetadataConcurrencyException(library.Key);
        }

        var requestedFields = GetRequestedFields(update);
        if (MediaCreditProjection.HasArtistProjection(item.Kind) && (update.Artist.IsSpecified || update.People.IsSpecified))
        {
            requestedFields.Add(MetadataField.People);
            requestedFields.Add(MetadataField.Artist);
        }
        if (item is Music musicTarget && (update.NewAlbumDraftId is not null ||
            update.ExistingAlbumId is { } targetAlbum && targetAlbum != musicTarget.Membership?.ParentId))
            requestedFields.Add(MetadataField.Album);
        var unlockedInRequest = update.FieldsToUnlock.ToHashSet();
        var blockedFields = item.MetadataFieldLocks
            .Select(entity => entity.Field)
            .Where(field => !unlockedInRequest.Contains(field))
            .Intersect(requestedFields)
            .ToList();
        if (!update.OverwriteLockedFields && (blockedFields.Count > 0 || (item.IsLocked && requestedFields.Count > 0)))
        {
            var detail = item.IsLocked ? "the item" : string.Join(", ", blockedFields);
            throw new InvalidOperationException($"Cannot update locked metadata on {detail}.");
        }

        IReadOnlyList<MetadataPersonValue>? personValues = update.People.IsSpecified ? (update.People.Value ?? []).OrderBy(value => value.SortOrder).ToArray() : null;
        if (update.Artist.IsSpecified && !update.People.IsSpecified)
            throw new MetadataPersonIdentityException();
        // Resolve all identities before mutating any metadata or credit rows.
        var resolution = personValues is null ? null : await new MetadataPersonResolver(context).ResolveAsync(item.Id, personValues, cancellationToken);
        ApplyScalarFields(item, update);
        if (item is Music music)
        {
            await MusicAlbumRules.AssignAsync(context, music,
                update.ExistingAlbumId ?? (update.NewAlbumDraftId is null ? (music.Membership == null ? (Guid?)null : music.Membership.ParentId) : null),
                update.NewAlbumDraftId, update.NewAlbumName, cancellationToken);
        }
        if (item is MusicAlbum album)
        {
            if (string.IsNullOrWhiteSpace(album.Name)) throw new InvalidOperationException(MusicAlbumRules.Required);
            if (albumNameChanged)
            {
                var now = DateTimeOffset.UtcNow;
                await context.MusicTracks.Where(track => track.Membership != null && track.Membership.ParentId == album.Id && track.AlbumTitle != album.Name)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(track => track.AlbumTitle, album.Name)
                        .SetProperty(track => track.Revision, track => track.Revision + 1)
                        .SetProperty(track => track.DateLastSaved, now), cancellationToken);
            }
        }
        if (update.Genres.IsSpecified)
        {
            await ReplaceGenresAsync(item, update.Genres.Value ?? [], cancellationToken);
        }

        if (update.Tags.IsSpecified)
        {
            await ReplaceTagsAsync(item, update.Tags.Value ?? [], cancellationToken);
        }

        if (resolution is not null)
        {
            context.People.AddRange(resolution.NewPeople);
            context.AddRange(resolution.Profiles);
            var resolved = resolution.Credits.Select(x =>
            {
                var person = context.People.Local.FirstOrDefault(p => p.Id == x.Person.Id);
                if (person is null) { person = x.Person; context.Attach(person); }
                return (person, x.Credit.Role, x.Credit.RoleName, x.Credit.CreditedAs);
            }).ToArray();
            MediaCreditAssociationStore.ReplaceLinks(context, item, resolved);
        }

        if (update.Studios.IsSpecified)
        {
            await ReplaceStudiosAsync(item, update.Studios.Value ?? [], cancellationToken);
        }

        if (update.Ratings.IsSpecified)
        {
            await ReplaceRatingsAsync(item, update.Ratings.Value ?? [], cancellationToken);
        }

        ApplyExternalIdChanges(item, update);
        ApplyFieldSourceChanges(item, update);
        ApplyFieldLockChanges(item, update);
        await ApplyImageChangesAsync(item, update, preparedImages, cancellationToken);

        var refreshedAt = DateTimeOffset.UtcNow;
        item.DateLastRefreshed = refreshedAt;
        item.MetadataStatus = MediaMetadataStatus.Ready;
        if (update.RequestNfoExport) context.MediaNfoExports.Add(new MediaNfoExport { ItemId = item.Id });
        await context.SaveChangesAsync(cancellationToken);
        foreach (var library in createdAlbumLibraries)
            if (await context.MediaLibraries.Where(value => value.Id == library.Key && value.Revision == library.Value)
                .ExecuteUpdateAsync(setters => setters.SetProperty(value => value.Revision, value => value.Revision + 1)
                    .SetProperty(value => value.DateLastSaved, refreshedAt), cancellationToken) != 1)
                throw new MetadataConcurrencyException(library.Key);
        if (owned is not null) await transaction.CommitAsync(cancellationToken);
        else await transaction.ReleaseSavepointAsync(savepoint, cancellationToken);

        return new MetadataItemApplyResult(item.Id, item.DateLastSaved, refreshedAt);
        }
        catch
        {
            if (owned is not null) await transaction.RollbackAsync(CancellationToken.None);
            else
            {
                await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
                await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
            }
            context.ChangeTracker.Clear();
            throw;
        }
        finally { ClearMetadataTracking(); }
    }

    public async Task<IReadOnlyList<Guid>> ResolveRefreshItemIdsAsync(
        Guid? mediaLibraryId,
        Guid? collectionId,
        bool includeChildren,
        CancellationToken cancellationToken = default)
    {
        if (mediaLibraryId is null && collectionId is null)
        {
            throw new ArgumentException("A media library or collection ID is required.");
        }

        HashSet<Guid>? libraryItems = null;
        if (mediaLibraryId is { } libraryId)
        {
            if (!await context.MediaLibraries.AnyAsync(entity => entity.Id == libraryId, cancellationToken))
            {
                throw new InvalidOperationException($"Media library '{libraryId}' does not exist.");
            }

            var libraryRows = await context.MediaItems
                .Where(entity => entity.LibraryMemberships.Any(link => link.LibraryId == libraryId))
                .Select(entity => new { entity.Id, ParentId=(entity.Membership == null ? (Guid?)null : entity.Membership.ParentId), RootAncestorId = (entity.Ancestry == null ? (Guid?)null : entity.Ancestry.RootId) })
                .ToListAsync(cancellationToken);
            libraryItems = libraryRows.Select(entity => entity.Id).ToHashSet();
            libraryItems.UnionWith(libraryRows.Where(entity => entity.ParentId.HasValue).Select(entity => entity.ParentId!.Value));
            libraryItems.UnionWith(libraryRows.Where(entity => entity.RootAncestorId.HasValue).Select(entity => entity.RootAncestorId!.Value));
        }

        if (collectionId is null)
        {
            return await OrderRefreshItemsParentFirstAsync(libraryItems!, cancellationToken);
        }

        if (!await context.MediaItems.AnyAsync(entity => entity.Id == collectionId.Value, cancellationToken))
        {
            throw new InvalidOperationException($"Media collection '{collectionId}' does not exist.");
        }

        var collectionItems = new HashSet<Guid> { collectionId.Value };
        if (includeChildren)
        {
            var frontier = new HashSet<Guid> { collectionId.Value };
            while (frontier.Count > 0)
            {
                var discovered = await FindDirectChildrenAsync(frontier, cancellationToken);
                discovered.ExceptWith(collectionItems);
                if (discovered.Count == 0)
                {
                    break;
                }

                collectionItems.UnionWith(discovered);
                frontier = discovered;
            }
        }

        if (libraryItems is not null)
        {
            collectionItems.RemoveWhere(id => id != collectionId.Value && !libraryItems.Contains(id));
        }

        return await OrderRefreshItemsParentFirstAsync(collectionItems, cancellationToken);
    }

    /// <summary>
    /// Returns a stable topological order so collection metadata is refreshed before the
    /// seasons/episodes, albums/tracks, or series members that inherit its identity. A corrupt
    /// parent cycle cannot deadlock a refresh; remaining cyclic rows are appended deterministically.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> OrderRefreshItemsParentFirstAsync(
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        if (itemIds.Count == 0)
        {
            return [];
        }

        var rows = await context.MediaItems
            .AsNoTracking()
            .Where(item => itemIds.Contains(item.Id))
            .Select(item => new RefreshOrderRow(
                item.Id,
                (item.Membership == null ? (Guid?)null : item.Membership.ParentId),
                item.Kind,
                item.ParentIndexNumber,
                item.IndexNumber,
                item.Name))
            .ToListAsync(cancellationToken);
        var remaining = rows.ToDictionary(row => row.Id);
        var result = new List<Guid>(rows.Count);
        while (remaining.Count > 0)
        {
            var ready = remaining.Values
                .Where(row => row.ParentId is not { } parentId || !remaining.ContainsKey(parentId))
                .OrderBy(row => RefreshKindPriority(row.Kind))
                .ThenBy(row => row.ParentIndexNumber ?? int.MaxValue)
                .ThenBy(row => row.IndexNumber ?? int.MaxValue)
                .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Id)
                .ToArray();
            if (ready.Length == 0)
            {
                result.AddRange(remaining.Keys.Order());
                break;
            }

            foreach (var row in ready)
            {
                result.Add(row.Id);
                remaining.Remove(row.Id);
            }
        }

        return result;
    }

    private static int RefreshKindPriority(MediaItemKind kind) => kind switch
    {
        MediaItemKind.MovieSeries or MediaItemKind.TvSeries or
        MediaItemKind.AudioBookSeries or MediaItemKind.Radio => 0,
        MediaItemKind.TvSeason or MediaItemKind.MusicAlbum => 1,
        _ => 2
    };

    private sealed record RefreshOrderRow(
        Guid Id,
        Guid? ParentId,
        MediaItemKind Kind,
        int? ParentIndexNumber,
        int? IndexNumber,
        string Name);

    public async Task<MetadataProviderCacheValue?> GetProviderCacheAsync(
        string providerKey,
        string requestKey,
        string culture,
        bool allowExpired = false,
        CancellationToken cancellationToken = default)
    {
        var normalizedProvider = NormalizeProviderKey(providerKey);
        var normalizedRequest = NormalizeRequired(requestKey, nameof(requestKey), 512);
        var normalizedCulture = NormalizeRequired(culture, nameof(culture), 64);
        var now = DateTimeOffset.UtcNow;

        var entity = await context.MetadataProviderCaches
            .AsNoTracking()
            .FirstOrDefaultAsync(cache =>
                cache.ProviderKey == normalizedProvider &&
                cache.RequestKey == normalizedRequest &&
                cache.Culture == normalizedCulture,
                cancellationToken);
        if (entity is null || (!allowExpired && entity.ExpiresAt <= now))
        {
            return null;
        }

        return new MetadataProviderCacheValue(
            entity.ProviderKey,
            entity.RequestKey,
            entity.Culture,
            entity.PayloadJson,
            entity.ExpiresAt,
            entity.ETag,
            entity.ResponseLastModified,
            entity.FailureUntil,
            entity.DateModified,
            entity.ExpiresAt <= now);
    }

    private void ClearProviderCacheTracking()
    {
        foreach (var entry in context.ChangeTracker.Entries<MetadataProviderCache>().ToArray())
            entry.State = EntityState.Detached;
    }

    private async Task<T> WriteProviderCacheAsync<T>(Func<Task<T>> write, CancellationToken token)
    {
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before writing provider cache.");
        ClearProviderCacheTracking();
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "provider_cache_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            var result = await write();
            if (owned is not null) await transaction.CommitAsync(token);
            else await transaction.ReleaseSavepointAsync(savepoint, token);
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
        finally { ClearProviderCacheTracking(); }
    }

    public async Task PutProviderCacheAsync(
        MetadataProviderCacheValue value,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        var providerKey = NormalizeProviderKey(value.ProviderKey);
        var requestKey = NormalizeRequired(value.RequestKey, nameof(value.RequestKey), 512);
        var culture = NormalizeRequired(value.Culture, nameof(value.Culture), 64);
        if (string.IsNullOrWhiteSpace(value.PayloadJson))
        {
            throw new ArgumentException("A provider cache payload is required.", nameof(value));
        }

        await WriteProviderCacheAsync(async () =>
        {
            var entity = await context.MetadataProviderCaches.FirstOrDefaultAsync(cache =>
                cache.ProviderKey == providerKey &&
                cache.RequestKey == requestKey &&
                cache.Culture == culture,
                cancellationToken);
            if (entity is null)
            {
                entity = new MetadataProviderCache
                {
                    ProviderKey = providerKey,
                    RequestKey = requestKey,
                    Culture = culture
                };
                context.MetadataProviderCaches.Add(entity);
            }

            entity.PayloadJson = value.PayloadJson;
            entity.ETag = NormalizeOptional(value.ETag);
            entity.ResponseLastModified = value.ResponseLastModified;
            entity.ExpiresAt = value.ExpiresAt;
            entity.FailureUntil = value.FailureUntil;
            entity.DateModified = DateTimeOffset.UtcNow;
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }

    public async Task<bool> RemoveProviderCacheAsync(
        string providerKey,
        string requestKey,
        string culture,
        CancellationToken cancellationToken = default)
    {
        var normalizedProvider = NormalizeProviderKey(providerKey);
        var normalizedRequest = NormalizeRequired(requestKey, nameof(requestKey), 512);
        var normalizedCulture = NormalizeRequired(culture, nameof(culture), 64);
        return await WriteProviderCacheAsync(async () =>
        {
            var entity = await context.MetadataProviderCaches.FirstOrDefaultAsync(cache =>
                cache.ProviderKey == normalizedProvider &&
                cache.RequestKey == normalizedRequest &&
                cache.Culture == normalizedCulture,
                cancellationToken);
            if (entity is null)
            {
                return false;
            }

            context.MetadataProviderCaches.Remove(entity);
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }


    private void ClearRefreshJobTracking()
    {
        foreach (var entry in context.ChangeTracker.Entries().Where(entry =>
            entry.Entity is MetadataRefreshJob or MetadataRefreshJobItem).ToArray()) entry.State = EntityState.Detached;
    }

    private async Task<T> WriteRefreshJobAsync<T>(Func<Task<T>> write, CancellationToken token)
    {
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before changing refresh jobs.");
        ClearRefreshJobTracking();
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "refresh_job_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            var result = await write();
            if (owned is not null) await transaction.CommitAsync(token);
            else await transaction.ReleaseSavepointAsync(savepoint, token);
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
        finally { ClearRefreshJobTracking(); }
    }

    public async Task<MetadataRefreshJob> CreateRefreshJobAsync(
        MetadataRefreshJobCreate request,
        CancellationToken cancellationToken = default)
    {
        return await WriteRefreshJobAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(request.ItemIds);
            var itemIds = request.ItemIds.Distinct().ToList();

            if (request.MediaLibraryId is { } mediaLibraryId &&
                !await context.MediaLibraries.AnyAsync(entity => entity.Id == mediaLibraryId, cancellationToken))
            {
                throw new InvalidOperationException($"Media library '{mediaLibraryId}' does not exist.");
            }

            var existingItemCount = await context.MediaItems.CountAsync(entity => itemIds.Contains(entity.Id), cancellationToken);
            if (existingItemCount != itemIds.Count)
            {
                throw new InvalidOperationException("One or more refresh job media items do not exist.");
            }

            var job = new MetadataRefreshJob
            {
                MediaLibraryId = request.MediaLibraryId,
                Trigger = request.Trigger,
                Mode = request.Mode,
                Status = MetadataRefreshJobStatus.Pending,
                PreferredLanguage = NormalizeOptional(request.PreferredLanguage),
                Region = NormalizeOptional(request.Region),
                TotalItems = itemIds.Count,
                Items = itemIds.Select(itemId => new MetadataRefreshJobItem
                {
                    ItemId = itemId,
                    Status = MetadataRefreshItemStatus.Pending
                }).ToList()
            };

            context.MetadataRefreshJobs.Add(job);
            await context.SaveChangesAsync(cancellationToken);
            return job;
        }, cancellationToken);
    }

    public async Task<MetadataRefreshJobDetailSnapshot?> GetRefreshJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
        var job = await context.MetadataRefreshJobs.IgnoreAutoIncludes().AsNoTracking()
            .Where(entity => entity.Id == jobId)
            .Select(entity => new MetadataRefreshJobDetailSnapshot
            {
                Id = entity.Id, MediaLibraryId = entity.MediaLibraryId,
                Trigger = entity.Trigger, Mode = entity.Mode, Status = entity.Status,
                PreferredLanguage = entity.PreferredLanguage, Region = entity.Region,
                TotalItems = entity.TotalItems, CompletedItems = entity.CompletedItems,
                FailedItems = entity.FailedItems, AmbiguousItems = entity.AmbiguousItems,
                CreatedAt = entity.CreatedAt, StartedAt = entity.StartedAt,
                CompletedAt = entity.CompletedAt, CancellationRequestedAt = entity.CancellationRequestedAt,
                ErrorMessage = entity.ErrorMessage
            }).SingleOrDefaultAsync(cancellationToken);
        if (job is null) return null;

        job.Items = await context.MetadataRefreshJobItems.IgnoreAutoIncludes().AsNoTracking()
            .TagWith("Koukei metadata job: detail items")
            .Where(entity => entity.MetadataRefreshJobId == jobId)
            .OrderBy(entity => entity.Id)
            .Select(entity => new MetadataRefreshJobItemSnapshot(
                entity.Id, entity.MetadataRefreshJobId, entity.ItemId, entity.Item.Name,
                entity.Status, entity.ProviderKey, entity.ExternalId, entity.CandidateScore,
                entity.ChangeSummaryJson, entity.ErrorMessage, entity.StartedAt, entity.CompletedAt))
            .ToListAsync(cancellationToken);
        return job;
    }

    public async Task<PagedResult<MetadataRefreshJobCard>> GetRefreshJobsAsync(
        Guid? mediaLibraryId = null,
        string? cursor = null,
        int take = 50,
        CancellationToken cancellationToken = default)
    {
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
        if (take is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(take), "Take must be between 1 and 500.");
        }

        var continuation = MetadataJobCursor.Read(cursor, mediaLibraryId);
        var query = context.MetadataRefreshJobs.IgnoreAutoIncludes().AsNoTracking().AsQueryable();
        if (mediaLibraryId is { } libraryId)
        {
            query = query.Where(entity => entity.MediaLibraryId == libraryId);
        }

        var totalCount = continuation?.Total ?? await query.CountAsync(cancellationToken);
        if (continuation is not null) query = continuation.Apply(query);
        var items = await query
            .OrderByDescending(entity => entity.CreatedAt)
            .ThenByDescending(entity => entity.Id)
            .Take(take + 1)
            .Select(job => new MetadataRefreshJobCard(job.Id, job.MediaLibraryId, job.Status,
                job.TotalItems, job.CompletedItems, job.AmbiguousItems, job.FailedItems, job.CreatedAt, job.CompletedAt, job.ErrorMessage))
            .ToListAsync(cancellationToken);
        var hasMore = items.Count > take;
        if (hasMore) items.RemoveAt(items.Count - 1);
        return new PagedResult<MetadataRefreshJobCard>
        {
            Items = items,
            TotalCount = totalCount,
            Skip = continuation?.Offset ?? 0,
            Take = take,
            NextCursor = hasMore ? MetadataJobCursor.Create(mediaLibraryId, items[^1], totalCount, (continuation?.Offset ?? 0) + items.Count) : null
        };
    }

    public async Task<MetadataRefreshJob> StartRefreshJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        return await WriteRefreshJobAsync(async () =>
        {
            var job = await LoadJobAsync(jobId, cancellationToken);
            if (job.Status != MetadataRefreshJobStatus.Pending)
            {
                throw new InvalidOperationException($"Refresh job '{jobId}' is not pending.");
            }

            job.Status = MetadataRefreshJobStatus.Running;
            job.StartedAt = DateTimeOffset.UtcNow;
            await SetMediaMetadataStatusesAsync(
                job.Items.Select(entity => entity.ItemId),
                MediaMetadataStatus.Refreshing,
                cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
            return job;
        }, cancellationToken);
    }

    public async Task<MetadataRefreshJobItem> UpdateRefreshJobItemAsync(
        Guid jobId,
        MetadataRefreshJobItemUpdate update,
        CancellationToken cancellationToken = default)
    {
        return await WriteRefreshJobAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(update);
            if (update.CandidateScore is < 0 or > 1)
            {
                throw new ArgumentOutOfRangeException(nameof(update), "Candidate score must be between zero and one.");
            }

            var job = await LoadJobAsync(jobId, cancellationToken);
            if (job.Status != MetadataRefreshJobStatus.Running)
            {
                throw new InvalidOperationException($"Refresh job '{jobId}' is not running.");
            }

            var item = job.Items.FirstOrDefault(entity => entity.ItemId == update.ItemId)
                ?? throw new InvalidOperationException(
                    $"Media item '{update.ItemId}' is not part of refresh job '{jobId}'.");
            if (TerminalItemStatuses.Contains(item.Status))
            {
                throw new InvalidOperationException("A completed refresh job item cannot be updated.");
            }

            var now = DateTimeOffset.UtcNow;
            item.Status = update.Status;
            item.ProviderKey = NormalizeOptional(update.ProviderKey)?.ToLowerInvariant();
            item.ExternalId = NormalizeOptional(update.ExternalId);
            item.CandidateScore = update.CandidateScore;
            item.ChangeSummaryJson = update.ChangeSummaryJson;
            item.ErrorMessage = update.ErrorMessage;
            item.StartedAt ??= now;
            if (TerminalItemStatuses.Contains(update.Status))
            {
                item.CompletedAt = now;
                var metadataStatus = update.Status == MetadataRefreshItemStatus.Failed
                    ? MediaMetadataStatus.Failed
                    : update.Status == MetadataRefreshItemStatus.Canceled
                        ? MediaMetadataStatus.NotStarted
                        : MediaMetadataStatus.Ready;
                await SetMediaMetadataStatusesAsync([update.ItemId], metadataStatus, cancellationToken);
            }

            RecalculateJobCounters(job);
            await context.SaveChangesAsync(cancellationToken);
            return item;
        }, cancellationToken);
    }

    public async Task<bool> CompleteAwaitingRefreshJobItemAsync(
        Guid jobId,
        Guid itemId,
        string? changeSummaryJson = null,
        CancellationToken cancellationToken = default)
    {
        return await WriteRefreshJobAsync(async () =>
        {
            var job = await LoadJobAsync(jobId, cancellationToken);
            // Review is intentionally a post-job operation. Updating a still-running
            // job would race its in-memory coordinator counters and final status.
            if (job.Status is not (MetadataRefreshJobStatus.CompletedWithErrors or MetadataRefreshJobStatus.Failed or MetadataRefreshJobStatus.Canceled or MetadataRefreshJobStatus.Interrupted or MetadataRefreshJobStatus.Completed))
            {
                return false;
            }

            var item = job.Items.FirstOrDefault(entity => entity.ItemId == itemId);
            if (item is null || item.Status == MetadataRefreshItemStatus.Completed ||
                (item.Status is not (MetadataRefreshItemStatus.AwaitingConfirmation or MetadataRefreshItemStatus.Failed or MetadataRefreshItemStatus.Canceled or MetadataRefreshItemStatus.Skipped) &&
                 job.Status is not (MetadataRefreshJobStatus.Interrupted or MetadataRefreshJobStatus.Canceled)))
            {
                return false;
            }

            item.Status = MetadataRefreshItemStatus.Completed;
            item.CompletedAt = DateTimeOffset.UtcNow;
            item.ChangeSummaryJson = NormalizeOptional(changeSummaryJson);
            item.ErrorMessage = null;
            await SetMediaMetadataStatusesAsync([itemId], MediaMetadataStatus.Ready, cancellationToken);
            RecalculateJobCounters(job);
            if (job.Items.All(value => value.Status is MetadataRefreshItemStatus.Completed or MetadataRefreshItemStatus.Skipped))
            {
                job.Status = MetadataRefreshJobStatus.Completed;
                job.ErrorMessage = null;
            }
            else
            {
                job.ErrorMessage =
                    $"{job.FailedItems} item(s) failed and {job.AmbiguousItems} item(s) require confirmation.";
            }

            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }

    public async Task<MetadataRefreshJob> CompleteRefreshJobAsync(
        Guid jobId,
        MetadataRefreshJobStatus status,
        string? errorMessage = null,
        CancellationToken cancellationToken = default)
    {
        return await WriteRefreshJobAsync(async () =>
        {
            if (!TerminalJobStatuses.Contains(status))
            {
                throw new ArgumentException("A terminal refresh job status is required.", nameof(status));
            }

            var job = await LoadJobAsync(jobId, cancellationToken);
            if (!ActiveJobStatuses.Contains(job.Status))
            {
                throw new InvalidOperationException($"Refresh job '{jobId}' has already finished.");
            }

            job.Status = status;
            job.StartedAt ??= DateTimeOffset.UtcNow;
            job.CompletedAt = DateTimeOffset.UtcNow;
            job.ErrorMessage = NormalizeOptional(errorMessage);
            RecalculateJobCounters(job);
            await context.SaveChangesAsync(cancellationToken);
            return job;
        }, cancellationToken);
    }

    public async Task<MetadataRefreshJob> CancelRefreshJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        return await WriteRefreshJobAsync(async () =>
        {
            var job = await LoadJobAsync(jobId, cancellationToken);
            if (!ActiveJobStatuses.Contains(job.Status))
            {
                throw new InvalidOperationException($"Refresh job '{jobId}' has already finished.");
            }

            var now = DateTimeOffset.UtcNow;
            job.Status = MetadataRefreshJobStatus.Canceled;
            job.CancellationRequestedAt = now;
            job.CompletedAt = now;
            foreach (var item in job.Items.Where(entity => !TerminalItemStatuses.Contains(entity.Status)))
            {
                item.Status = MetadataRefreshItemStatus.Canceled;
                item.StartedAt ??= now;
                item.CompletedAt = now;
            }
            await SetMediaMetadataStatusesAsync(
                job.Items.Where(entity => entity.Status == MetadataRefreshItemStatus.Canceled)
                    .Select(entity => entity.ItemId),
                MediaMetadataStatus.NotStarted,
                cancellationToken);

            RecalculateJobCounters(job);
            await context.SaveChangesAsync(cancellationToken);
            return job;
        }, cancellationToken);
    }

    public async Task<int> InterruptActiveRefreshJobsAsync(CancellationToken cancellationToken = default)
    {
        return await WriteRefreshJobAsync(async () =>
        {
            var jobs = await context.MetadataRefreshJobs
                .Include(entity => entity.Items)
                .Where(entity => ActiveJobStatuses.Contains(entity.Status))
                .ToListAsync(cancellationToken);
            var now = DateTimeOffset.UtcNow;
            foreach (var job in jobs)
            {
                job.Status = MetadataRefreshJobStatus.Interrupted;
                job.CompletedAt = now;
                job.ErrorMessage ??= "The application stopped before this metadata refresh completed.";
                foreach (var item in job.Items.Where(entity => !TerminalItemStatuses.Contains(entity.Status)))
                {
                    item.Status = MetadataRefreshItemStatus.Canceled;
                    item.StartedAt ??= now;
                    item.CompletedAt = now;
                }

                await SetMediaMetadataStatusesAsync(
                    job.Items.Where(entity => entity.Status == MetadataRefreshItemStatus.Canceled)
                        .Select(entity => entity.ItemId),
                    MediaMetadataStatus.NotStarted,
                    cancellationToken);

                RecalculateJobCounters(job);
            }

            if (jobs.Count > 0)
            {
                await context.SaveChangesAsync(cancellationToken);
            }

            return jobs.Count;
        }, cancellationToken);
    }

    private static MetadataItemSnapshot ToSnapshot(MediaItem item, IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, string>> identities)
    {
        var file = item.Versions.OrderByDescending(version => version.IsDefault).ThenBy(version => version.Id)
            .SelectMany(version => version.Parts.OrderBy(part => part.SortOrder).ThenBy(part => part.Id))
            .Select(part => part.File).FirstOrDefault() ?? item.MetadataDocument?.File;
        return new MetadataItemSnapshot
        {
            ItemId = item.Id,
            ItemKind = item.Kind,
            Path = file?.Path,
            LibraryIds = item.LibraryMemberships.Select(link => link.LibraryId).Order().ToArray(),
            LibraryId = item.LibraryMemberships.Count == 1 ? item.LibraryMemberships.Single().LibraryId : null,
            RootId = file?.Discovery?.RootId,
            ParentId = (item.Membership == null ? (Guid?)null : item.Membership.ParentId),
            RootAncestorId = (item.Ancestry == null ? (Guid?)null : item.Ancestry.RootId),
            Name = item.Name,
            SortName = item.SortName,
            OriginalTitle = item.OriginalTitle,
            Overview = item.Overview,
            Tagline = item.Tagline,
            OfficialRating = item.OfficialRating,
            Artist = MediaCreditProjection.Artist(item),
            Album = (item as Audio)?.AlbumTitle,
            ExistingAlbumId = (item as Music)?.Membership?.ParentId,
            ProductionYear = item.ProductionYear,
            PremiereDate = GetPremiereDate(item),
            ReleaseDate = GetReleaseDate(item),
            IndexNumber = item is Music track ? track.TrackNumber : item.IndexNumber,
            ParentIndexNumber = item.ParentIndexNumber,
            EpisodeNumberText = (item as TvEpisode)?.EpisodeNumberText,
            EpisodeType = (item as TvEpisode)?.EpisodeType,
            AirsBeforeSeasonNumber = (item as TvEpisode)?.AirsBeforeSeasonNumber,
            AirsBeforeEpisodeNumber = (item as TvEpisode)?.AirsBeforeEpisodeNumber,
            AirsAfterSeasonNumber = (item as TvEpisode)?.AirsAfterSeasonNumber,
            AirsAfterEpisodeNumber = (item as TvEpisode)?.AirsAfterEpisodeNumber,
            DateLastSaved = item.DateLastSaved,
            Revision = item.Revision,
            DateLastRefreshed = item.DateLastRefreshed,
            Genres = item.Genres.Select(link => link.Genre.Name).Order().ToList(),
            Tags = item.Tags.Select(link => link.Tag.Name).Order().ToList(),
            People = item.RelatedPeople
                .OrderBy(link => link.GroupOrder).ThenBy(link => link.SortOrder)
                .ThenBy(link => link.Person.Name)
                .Select((link, index) => new MetadataPersonValue(
                    link.Person.Name,
                    link.Role,
                    index,
                    link.Person.SortName,
                    link.RoleName, link.PersonId, identities.GetValueOrDefault(link.PersonId), link.CreditedAs))
                .ToList(),
            Studios = item.Studios
                .OrderBy(link => link.SortOrder)
                .Select(link => new MetadataStudioValue(link.Studio.Name, StudioId: link.StudioId, Disambiguation: link.Studio.Disambiguation))
                .ToList(),
            Ratings = item.Ratings
                .OrderBy(link => link.Rating.Source)
                .Select(link => new MetadataRatingValue(link.Rating.Source, link.Value))
                .ToList(),
            ExternalIds = item.MetadataExternalIds
                .OrderBy(entity => entity.ProviderKey)
                .Select(entity => new MetadataExternalIdValue(
                    entity.ProviderKey,
                    entity.ExternalId,
                    entity.CanonicalUri,
                    entity.IsPrimary,
                    entity.DateVerified, entity.ResourceType))
                .ToList(),
            FieldLocks = item.MetadataFieldLocks
                .OrderBy(entity => entity.Field)
                .Select(entity => new MetadataFieldLockValue(entity.Field, entity.DateLocked))
                .ToList(),
            FieldSources = item.MetadataFieldSources
                .OrderBy(entity => entity.Field)
                .Select(entity => new MetadataFieldSourceValue(
                    entity.Field,
                    entity.SourceKind,
                    entity.ProviderKey,
                    entity.ExternalId,
                    entity.PayloadHash,
                    entity.DateApplied))
                .ToList(),
            Images = item.Artwork
                .OrderBy(entity => entity.ImageType)
                .ThenBy(entity => entity.ImageIndex)
                .Select(entity => new MetadataImageValue(
                    entity.Id,
                    entity.ImageType,
                    entity.ImageIndex,
                    entity.Asset.Path,
                    entity.SourceKind,
                    entity.ProviderKey,
                    entity.RemoteUrl,
                    entity.Asset.Width,
                    entity.Asset.Height,
                    entity.Language,
                    entity.Asset.ContentHash,
                    entity.IsUserSelected,
                    entity.ModifiedAt))
                .ToList()
        };
    }

    private static DateOnly? GetPremiereDate(MediaItem item) => item switch
    {
        Movie movie => movie.PremiereDate,
        TvEpisode episode when episode.PremiereDate is { } value => DateOnly.FromDateTime(value.UtcDateTime),
        _ => null
    };

    private static DateOnly? GetReleaseDate(MediaItem item) => item switch
    {
        Music music => music.ReleaseDate,
        MusicAlbum album when album.ReleaseDate is { } value => DateOnly.FromDateTime(value.UtcDateTime),
        AudioBook book => book.ReleaseDate,
        _ => null
    };

    private static void ApplyScalarFields(MediaItem item, MetadataItemUpdate update)
    {
        if (item is TvEpisode numberedEpisode)
        {
            if (update.EpisodeNumberText.IsSpecified) numberedEpisode.EpisodeNumberText = NormalizeOptional(update.EpisodeNumberText.Value);
            if (update.EpisodeType.IsSpecified) numberedEpisode.EpisodeType = NormalizeOptional(update.EpisodeType.Value);
            if (update.AirsBeforeSeasonNumber.IsSpecified) numberedEpisode.AirsBeforeSeasonNumber = update.AirsBeforeSeasonNumber.Value;
            if (update.AirsBeforeEpisodeNumber.IsSpecified) numberedEpisode.AirsBeforeEpisodeNumber = update.AirsBeforeEpisodeNumber.Value;
            if (update.AirsAfterSeasonNumber.IsSpecified) numberedEpisode.AirsAfterSeasonNumber = update.AirsAfterSeasonNumber.Value;
            if (update.AirsAfterEpisodeNumber.IsSpecified) numberedEpisode.AirsAfterEpisodeNumber = update.AirsAfterEpisodeNumber.Value;
        }
        else if (update.EpisodeNumberText.IsSpecified || update.EpisodeType.IsSpecified || update.AirsBeforeSeasonNumber.IsSpecified || update.AirsBeforeEpisodeNumber.IsSpecified || update.AirsAfterSeasonNumber.IsSpecified || update.AirsAfterEpisodeNumber.IsSpecified)
            throw new ArgumentException("Episode numbering fields require a television episode.", nameof(update));

        if (update.Name.IsSpecified)
        {
            item.Name = update.Name.Value!.Trim();
        }

        if (update.SortName.IsSpecified)
        {
            item.SortName = NormalizeOptional(update.SortName.Value);
        }

        if (update.OriginalTitle.IsSpecified)
        {
            item.OriginalTitle = NormalizeOptional(update.OriginalTitle.Value);
        }

        if (update.Overview.IsSpecified)
        {
            item.Overview = NormalizeOptional(update.Overview.Value);
        }

        if (update.Tagline.IsSpecified)
        {
            item.Tagline = NormalizeOptional(update.Tagline.Value);
        }

        if (update.OfficialRating.IsSpecified)
        {
            item.OfficialRating = NormalizeOptional(update.OfficialRating.Value);
        }

        if (update.Artist.IsSpecified || update.Album.IsSpecified)
        {
            if (item is Audio audio)
            {
                if (update.Album.IsSpecified) audio.AlbumTitle = NormalizeOptional(update.Album.Value);
            }
            else if (item is not MusicAlbum || update.Album.IsSpecified)
                throw new InvalidOperationException($"Item kind '{item.Kind}' does not have audio artist or album fields.");
        }

        if (update.ProductionYear.IsSpecified)
        {
            item.ProductionYear = update.ProductionYear.Value;
        }

        if (update.IndexNumber.IsSpecified)
        {
            item.IndexNumber = update.IndexNumber.Value;
            if (item is Music track) track.TrackNumber = update.IndexNumber.Value;
        }

        if (update.ParentIndexNumber.IsSpecified)
        {
            item.ParentIndexNumber = update.ParentIndexNumber.Value;
        }

        if (update.PremiereDate.IsSpecified)
        {
            switch (item)
            {
                case Movie movie:
                    movie.PremiereDate = update.PremiereDate.Value;
                    break;
                case TvEpisode episode:
                    episode.PremiereDate = ToDateTimeOffset(update.PremiereDate.Value);
                    break;
                default:
                    throw new InvalidOperationException($"Item kind '{item.Kind}' does not have a premiere date.");
            }
        }

        if (update.ReleaseDate.IsSpecified)
        {
            switch (item)
            {
                case Music music:
                    music.ReleaseDate = update.ReleaseDate.Value;
                    break;
                case MusicAlbum album:
                    album.ReleaseDate = ToDateTimeOffset(update.ReleaseDate.Value);
                    break;
                case AudioBook book:
                    book.ReleaseDate = update.ReleaseDate.Value;
                    break;
                default:
                    throw new InvalidOperationException($"Item kind '{item.Kind}' does not have a release date.");
            }
        }
    }

    private async Task ReplaceGenresAsync(
        MediaItem item,
        IReadOnlyList<string> values,
        CancellationToken cancellationToken)
    {
        var genres = await ClassificationResolver.ResolveAsync<Genre>(context, values, cancellationToken);
        var old = item.Genres.ToDictionary(x => x.GenreId);
        foreach (var genre in genres)
            if (!old.Remove(genre.Id)) item.Genres.Add(new ItemGenre { ItemId = item.Id, Genre = genre });
        context.ItemGenres.RemoveRange(old.Values);
        foreach (var link in old.Values) item.Genres.Remove(link);
    }

    private async Task ReplaceTagsAsync(MediaItem item, IReadOnlyList<string> values, CancellationToken cancellationToken)
    {
        var tags = await ClassificationResolver.ResolveAsync<Tag>(context, values, cancellationToken);
        var old = item.Tags.ToDictionary(x => x.TagId);
        foreach (var tag in tags)
            if (!old.Remove(tag.Id)) item.Tags.Add(new ItemTag { ItemId = item.Id, Tag = tag });
        context.ItemTags.RemoveRange(old.Values);
        foreach (var link in old.Values) item.Tags.Remove(link);
    }
    private async Task ReplaceStudiosAsync(MediaItem item, IReadOnlyList<MetadataStudioValue> values, CancellationToken token)
    {
        var studios = await new MetadataStudioResolver(context).ResolveAsync(values, token);
        var old = item.Studios.ToDictionary(x => x.StudioId);
        for (var index = 0; index < studios.Count; index++)
        {
            var studio = studios[index];
            if (!old.Remove(studio.Id, out var link))
            {
                link = new ItemStudio { ItemId = item.Id, StudioId = studio.Id, Studio = studio };
                item.Studios.Add(link); context.ItemStudios.Add(link);
            }
            link.SortOrder = index;
        }
        context.ItemStudios.RemoveRange(old.Values);
        foreach (var link in old.Values) item.Studios.Remove(link);
    }
    private async Task ReplaceRatingsAsync(
        MediaItem item,
        IReadOnlyList<MetadataRatingValue> values,
        CancellationToken cancellationToken)
    {
        var ratings = values
            .Where(value => !string.IsNullOrWhiteSpace(value.Source))
            .Select(value => value with { Source = value.Source.Trim() })
            .DistinctBy(value => value.Source, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // Resolve the dictionary once per update rather than once per rating source.
        // Source identity remains exact, matching the existing unique index.
        var sources = ratings.Select(value => value.Source).ToArray();
        var existing = sources.Length == 0 ? [] : await context.Ratings
            .Where(entity => sources.Contains(entity.Source)).ToListAsync(cancellationToken);
        var bySource = existing.Concat(context.Ratings.Local.Where(entity => context.Entry(entity).State != EntityState.Deleted))
            .DistinctBy(entity => entity.Id).ToDictionary(entity => entity.Source, StringComparer.Ordinal);
        var old = item.Ratings.ToDictionary(link => link.RatingId);
        foreach (var value in ratings)
        {
            if (!bySource.TryGetValue(value.Source, out var rating))
            {
                rating = new Rating { Source = value.Source };
                context.Ratings.Add(rating);
                bySource.Add(value.Source, rating);
            }

            if (old.Remove(rating.Id, out var link))
            {
                link.Value = value.Value;
            }
            else
            {
                item.Ratings.Add(new ItemRating
                {
                    ItemId = item.Id,
                    RatingId = rating.Id,
                    Rating = rating,
                    Value = value.Value
                });
            }
        }
        context.ItemRatings.RemoveRange(old.Values);
        foreach (var link in old.Values) item.Ratings.Remove(link);
    }

    private void ApplyExternalIdChanges(MediaItem item, MetadataItemUpdate update)
    {
        var removals = update.ExternalIdProviderKeysToRemove
            .Select(NormalizeProviderKey)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var existing in item.MetadataExternalIds.Where(entity => removals.Contains(entity.ProviderKey)).ToList())
        {
            item.MetadataExternalIds.Remove(existing);
        }

        foreach (var value in NormalizeExternalIds(update.ExternalIdsToUpsert))
        {
            var existing = item.MetadataExternalIds.FirstOrDefault(entity => entity.ProviderKey == value.ProviderKey);
            if (existing is null)
            {
                existing = ToEntity(item.Id, value);
                item.MetadataExternalIds.Add(existing);
                context.MediaMetadataExternalIds.Add(existing);
                continue;
            }

            existing.ResourceType = value.ResourceType ?? (existing.ExternalId == value.ExternalId ? existing.ResourceType : null);
            existing.ExternalId = value.ExternalId;
            existing.CanonicalUri = value.CanonicalUri;
            existing.IsPrimary = value.IsPrimary;
            existing.DateVerified = value.DateVerified ?? DateTimeOffset.UtcNow;
        }
    }

    private void ApplyFieldSourceChanges(MediaItem item, MetadataItemUpdate update)
    {
        var removals = update.FieldSourcesToRemove.ToHashSet();
        foreach (var existing in item.MetadataFieldSources.Where(entity => removals.Contains(entity.Field)).ToList())
        {
            item.MetadataFieldSources.Remove(existing);
        }

        foreach (var value in update.FieldSourcesToUpsert.DistinctBy(source => source.Field))
        {
            var existing = item.MetadataFieldSources.FirstOrDefault(entity => entity.Field == value.Field);
            if (existing is null)
            {
                existing = new MediaMetadataFieldSource
                {
                    ItemId = item.Id,
                    Field = value.Field
                };
                item.MetadataFieldSources.Add(existing);
                context.MediaMetadataFieldSources.Add(existing);
            }

            existing.SourceKind = value.SourceKind;
            existing.ProviderKey = NormalizeOptional(value.ProviderKey)?.ToLowerInvariant();
            existing.ExternalId = NormalizeOptional(value.ExternalId);
            existing.PayloadHash = NormalizeOptional(value.PayloadHash);
            existing.DateApplied = value.DateApplied ?? DateTimeOffset.UtcNow;
        }
    }

    private void ApplyFieldLockChanges(MediaItem item, MetadataItemUpdate update)
    {
        var unlock = update.FieldsToUnlock.ToHashSet();
        foreach (var existing in item.MetadataFieldLocks.Where(entity => unlock.Contains(entity.Field)).ToList())
        {
            item.MetadataFieldLocks.Remove(existing);
        }

        var existingFields = item.MetadataFieldLocks.Select(entity => entity.Field).ToHashSet();
        var now = DateTimeOffset.UtcNow;
        foreach (var field in update.FieldsToLock.Distinct().Where(field => !existingFields.Contains(field)))
        {
            var fieldLock = new MediaMetadataFieldLock
            {
                ItemId = item.Id,
                Field = field,
                DateLocked = now
            };
            item.MetadataFieldLocks.Add(fieldLock);
            context.MediaMetadataFieldLocks.Add(fieldLock);
        }
    }

    private async Task ApplyImageChangesAsync(
        MediaItem item,
        MetadataItemUpdate update,
        IReadOnlyDictionary<MetadataImageSlot, PreparedArtworkAsset> preparedImages,
        CancellationToken cancellationToken)
    {
        var removalSlots = update.ImageSlotsToRemove.ToHashSet();
        foreach (var existing in item.Artwork
                     .Where(entity => removalSlots.Contains(new MetadataImageSlot(entity.ImageType, entity.ImageIndex)))
                     .ToList())
        {
            item.Artwork.Remove(existing);
        }

        foreach (var value in update.ImagesToUpsert.DistinctBy(image => (image.ImageType, image.ImageIndex)))
        {
            var asset = await new ArtworkAssetStore(context).ResolveAsync(
                preparedImages[new(value.ImageType, value.ImageIndex)], cancellationToken);
            var existing = item.Artwork.FirstOrDefault(entity =>
                entity.ImageType == value.ImageType && entity.ImageIndex == value.ImageIndex);
            if (existing is null)
            {
                existing = new MediaArtwork
                {
                    ItemId = item.Id,
                    ImageType = value.ImageType,
                    ImageIndex = value.ImageIndex
                };
                item.Artwork.Add(existing);
                context.MediaArtwork.Add(existing);
            }

            existing.Asset = asset;
            existing.AssetId = asset.Id;
            existing.SourceKind = value.SourceKind;
            existing.ProviderKey = NormalizeOptional(value.ProviderKey)?.ToLowerInvariant();
            existing.RemoteUrl = NormalizeOptional(value.RemoteUrl);
            existing.Language = NormalizeOptional(value.Language);
            existing.IsUserSelected = value.IsUserSelected;
        }
    }

    private async Task<MetadataRefreshJob> LoadJobAsync(Guid jobId, CancellationToken cancellationToken)
    {
        return await context.MetadataRefreshJobs
            .Include(entity => entity.Items)
            .FirstOrDefaultAsync(entity => entity.Id == jobId, cancellationToken)
            ?? throw new InvalidOperationException($"Metadata refresh job '{jobId}' does not exist.");
    }

    private async Task SetMediaMetadataStatusesAsync(
        IEnumerable<Guid> itemIds,
        MediaMetadataStatus status,
        CancellationToken cancellationToken)
    {
        var ids = itemIds.Distinct().ToArray();
        if (ids.Length == 0) return;
        await context.MediaItems.Where(item => ids.Contains(item.Id))
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.MetadataStatus, status), cancellationToken);
        foreach (var entry in context.ChangeTracker.Entries<MediaItem>().Where(entry => ids.Contains(entry.Entity.Id)).ToArray())
            entry.State = EntityState.Detached;
    }

    private static void RecalculateJobCounters(MetadataRefreshJob job)
    {
        job.TotalItems = job.Items.Count;
        job.CompletedItems = job.Items.Count(entity =>
            entity.Status is MetadataRefreshItemStatus.Completed or MetadataRefreshItemStatus.Skipped);
        job.FailedItems = job.Items.Count(entity => entity.Status == MetadataRefreshItemStatus.Failed);
        job.AmbiguousItems = job.Items.Count(entity => entity.Status == MetadataRefreshItemStatus.AwaitingConfirmation);
    }

    private static HashSet<MetadataField> GetRequestedFields(MetadataItemUpdate update)
    {
        var result = new HashSet<MetadataField>();
        AddIfSpecified(result, MetadataField.Name, update.Name.IsSpecified);
        AddIfSpecified(result, MetadataField.SortName, update.SortName.IsSpecified);
        AddIfSpecified(result, MetadataField.OriginalTitle, update.OriginalTitle.IsSpecified);
        AddIfSpecified(result, MetadataField.Overview, update.Overview.IsSpecified);
        AddIfSpecified(result, MetadataField.Tagline, update.Tagline.IsSpecified);
        AddIfSpecified(result, MetadataField.OfficialRating, update.OfficialRating.IsSpecified);
        AddIfSpecified(result, MetadataField.Artist, update.Artist.IsSpecified);
        AddIfSpecified(result, MetadataField.Album, update.Album.IsSpecified || update.NewAlbumDraftId is not null);
        AddIfSpecified(result, MetadataField.ProductionYear, update.ProductionYear.IsSpecified);
        AddIfSpecified(result, MetadataField.PremiereDate, update.PremiereDate.IsSpecified);
        AddIfSpecified(result, MetadataField.ReleaseDate, update.ReleaseDate.IsSpecified);
        AddIfSpecified(result, MetadataField.IndexNumber, update.IndexNumber.IsSpecified);
        AddIfSpecified(result, MetadataField.ParentIndexNumber, update.ParentIndexNumber.IsSpecified);
        AddIfSpecified(result, MetadataField.EpisodeNumberText, update.EpisodeNumberText.IsSpecified);
        AddIfSpecified(result, MetadataField.EpisodeType, update.EpisodeType.IsSpecified);
        AddIfSpecified(result, MetadataField.AirsBeforeSeasonNumber, update.AirsBeforeSeasonNumber.IsSpecified);
        AddIfSpecified(result, MetadataField.AirsBeforeEpisodeNumber, update.AirsBeforeEpisodeNumber.IsSpecified);
        AddIfSpecified(result, MetadataField.AirsAfterSeasonNumber, update.AirsAfterSeasonNumber.IsSpecified);
        AddIfSpecified(result, MetadataField.AirsAfterEpisodeNumber, update.AirsAfterEpisodeNumber.IsSpecified);
        AddIfSpecified(result, MetadataField.Genres, update.Genres.IsSpecified);
        AddIfSpecified(result, MetadataField.Tags, update.Tags.IsSpecified);
        AddIfSpecified(result, MetadataField.People, update.People.IsSpecified);
        AddIfSpecified(result, MetadataField.Studios, update.Studios.IsSpecified);
        AddIfSpecified(result, MetadataField.Ratings, update.Ratings.IsSpecified);
        AddIfSpecified(result, MetadataField.Images,
            update.ImagesToUpsert.Count > 0 || update.ImageSlotsToRemove.Count > 0);
        AddIfSpecified(result, MetadataField.ExternalIds,
            update.ExternalIdsToUpsert.Count > 0 || update.ExternalIdProviderKeysToRemove.Count > 0);
        return result;
    }

    private static void AddIfSpecified(HashSet<MetadataField> fields, MetadataField field, bool specified)
    {
        if (specified)
        {
            fields.Add(field);
        }
    }

    private static void ValidateUpdate(MetadataItemUpdate update)
    {
        if (update.ItemId == Guid.Empty)
        {
            throw new ArgumentException("A media item ID is required.", nameof(update));
        }

        if (update.Name.IsSpecified && string.IsNullOrWhiteSpace(update.Name.Value))
        {
            throw new ArgumentException("A media item name cannot be empty.", nameof(update));
        }

        if (update.ProductionYear is { IsSpecified: true, Value: < 0 })
        {
            throw new ArgumentOutOfRangeException(nameof(update), "Production year cannot be negative.");
        }

        if (update.IndexNumber is { IsSpecified: true, Value: < 0 } ||
            update.ParentIndexNumber is { IsSpecified: true, Value: < 0 })
        {
            throw new ArgumentOutOfRangeException(nameof(update), "Index numbers cannot be negative.");
        }

        if (update.ImagesToUpsert.Any(image =>
                image.ImageIndex < 0 || image.Width < 0 || image.Height < 0) ||
            update.ImageSlotsToRemove.Any(image => image.ImageIndex < 0))
        {
            throw new ArgumentOutOfRangeException(nameof(update), "Image indexes and dimensions cannot be negative.");
        }
    }

    private static IReadOnlyList<MetadataExternalIdValue> NormalizeExternalIds(
        IReadOnlyList<MetadataExternalIdValue> values)
    {
        return values
            .Select(value => value with
            {
                ProviderKey = NormalizeProviderKey(value.ProviderKey),
                ExternalId = NormalizeRequired(value.ExternalId, nameof(value.ExternalId), 512),
                ResourceType = value.ResourceType is null ? null : NormalizeRequired(value.ResourceType, nameof(value.ResourceType), 128).ToLowerInvariant(),
                CanonicalUri = NormalizeOptional(value.CanonicalUri)
            })
            .GroupBy(value => value.ProviderKey, StringComparer.Ordinal)
            .Select(group =>
            {
                if (group.Where(value => value.ResourceType is not null).Select(value => value.ResourceType).Distinct(StringComparer.Ordinal).Count() > 1)
                    throw new ArgumentException("Choose one resource identity per provider for this media item.", nameof(values));
                var last = group.Last();
                return last.ResourceType is null
                    ? last with { ResourceType = group.FirstOrDefault(value => value.ExternalId == last.ExternalId && value.ResourceType is not null)?.ResourceType }
                    : last;
            })
            .ToList();
    }

    private static MediaMetadataExternalId ToEntity(Guid itemId, MetadataExternalIdValue value)
    {
        return new MediaMetadataExternalId
        {
            ItemId = itemId,
            ProviderKey = value.ProviderKey,
            ExternalId = value.ExternalId,
            ResourceType = value.ResourceType,
            CanonicalUri = value.CanonicalUri,
            IsPrimary = value.IsPrimary,
            DateVerified = value.DateVerified ?? DateTimeOffset.UtcNow
        };
    }

    private static IReadOnlyList<string> NormalizeNames(IReadOnlyList<string> values)
    {
        return values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string NormalizeProviderKey(string value)
    {
        return NormalizeRequired(value, nameof(value), 128).ToLowerInvariant();
    }

    private static string NormalizeRequired(string value, string parameterName, int maximumLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        var normalized = value.Trim();
        if (normalized.Length > maximumLength)
        {
            throw new ArgumentException($"Value cannot exceed {maximumLength} characters.", parameterName);
        }

        return normalized;
    }

    private static string? NormalizeOptional(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private async Task<HashSet<Guid>> FindDirectChildrenAsync(
        HashSet<Guid> parentIds,
        CancellationToken cancellationToken)
    {
        var result = (await context.MediaItems
            .Where(entity =>
                (entity.Membership != null && parentIds.Contains(entity.Membership!.ParentId)) ||
                (entity.Ancestry != null && entity.Ancestry.RootId.HasValue && parentIds.Contains(entity.Ancestry.RootId.Value)))
            .Select(entity => entity.Id)
            .ToListAsync(cancellationToken)).ToHashSet();
        result.UnionWith(await context.MusicTracks
            .Where(entity => entity.Membership != null && parentIds.Contains(entity.Membership!.ParentId))
            .Select(entity => entity.Id)
            .ToListAsync(cancellationToken));
        result.UnionWith(await context.AudioBooks
            .Where(entity => entity.Membership != null && parentIds.Contains(entity.Membership!.ParentId))
            .Select(entity => entity.Id)
            .ToListAsync(cancellationToken));
        result.UnionWith(await context.RadioEpisodes
            .Where(entity => entity.Membership != null && parentIds.Contains(entity.Membership!.ParentId))
            .Select(entity => entity.Id)
            .ToListAsync(cancellationToken));
        result.UnionWith(await context.Movies
            .Where(entity => entity.Membership != null && parentIds.Contains(entity.Membership!.ParentId))
            .Select(entity => entity.Id)
            .ToListAsync(cancellationToken));
        result.UnionWith(await context.TvSeasons
            .Where(entity => entity.Membership != null && parentIds.Contains(entity.Membership!.ParentId))
            .Select(entity => entity.Id)
            .ToListAsync(cancellationToken));
        result.UnionWith(await context.TvEpisodes
            .Where(entity =>
                (entity.Ancestry != null && entity.Ancestry.RootId.HasValue && parentIds.Contains(entity.Ancestry.RootId.Value)) ||
                (entity.Membership != null && parentIds.Contains(entity.Membership!.ParentId)))
            .Select(entity => entity.Id)
            .ToListAsync(cancellationToken));
        return result;
    }

    private static DateTimeOffset? ToDateTimeOffset(DateOnly? value)
    {
        return value is null
            ? null
            : new DateTimeOffset(value.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
    }
}



