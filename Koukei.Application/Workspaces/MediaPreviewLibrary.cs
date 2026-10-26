using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Data;
using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Koukei.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Workspaces;

/// <summary>What happened when preview items were added to the library.</summary>
public sealed record MediaPreviewCommitResult(
    IReadOnlyList<Guid> AddedItemIds,
    IReadOnlyList<Guid> NewItemIds,
    IReadOnlyList<Guid> FailedPreviewIds,
    IReadOnlyList<string> Warnings,
    bool Canceled = false);

/// <summary>
/// A temporary library with the real schema. The add window writes analysed media here, media management
/// edits it exactly like the real library, and <see cref="CommitAsync"/> moves the result into the library.
/// Nothing in the real library changes until then; discarding deletes the directory.
/// </summary>
/// <remarks>
/// Real collections and albums an item was grouped into are created here with the same ID, so the commit
/// can tell an existing collection from a new one by ID alone. Each file keeps the request the add window
/// built for it, which carries what the preview cannot hold: playlist and related-video targets.
/// </remarks>
public sealed class MediaPreviewLibrary : IImportWorkspace
{
    private const string StateFileName = "preview.json";
    private static readonly JsonSerializerOptions StateOptions = new() { WriteIndented = false };

    private readonly IServiceProvider _library;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PreviewState _state = new();
    private bool _disposed;

    private MediaPreviewLibrary(string directory, ServiceProvider services, IServiceProvider library)
    {
        Directory = directory;
        Services = services;
        _library = library;
    }

    public string Directory { get; }
    public LibraryContext Context => Services.GetRequiredService<LibraryContext>();

    /// <summary>The preview's own services; use them wherever the real library would be used.</summary>
    public ServiceProvider Services { get; }

    /// <summary>Raised on the calling thread after items are added, committed, or removed.</summary>
    public event EventHandler? Changed;

    public int Count => _state.Items.Count;

    /// <summary>The preview items that will be added, in the order they were written.</summary>
    public IReadOnlyList<Guid> ItemIds => _state.Items.ToArray();

    /// <summary>Whether a collection grouped in the preview is one that already exists in the library.</summary>
    public bool IsExistingCollection(Guid collectionId) => _state.ExistingCollections.Contains(collectionId);

    public bool HasItems => _state.Items.Count > 0;

    /// <summary>Files that add to media already in the library; they are written as they are on commit.</summary>
    public int PendingVersionCount => _state.Direct.Count;
    public IReadOnlyList<MediaImportCommitRequest> PendingOperations => _state.Direct.ToArray();

    /// <summary>The directory a preview for this add-window context lives in, so a reopened draft finds it.</summary>
    public static string GetDirectory(string root, object context) => Path.Combine(root,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(context))))[..32]);

    public static bool Exists(string directory) => File.Exists(Path.Combine(directory, StateFileName));

    /// <param name="createServices">Builds the complete service set over a database in the given directory.</param>
    public static async Task<MediaPreviewLibrary> OpenAsync(string directory, IServiceProvider library,
        Func<string, ServiceProvider> createServices, CancellationToken cancellationToken = default)
    {
        System.IO.Directory.CreateDirectory(directory);
        var services = createServices(directory);
        var preview = new MediaPreviewLibrary(directory, services, library);
        try
        {
            using (var scope = services.CreateScope())
                await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(cancellationToken);
            var statePath = Path.Combine(directory, StateFileName);
            if (File.Exists(statePath))
            {
                await using var stream = File.OpenRead(statePath);
                preview._state = await JsonSerializer.DeserializeAsync<PreviewState>(stream, StateOptions, cancellationToken) ?? new();
            }
            else await preview.SaveStateAsync(cancellationToken);
            foreach (var request in preview._state.Requests.Values) {
                if (request.ExistingMediaItemId is { } id) {
                    if (!preview._state.EntityFiles.TryGetValue(id, out var paths)) preview._state.EntityFiles[id] = paths = [];
                    paths.Add(request.File.Path);
                }
            }
            await preview.RecoverReceiptsAsync(cancellationToken);
            return preview;
        }
        catch
        {
            await services.DisposeAsync();
            throw;
        }
    }

    private async Task RecoverReceiptsAsync(CancellationToken token)
    {
        using var scope = _library.CreateScope();
        var prefix = Key(Directory) + ":";
        var receipts = await scope.ServiceProvider.GetRequiredService<KoukeiDbContext>().ImportCommitReceipts
            .AsNoTracking().Where(r => r.OperationId.StartsWith(prefix) && !r.OperationId.StartsWith(prefix + "collection:") && !r.Undone).ToArrayAsync(token);
        foreach (var receipt in receipts)
        {
            var requests = JsonSerializer.Deserialize<List<MediaImportCommitRequest>>(receipt.RequestsJson) ?? [];
            _state.Added[receipt.ItemId] = requests;
            foreach (var request in requests) {
                _state.Requests.Remove(Key(request.File.Path));
                _state.Direct.RemoveAll(r => Key(r.File.Path) == Key(request.File.Path));
            }
            if (Guid.TryParseExact(receipt.OperationId[prefix.Length..], "N", out var previewId) && _state.Items.Contains(previewId))
                await RemoveFromPreviewAsync(previewId, token);
        }
        await SyncCoreAsync(token);
        await SaveStateAsync(token);
    }

    public IReadOnlyList<Guid> AddedItemIds => _state.Added.Keys.ToArray();

    /// <summary>Items added as an episode or track that are still waiting, ungrouped, for their series or album.</summary>
    public MediaLibraryCategory? IntendedCategory(Guid itemId) => _state.Incomplete.TryGetValue(itemId, out var category) ? category : null;
    public IReadOnlyCollection<Guid> IncompleteItemIds => _state.Incomplete.Keys.ToArray();

    /// <summary>
    /// Re-reads which preview items own the analysed files. Merging, splitting or deleting in media management
    /// changes that; the commit and the banner's count follow the files rather than the items first written.
    /// </summary>
    public async Task SyncItemsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await SyncCoreAsync(cancellationToken);
            await SaveStateAsync(cancellationToken);
        }
        finally { _gate.Release(); }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task SyncCoreAsync(CancellationToken cancellationToken)
    {
        var owners = new List<Guid>();
        if (_state.Requests.Count > 0)
        {
            using var scope = Services.CreateScope();
            var found = await scope.ServiceProvider.GetRequiredService<IMediaFileBus>()
                .GetPlaybackItemsByPathsAsync(_state.Requests.Values.Select(request => request.File.Path).ToArray(), cancellationToken);
            owners = found.Select(item => item.MediaItemId).Where(id => id != Guid.Empty).Distinct().ToList();
        }
        // Keep the order items were written in; items split off in the preview follow.
        _state.Items = _state.Items.Where(owners.Contains).Concat(owners.Where(id => !_state.Items.Contains(id))).ToList();
        foreach (var gone in _state.Incomplete.Keys.Where(id => !owners.Contains(id)).ToArray()) _state.Incomplete.Remove(gone);
    }

    /// <summary>Why an item still needs information before it can be added, or null.</summary>
    public string? MissingInformation(Guid itemId, MediaLibraryCategory currentCategory, Func<string, string, string> text) =>
        _state.Incomplete.TryGetValue(itemId, out var intended) &&
        currentCategory is MediaLibraryCategory.OtherVideo or MediaLibraryCategory.OtherAudio
            ? intended == MediaLibraryCategory.TvEpisode
                ? text("Preview_NeedsSeries", "Choose the series, season, and episode number, or keep it as another video.")
                : text("Preview_NeedsAlbum", "Choose an album, or keep it as other audio.")
            : null;

    /// <summary>
    /// Rewrites a request the add window built for the real library so it can be written here. Returns null for
    /// files that only add to media already in the library; those are kept and written as they are on commit.
    /// </summary>
    public Task<MediaImportCommitRequest?> PrepareAsync(MediaImportCommitRequest request, CancellationToken cancellationToken) =>
        PrepareCoreAsync(request, cancellationToken, recordDirect: true);

    private async Task<MediaImportCommitRequest?> PrepareCoreAsync(MediaImportCommitRequest request, CancellationToken cancellationToken, bool recordDirect = false, IServiceProvider? formalServices = null)
    {
        // Re-resolve ownership after management merged or split a progressively written work.
        // The original preview entity mapping survives checkpoints, while current file owners are authoritative.
        if (request.DuplicateResolution == MediaImportDuplicateResolution.AttachAsVersion && request.ExistingMediaItemId is { } mappedId && _state.EntityFiles.TryGetValue(mappedId, out var paths)) {
            using var scope = Services.CreateScope();
            var owners = await scope.ServiceProvider.GetRequiredService<IMediaFileBus>().GetPlaybackItemsByPathsAsync(paths.ToArray(), cancellationToken);
            var versionOwner = request.VersionDraftId is { } versionId
                ? owners.Where(o => o.VersionId == versionId).Select(o => o.MediaItemId).Distinct().ToArray() : [];
            var candidates = versionOwner.Length > 0 ? versionOwner : owners.Select(o => o.MediaItemId).Distinct().ToArray();
            if (candidates.Length != 1) throw new InvalidOperationException("The preview work was split or removed; choose its target before adding further files.");
            var current = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(candidates[0], cancellationToken);
            request = request with { ExistingMediaItemId = candidates[0], Category = current?.Category ?? request.Category };
        }
        if (request.DuplicateResolution == MediaImportDuplicateResolution.UseExisting && recordDirect) {
            await _gate.WaitAsync(cancellationToken);
            try { if (!_state.Direct.Any(r => Key(r.File.Path) == Key(request.File.Path))) _state.Direct.Add(request); await SaveStateAsync(cancellationToken); }
            finally { _gate.Release(); }
            Changed?.Invoke(this, EventArgs.Empty);
            return null;
        }
        if (request.DuplicateResolution == MediaImportDuplicateResolution.AttachAsVersion &&
            request.ExistingMediaItemId is { } target && !_state.Items.Contains(target) && recordDirect)
        {
            await _gate.WaitAsync(cancellationToken);
            try { _state.Direct.Add(request); await SaveStateAsync(cancellationToken); }
            finally { _gate.Release(); }
            return null;
        }

        var prepared = request with
        {
            ExpectedTargets = null, LibraryId = null, ExpectedLibraryRevision = null, ExpectedItemRevision = null,
            PlaylistId = null, ExpectedPlaylistRevision = null,
            RelatedOwnerItemId = null, ExpectedRelatedOwnerRevision = null, RelatedVideoKind = null,
            ExistingSeasonId = null
        };
        if (request.ExistingCollectionId is { } collectionId)
        {
            // Mirror the real collection under its own ID; the commit then finds it again by ID.
            var collection = await ReadRealCollectionAsync(collectionId, cancellationToken, formalServices);
            if (collection is not null) _state.ExistingCollections.Add(collection.Id);
            prepared = collection is null
                ? prepared with { ExistingCollectionId = null }
                : prepared with { ExistingCollectionId = null, NewCollectionDraftId = collection.Id, CollectionName = collection.Name };
        }
        if (request.ExistingAlbumId is { } albumId)
        {
            var album = await ReadRealCollectionAsync(albumId, cancellationToken, formalServices);
            if (album is not null) _state.ExistingCollections.Add(album.Id);
            prepared = album is null
                ? prepared with { ExistingAlbumId = null }
                : prepared with
                {
                    ExistingAlbumId = null, NewAlbumDraftId = album.Id, NewAlbumName = album.Name,
                    NewAlbumArtist = prepared.NewAlbumArtist ?? album.Artists.FirstOrDefault(), NewAlbumYear = prepared.NewAlbumYear ?? album.ProductionYear
                };
        }

        // An episode without its series, or a track without its album, waits ungrouped until it is completed here.
        if (prepared.Category == MediaLibraryCategory.TvEpisode &&
            ((prepared.NewCollectionDraftId is null || string.IsNullOrWhiteSpace(prepared.CollectionName)) || prepared.ParentIndexNumber is null or < 0 || prepared.IndexNumber is null or < 1))
            prepared = prepared with
            {
                Category = MediaLibraryCategory.OtherVideo, NewCollectionDraftId = null, CollectionName = null, SeasonName = null,
                IndexNumber = null, ParentIndexNumber = null
            };
        else if (prepared.Category == MediaLibraryCategory.Music && (prepared.NewAlbumDraftId is null || string.IsNullOrWhiteSpace(prepared.NewAlbumName)))
            prepared = prepared with { Category = MediaLibraryCategory.OtherAudio, NewAlbumDraftId = null, NewAlbumName = null };
        return prepared;
    }

    /// <summary>Records a file written here, keyed by its path, with the request originally built for it.</summary>
    public async Task RecordAsync(MediaImportCommitRequest original, MediaImportCommitResult result, CancellationToken cancellationToken = default)
    {
        if (result.MediaItemId is not { } itemId || result.Status is not (MediaImportCommitStatus.Imported or MediaImportCommitStatus.Existing)) return;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_state.Items.Contains(itemId)) _state.Items.Add(itemId);
            _state.Requests[Key(original.File.Path)] = original;
            if (!_state.EntityFiles.TryGetValue(itemId, out var mappedPaths)) _state.EntityFiles[itemId] = mappedPaths = [];
            mappedPaths.Add(original.File.Path);
            if (original.ExistingMediaItemId is { } originalId && _state.EntityFiles.TryGetValue(originalId, out var originalPaths)) originalPaths.Add(original.File.Path);
            if (original.Category is MediaLibraryCategory.TvEpisode or MediaLibraryCategory.Music &&
                original.DuplicateResolution == MediaImportDuplicateResolution.CreateNew &&
                await ReadCategoryAsync(itemId, cancellationToken) is MediaLibraryCategory.OtherVideo or MediaLibraryCategory.OtherAudio)
                _state.Incomplete[itemId] = original.Category;
            await SaveStateAsync(cancellationToken);
        }
        finally { _gate.Release(); }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Adds preview items to the library: each is created from its original request with the preview's
    /// category, title, numbers and grouping, then receives the preview's metadata, images and attachments,
    /// and is removed from the preview. Failed items stay here. Null commits everything.
    /// </summary>
    public async Task<MediaPreviewCommitResult> CommitAsync(IReadOnlyCollection<Guid>? itemIds, IProgress<int>? progress, CancellationToken cancellationToken,
        bool? addPendingVersions = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken);
        var added = new List<Guid>();
        var created = new List<Guid>();
        var failed = new List<Guid>();
        var warnings = new List<string>();
        var canceled = false;
        try
        {
            await SyncCoreAsync(CancellationToken.None);
            var targets = itemIds is null ? _state.Items.ToArray() : _state.Items.Where(itemIds.Contains).ToArray();
            var collections = new HashSet<Guid>();
            var done = 0;
            foreach (var previewId in targets)
            {
                // Stopping takes effect between items, so an item is never left half added.
                if (cancellationToken.IsCancellationRequested) { canceled = true; break; }
                try
                {
                    if (await CommitItemAsync(previewId, collections, warnings, CancellationToken.None) is { } result)
                    {
                        added.Add(result.ItemId);
                        if (result.IsNew) created.Add(result.ItemId);
                        await RemoveFromPreviewAsync(previewId, CancellationToken.None);
                    }
                    else failed.Add(previewId);
                }
                catch (Exception error)
                {
                    failed.Add(previewId);
                    warnings.Add(error.Message);
                }
                progress?.Report(++done);
            }



            if (!canceled && (addPendingVersions ?? itemIds is null || _state.Items.Count == 0))
            {
                // Files that add versions to media already in the library need nothing from the preview; they go
                // with "add all", or with the last items added.
                foreach (var request in _state.Direct.ToArray())
                {
                    if (cancellationToken.IsCancellationRequested) { canceled = true; break; }
                    try {
                        var id = await CommitDirectAsync(request, CancellationToken.None);
                        _state.Direct.Remove(request);
                        if (!added.Contains(id)) added.Add(id);
                    }
                    catch (Exception error) { warnings.Add(error.Message); }

                }
            }
        }
        finally
        {
            try { await SaveStateAsync(CancellationToken.None); }
            finally { _gate.Release(); }
        }
        _library.GetService<MediaContentChangeNotifier>()?.Publish();
        Changed?.Invoke(this, EventArgs.Empty);
        return new(added, created, failed, warnings, canceled);
    }

    private async Task<Guid> CommitDirectAsync(MediaImportCommitRequest request, CancellationToken token)
    {
        using var scope = _library.CreateScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<KoukeiDbContext>();
        var operationId = Key(Directory) + ":direct:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request))));
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var receipt = await db.ImportCommitReceipts.SingleOrDefaultAsync(r => r.OperationId == operationId, token);
        if (receipt is { Undone: false }) { await transaction.CommitAsync(token); return receipt.ItemId; }
        var result = await CreateAsync(services, request, token, sharedScope: true);
        if (result.Status is not (MediaImportCommitStatus.Imported or MediaImportCommitStatus.Existing) || result.MediaItemId is not { } id)
            throw new InvalidOperationException(result.ErrorMessage ?? result.ErrorCode ?? "Import failed.");
        if (receipt is not null) db.ImportCommitReceipts.Remove(receipt);
        var revision = await db.MediaItems.Where(i => i.Id == id).Select(i => i.Revision).SingleAsync(token);
        db.ImportCommitReceipts.Add(new() { OperationId = operationId, ItemId = id, ItemRevision = revision,
            Created = false, RequestsJson = JsonSerializer.Serialize(new[] { request }) });
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return id;
    }

    private async Task<(Guid ItemId, bool IsNew)?> CommitItemAsync(Guid previewId, HashSet<Guid> collections, List<string> warnings, CancellationToken cancellationToken)
    {
        using var previewScope = Services.CreateScope();
        var previewBus = previewScope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var detail = await previewBus.GetDetailAsync(previewId, cancellationToken);
        if (detail is null)
        {
            // Removed in the preview (deleted, or merged into another item): nothing to add.
            _state.Items.Remove(previewId);
            _state.Incomplete.Remove(previewId);
            return null;
        }

        var playable = detail.Files
            .Where(file => file.OwnerFileId is null && file.Role == MediaFileRole.Playable && _state.Requests.ContainsKey(Key(file.Path)))
            .ToArray();
        if (playable.Length == 0) return null;

        using var formalScope = _library.CreateScope();
        var formal = formalScope.ServiceProvider;
        var db = formal.GetRequiredService<KoukeiDbContext>();
        var operationId = Key(Directory) + ":" + previewId.ToString("N");
        var receipt = await db.ImportCommitReceipts.AsNoTracking().SingleOrDefaultAsync(r => r.OperationId == operationId, cancellationToken);
        if (receipt is { Undone: false }) {
            _state.Added[receipt.ItemId] = JsonSerializer.Deserialize<List<MediaImportCommitRequest>>(receipt.RequestsJson) ?? [];
            foreach (var file in playable) _state.Requests.Remove(Key(file.Path));
            return (receipt.ItemId, receipt.Created);
        }
        var grouping = await ReadGroupingAsync(previewScope.ServiceProvider, detail, cancellationToken);
        // The editor carries each kind's own numbers (a track's number, an episode's season and number).
        var numbers = await previewScope.ServiceProvider.GetRequiredService<IMetadataScraperBus>().GetItemEditorAsync(previewId, cancellationToken);
        var sourceDb = previewScope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        using var transfer = await PreviewAggregateTransfer.PrepareAsync(sourceDb, previewId, formal, cancellationToken);
        var parent = detail.CollectionId is { } parentId ? await previewScope.ServiceProvider.GetRequiredService<IMediaCollectionBus>().GetAsync(parentId, cancellationToken) : null;
        if (parent is { Kind: MediaCollectionKind.TvSeason, ParentCollectionId: { } rootId })
            parent = await previewScope.ServiceProvider.GetRequiredService<IMediaCollectionBus>().GetAsync(rootId, cancellationToken);
        var parentUnmodified = parent is not null && await db.ImportCommitReceipts.AnyAsync(r => r.OperationId == Key(Directory) + ":collection:" + parent.Id.ToString("N") && r.Created && !r.Undone && db.MediaItems.Any(i => i.Id == parent.Id && i.Revision == r.ItemRevision), cancellationToken);
        var newParent = parent is not null && await formal.GetRequiredService<IMediaCollectionBus>().GetAsync(parent.Id, cancellationToken) is null;
        using var parentTransfer = newParent ? await PreviewAggregateTransfer.PrepareAsync(sourceDb, parent!.Id, formal, cancellationToken) : null;
        var season = detail.SeasonId is { } seasonId ? await previewScope.ServiceProvider.GetRequiredService<IMediaCollectionBus>().GetAsync(seasonId, cancellationToken) : null;
        var newSeason = season is not null && parent is not null && !await db.MediaItems.OfType<Koukei.Data.Entities.Video.TV.TvSeason>()
            .AnyAsync(i => i.Membership != null && i.Membership.ParentId == parent.Id && i.IndexNumber == season.IndexNumber, cancellationToken);
        using var seasonTransfer = newSeason ? await PreviewAggregateTransfer.PrepareAsync(sourceDb, season!.Id, formal, cancellationToken) : null;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        Guid? itemId = null;
        var isNew = false;
        foreach (var file in playable)
        {
            var original = _state.Requests[Key(file.Path)];
            var first = itemId is null;
            var request = grouping(original) with
            {
                IsPrimaryCategoryFromMetadata = detail.PrimaryCategory is not null && !detail.IsPrimaryCategoryUserSelected,
                PrimaryCategory = detail.PrimaryCategory, ContentForm = detail.ContentForm,
                Category = detail.Category,
                Title = detail.Name,
                ProductionYear = detail.ProductionYear,
                IndexNumber = numbers?.IndexNumber ?? detail.IndexNumber ?? original.IndexNumber,
                ParentIndexNumber = numbers?.ParentIndexNumber ?? detail.ParentIndexNumber ?? original.ParentIndexNumber,
                DuplicateResolution = first ? MediaImportDuplicateResolution.CreateNew : MediaImportDuplicateResolution.AttachAsVersion,
                ExistingMediaItemId = first ? null : itemId,
                VersionDraftId = file.VersionId ?? original.VersionDraftId,
                VersionLabel = file.VersionLabel, EditionName = file.EditionName, PartIndex = file.PartIndex ?? original.PartIndex,
                RelatedOwnerItemId = first ? original.RelatedOwnerItemId : null,
                RelatedVideoKind = first ? original.RelatedVideoKind : null,
                ExpectedTargets = null, ExpectedItemRevision = null, ExpectedLibraryRevision = null,
                ExpectedPlaylistRevision = null, ExpectedRelatedOwnerRevision = null
            };
            var result = await CreateAsync(formal, request, cancellationToken, sharedScope: true);
            if (result.Status is not (MediaImportCommitStatus.Imported or MediaImportCommitStatus.Existing) || result.MediaItemId is not { } id)
            {
                warnings.Add($"{detail.Name}: {result.ErrorMessage ?? result.ErrorCode}");
                throw new InvalidOperationException(result.ErrorMessage ?? result.ErrorCode ?? "Import failed.");
            }
            if (first) isNew = result.Status == MediaImportCommitStatus.Imported;
            itemId ??= id;
        }
        if (itemId is not { } added) return null;

        await CopyMetadataAsync(previewScope.ServiceProvider, previewId, formal, added, warnings, cancellationToken, sharedScope: true);
        await transfer.ApplyAsync(sourceDb, previewId, db, added, cancellationToken);
        await CopyAttachmentsAsync(detail, playable, formal, added, warnings, cancellationToken, sharedScope: true);
        if (newParent && parent is not null) {
            await CopyMetadataAsync(previewScope.ServiceProvider, parent.Id, formal, parent.Id, warnings, cancellationToken, sharedScope: true);
            await parentTransfer!.ApplyAsync(sourceDb, parent.Id, db, parent.Id, cancellationToken);
        }
        if (newSeason && season is not null) {
            var importedDetail = await formal.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(added, cancellationToken);
            if (importedDetail?.SeasonId is { } importedSeason) {
                await CopyMetadataAsync(previewScope.ServiceProvider, season.Id, formal, importedSeason, warnings, cancellationToken, sharedScope: true);
                await seasonTransfer!.ApplyAsync(sourceDb, season.Id, db, importedSeason, cancellationToken);
            }
        }
        if (parent is not null && (newParent || _state.CreatedCollections.Contains(parent.Id))) {
            var parentOperation = Key(Directory) + ":collection:" + parent.Id.ToString("N");
            var parentReceipt = await db.ImportCommitReceipts.SingleOrDefaultAsync(r => r.OperationId == parentOperation, cancellationToken);
            var parentRevision = await db.MediaItems.Where(i => i.Id == parent.Id).Select(i => i.Revision).SingleAsync(cancellationToken);
            if (parentReceipt is null) db.ImportCommitReceipts.Add(new() { OperationId = parentOperation, ItemId = parent.Id, ItemRevision = parentRevision, Created = true, RequestsJson = "[]" });
            else if (parentUnmodified) parentReceipt.ItemRevision = parentRevision;
        }
        // The original requests are kept with the added item, so the add can be undone into the preview.
        var originalRequests = playable.Select(file => _state.Requests[Key(file.Path)]).ToList();
        var revision = await db.MediaItems.Where(item => item.Id == added).Select(item => item.Revision).SingleAsync(cancellationToken);
        if (receipt is not null) db.ImportCommitReceipts.Remove(await db.ImportCommitReceipts.SingleAsync(r => r.OperationId == operationId, cancellationToken));
        db.ImportCommitReceipts.Add(new() { OperationId = operationId, ItemId = added, ItemRevision = revision,
            Created = isNew, RequestsJson = JsonSerializer.Serialize(originalRequests) });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        _state.Added[added] = originalRequests;
        if (newParent && parent is not null) _state.CreatedCollections.Add(parent.Id);
        foreach (var file in playable) _state.Requests.Remove(Key(file.Path));
        if (detail.CollectionId is { } collectionId) collections.Add(collectionId);
        return (added, isNew);
    }

    /// <summary>
    /// Takes added items back out of the library into the preview, with what they have now (category, grouping,
    /// numbers, information, images and attachments). Series and albums the add created are removed again when
    /// nothing is left in them. Returns how many items came back.
    /// </summary>
    public async Task<int> UndoAsync(IReadOnlyCollection<Guid> libraryItemIds, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken);
        var restored = 0;
        var warnings = new List<string>();
        try
        {
            foreach (var itemId in libraryItemIds)
            {
                if (!_state.Added.TryGetValue(itemId, out var originals) || originals.Count == 0) continue;
                using var library = _library.CreateScope();
                var db = library.ServiceProvider.GetRequiredService<KoukeiDbContext>();
                await using var undoTransaction = await db.Database.BeginTransactionAsync(cancellationToken);
                var receipt = await db.ImportCommitReceipts.SingleOrDefaultAsync(r => r.ItemId == itemId && r.Created && !r.Undone, cancellationToken);
                if (receipt is null) continue;
                var currentRevision = await db.MediaItems.Where(item => item.Id == itemId).Select(item => (long?)item.Revision).SingleOrDefaultAsync(cancellationToken);
                if (currentRevision is not null && currentRevision != receipt.ItemRevision) continue;
                var detail = await library.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(itemId, cancellationToken);
                if (detail is null) { _state.Added.Remove(itemId); continue; }
                var numbers = await library.ServiceProvider.GetRequiredService<IMetadataScraperBus>().GetItemEditorAsync(itemId, cancellationToken);
                var collectionId = detail.CollectionId;
                if (collectionId is { } id && await library.ServiceProvider.GetRequiredService<IMediaCollectionBus>().GetAsync(id, cancellationToken)
                        is { Kind: MediaCollectionKind.TvSeason, ParentCollectionId: { } seriesId })
                    collectionId = seriesId;
                var album = detail.Category == MediaLibraryCategory.Music;
                Guid? previewId = null;
                foreach (var original in originals)
                {
                    var first = previewId is null;
                    var request = original with
                    {
                        IsPrimaryCategoryFromMetadata = detail.PrimaryCategory is not null && !detail.IsPrimaryCategoryUserSelected,
                PrimaryCategory = detail.PrimaryCategory, ContentForm = detail.ContentForm,
                Category = detail.Category, Title = detail.Name, ProductionYear = detail.ProductionYear,
                        IndexNumber = numbers?.IndexNumber ?? detail.IndexNumber, ParentIndexNumber = numbers?.ParentIndexNumber ?? detail.ParentIndexNumber,
                        ExistingCollectionId = album ? null : collectionId, NewCollectionDraftId = null,
                        ExistingAlbumId = album ? collectionId : null, NewAlbumDraftId = null,
                        DuplicateResolution = first ? MediaImportDuplicateResolution.CreateNew : MediaImportDuplicateResolution.AttachAsVersion,
                        ExistingMediaItemId = first ? null : previewId,
                        ExpectedTargets = null, ExpectedItemRevision = null
                    };
                    var prepared = await PrepareCoreAsync(request, cancellationToken, formalServices: library.ServiceProvider);
                    if (prepared is null) continue;
                    var result = await CreateAsync(Services, prepared, cancellationToken);
                    if (result.MediaItemId is not { } created) { warnings.Add(result.ErrorMessage ?? result.ErrorCode ?? string.Empty); continue; }
                    previewId ??= created;
                    _state.Requests[Key(original.File.Path)] = original;
                }
                if (previewId is not { } back) continue;
                if (!_state.Items.Contains(back)) _state.Items.Add(back);
                await CopyMetadataAsync(library.ServiceProvider, itemId, Services, back, warnings, cancellationToken);
                using (var previewScope = Services.CreateScope()) {
                    var previewServices = previewScope.ServiceProvider;
                    using var reverseTransfer = await PreviewAggregateTransfer.PrepareAsync(db, itemId, previewServices, cancellationToken);
                    var previewDb = previewServices.GetRequiredService<KoukeiDbContext>();
                    await using var previewTransaction = await previewDb.Database.BeginTransactionAsync(cancellationToken);
                    await reverseTransfer.ApplyAsync(db, itemId, previewDb, back, cancellationToken);
                    await previewTransaction.CommitAsync(cancellationToken);
                }
                await CopyAttachmentsAsync(detail, detail.Files.Where(file => file.OwnerFileId is null && file.Role == MediaFileRole.Playable).ToArray(),
                    Services, back, warnings, cancellationToken);

                var unchangedParents = await db.ImportCommitReceipts.Where(r => r.Created && !r.Undone && _state.CreatedCollections.Contains(r.ItemId)
                    && db.MediaItems.Any(i => i.Id == r.ItemId && i.Revision == r.ItemRevision)).Select(r => r.ItemId).ToArrayAsync(cancellationToken);
                // Only the library record is removed; files on disk are never touched.
                var lifecycle = library.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
                var deletion = new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = [itemId] };
                await lifecycle.DeleteAsync(deletion, (await lifecycle.PreviewDeleteAsync(deletion, cancellationToken)).Token, cancellationToken);
                foreach (var parentId in unchangedParents) {
                    var remainingRevision = await db.MediaItems.Where(i => i.Id == parentId).Select(i => (long?)i.Revision).SingleOrDefaultAsync(cancellationToken);
                    if (remainingRevision is { } revision) {
                        var parentReceipt = await db.ImportCommitReceipts.SingleAsync(r => r.ItemId == parentId && r.OperationId == Key(Directory) + ":collection:" + parentId.ToString("N"), cancellationToken);
                        parentReceipt.ItemRevision = revision;
                    }
                }
                var savedReceipt = await db.ImportCommitReceipts.SingleAsync(r => r.OperationId == receipt.OperationId, cancellationToken);
                savedReceipt.Undone = true;
                await db.SaveChangesAsync(cancellationToken);
                await undoTransaction.CommitAsync(cancellationToken);
                _state.Added.Remove(itemId);
                restored++;
            }


            foreach (var collectionId in _state.CreatedCollections.ToArray()) {
                using var scope = _library.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                var operation = Key(Directory) + ":collection:" + collectionId.ToString("N");
                var receipt = await db.ImportCommitReceipts.AsNoTracking().SingleOrDefaultAsync(r => r.OperationId == operation && !r.Undone, cancellationToken);
                var collection = await scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>().GetAsync(collectionId, cancellationToken);
                // Membership removal advances the collection revision, so an explicit edit guard is additionally
                // taken before undoing its children (recorded below). A changed collection is retained.
                if (receipt is null || collection is null || collection.ItemCount > 0 || collection.Revision != receipt.ItemRevision) continue;
                var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
                var deletion = new MediaDeletionRequest { Operation = MediaDeletionOperation.CollectionStructure, Ids = [collectionId] };
                await lifecycle.DeleteAsync(deletion, (await lifecycle.PreviewDeleteAsync(deletion, cancellationToken)).Token, cancellationToken);
                (await db.ImportCommitReceipts.SingleAsync(r => r.OperationId == operation, cancellationToken)).Undone = true;
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                _state.CreatedCollections.Remove(collectionId);
            }

        }
        finally
        {
            try { await SaveStateAsync(CancellationToken.None); }
            finally { _gate.Release(); }
        }
        _library.GetService<MediaContentChangeNotifier>()?.Publish();
        Changed?.Invoke(this, EventArgs.Empty);
        return restored;
    }

    /// <summary>Applies the preview item's grouping: real collections by ID, new ones as drafts with their preview ID.</summary>
    private async Task<Func<MediaImportCommitRequest, MediaImportCommitRequest>> ReadGroupingAsync(
        IServiceProvider preview, MediaItemDetail detail, CancellationToken cancellationToken)
    {
        var collection = detail.CollectionId is { } collectionId
            ? await preview.GetRequiredService<IMediaCollectionBus>().GetAsync(collectionId, cancellationToken)
            : null;
        // An episode's collection is its season when the item reports one; walk up to the series.
        if (collection is { Kind: MediaCollectionKind.TvSeason, ParentCollectionId: { } seriesId })
            collection = await preview.GetRequiredService<IMediaCollectionBus>().GetAsync(seriesId, cancellationToken);
        var season = detail.SeasonId is { } seasonId
            ? await preview.GetRequiredService<IMediaCollectionBus>().GetAsync(seasonId, cancellationToken)
            : null;
        var exists = collection is not null && await ReadRealCollectionAsync(collection.Id, cancellationToken) is not null;

        return request =>
        {
            var cleared = request with
            {
                ExistingCollectionId = null, NewCollectionDraftId = null, CollectionName = null, SeasonName = null, ExistingSeasonId = null,
                ExistingAlbumId = null, NewAlbumDraftId = null, NewAlbumName = null
            };
            if (collection is null) return cleared;
            if (collection.Kind == MediaCollectionKind.MusicAlbum)
                return exists
                    ? cleared with { ExistingAlbumId = collection.Id, Album = collection.Name }
                    : cleared with
                    {
                        NewAlbumDraftId = collection.Id, NewAlbumName = collection.Name, Album = collection.Name,
                        NewAlbumArtist = request.NewAlbumArtist ?? collection.Artists.FirstOrDefault(), NewAlbumYear = collection.ProductionYear ?? request.NewAlbumYear
                    };
            return (exists
                    ? cleared with { ExistingCollectionId = collection.Id, CollectionName = collection.Name }
                    : cleared with { NewCollectionDraftId = collection.Id, CollectionName = collection.Name })
                with { SeasonName = season?.Name };
        };
    }

    /// <summary>Copies an item's edited information from one database to the same or a matching item in another.</summary>
    private static async Task CopyMetadataAsync(IServiceProvider from, Guid fromId, IServiceProvider to, Guid itemId, List<string> warnings, CancellationToken cancellationToken, bool sharedScope = false)
    {
        try
        {
            var source = await from.GetRequiredService<IMetadataScraperBus>().GetItemEditorAsync(fromId, cancellationToken);
            using var scope = sharedScope ? null : to.CreateScope();
            var destination = scope?.ServiceProvider ?? to;
            var bus = destination.GetRequiredService<IMetadataScraperBus>();
            var target = await bus.GetItemEditorAsync(itemId, cancellationToken);
            if (source is null || target is null) return;
            var changed = new HashSet<MetadataField>();
            void Compare<T>(MetadataField field, T left, T right) { if (!EqualityComparer<T>.Default.Equals(left, right)) changed.Add(field); }
            void CompareList<T>(MetadataField field, IReadOnlyList<T> left, IReadOnlyList<T> right) { if (!left.SequenceEqual(right)) changed.Add(field); }
            Compare(MetadataField.Name, source.Name, target.Name);
            Compare(MetadataField.SortName, source.SortName, target.SortName);
            Compare(MetadataField.OriginalTitle, source.OriginalTitle, target.OriginalTitle);
            Compare(MetadataField.Overview, source.Overview, target.Overview);
            Compare(MetadataField.Tagline, source.Tagline, target.Tagline);
            Compare(MetadataField.OfficialRating, source.OfficialRating, target.OfficialRating);
            Compare(MetadataField.ProductionYear, source.ProductionYear, target.ProductionYear);
            Compare(MetadataField.PremiereDate, source.PremiereDate, target.PremiereDate);
            Compare(MetadataField.ReleaseDate, source.ReleaseDate, target.ReleaseDate);
            if (source.Kind is not MetadataMediaKind.MusicTrack and not MetadataMediaKind.MusicAlbum) Compare(MetadataField.Artist, source.Artist, target.Artist);
            CompareList(MetadataField.Genres, source.Genres, target.Genres);
            CompareList(MetadataField.Tags, source.Tags, target.Tags);
            CompareList(MetadataField.Studios, source.Studios, target.Studios);
            CompareList(MetadataField.ExternalIds, source.ExternalIds, target.ExternalIds);
            if (changed.Count == 0 && source.LockedFields.SetEquals(target.LockedFields)) return;
            // Structure (album, numbers) already came with the commit request; keep the library's values for it.
            await bus.SaveItemEditorAsync(new MetadataEditRequest
            {
                Item = source with
                {
                    ItemId = target.ItemId, Kind = target.Kind, Revision = target.Revision,
                    RelatedRevisions = target.RelatedRevisions, LibraryRevisions = target.LibraryRevisions,
                    Album = target.Album, ExistingAlbumId = target.ExistingAlbumId, NewAlbumDraftId = target.NewAlbumDraftId, NewAlbumName = target.NewAlbumName,
                    IndexNumber = target.IndexNumber, ParentIndexNumber = target.ParentIndexNumber,
                    FieldSources = target.FieldSources, LastRefreshedAt = target.LastRefreshedAt
                },
                ChangedFields = changed,
                LockedFields = source.LockedFields
            }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) { if (sharedScope) throw; warnings.Add(error.Message); }
    }

    private static async Task CopyImagesAsync(MediaItemDetail detail, IServiceProvider to, Guid itemId, List<string> warnings, CancellationToken cancellationToken, bool sharedScope = false)
    {
        using var scope = sharedScope ? null : to.CreateScope();
            var destination = scope?.ServiceProvider ?? to;
        var bus = destination.GetRequiredService<IMetadataScraperBus>();
        foreach (var artwork in detail.Artwork.GroupBy(artwork => artwork.Kind).Select(group => group.First()))
        {
            if (string.IsNullOrWhiteSpace(artwork.Path) || !File.Exists(artwork.Path)) continue;
            try { await bus.SetItemImageAsync(itemId, artwork.Kind, artwork.Path, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error) { if (sharedScope) throw; warnings.Add(error.Message); }
        }
    }

    /// <summary>Makes each file's attachments in the target database match the source item's.</summary>
    private static async Task CopyAttachmentsAsync(MediaItemDetail preview, IReadOnlyList<MediaFileSummary> playable, IServiceProvider to, Guid itemId,
        List<string> warnings, CancellationToken cancellationToken, bool sharedScope = false)
    {
        try
        {
            using var scope = sharedScope ? null : to.CreateScope();
            var destination = scope?.ServiceProvider ?? to;
            var detail = await destination.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(itemId, cancellationToken);
            if (detail is null) return;
            var files = destination.GetRequiredService<IMediaFileBus>();
            foreach (var file in playable)
            {
                var owner = detail.Files.FirstOrDefault(value => value.OwnerFileId is null && string.Equals(value.Path, file.Path, StringComparison.OrdinalIgnoreCase));
                if (owner is null) continue;
                var wanted = preview.Files.Where(value => value.OwnerFileId == file.Id).ToDictionary(value => Key(value.Path), value => value.Role);
                var current = detail.Files.Where(value => value.OwnerFileId == owner.Id).ToArray();
                foreach (var extra in current.Where(value => !wanted.ContainsKey(Key(value.Path))))
                    await files.RemoveAttachmentAsync(await files.GetAttachmentEditStateAsync(owner.Id, cancellationToken), extra.Id, cancellationToken);
                foreach (var existing in current.Where(value => wanted.TryGetValue(Key(value.Path), out var role) && role != value.Role))
                    await files.ChangeAttachmentRoleAsync(await files.GetAttachmentEditStateAsync(owner.Id, cancellationToken), existing.Id, wanted[Key(existing.Path)], cancellationToken);
                var present = current.Select(value => Key(value.Path)).ToHashSet(StringComparer.Ordinal);
                foreach (var missing in preview.Files.Where(value => value.OwnerFileId == file.Id && !present.Contains(Key(value.Path)) && File.Exists(value.Path)))
                    await files.AddAttachmentAsync(await files.GetAttachmentEditStateAsync(owner.Id, cancellationToken), missing.Role, missing.Path, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) { if (sharedScope) throw; warnings.Add(error.Message); }
    }

    private async Task RemoveFromPreviewAsync(Guid previewId, CancellationToken cancellationToken)
    {
        // Only database records are removed; the media files themselves are never touched.
        using var scope = Services.CreateScope();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
        if (await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(previewId, cancellationToken) is null) {
            _state.Items.Remove(previewId); _state.Incomplete.Remove(previewId); return;
        }
        var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = [previewId] };
        var token = await lifecycle.PreviewDeleteAsync(request, cancellationToken);
        await lifecycle.DeleteAsync(request, token.Token, cancellationToken);
        _state.Items.Remove(previewId);
        _state.Incomplete.Remove(previewId);
    }

    private async Task<MediaCollectionDetail?> ReadRealCollectionAsync(Guid id, CancellationToken cancellationToken, IServiceProvider? services = null)
    {
        using var scope = services is null ? _library.CreateScope() : null;
        return await (services ?? scope!.ServiceProvider).GetRequiredService<IMediaCollectionBus>().GetAsync(id, cancellationToken);
    }

    private async Task<MediaLibraryCategory?> ReadCategoryAsync(Guid itemId, CancellationToken cancellationToken)
    {
        using var scope = Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(itemId, cancellationToken))?.Category;
    }

    private static async Task<MediaImportCommitResult> CreateAsync(IServiceProvider services, MediaImportCommitRequest request, CancellationToken cancellationToken, bool sharedScope = false)
    {
        using var scope = sharedScope ? null : services.CreateScope();
        var destination = scope?.ServiceProvider ?? services;
        // The import service confirms the targets it writes to; read them just before writing.
        var confirmed = await MediaImportConfirmation.ConfirmAsync(destination.GetRequiredService<IMediaImportBus>(), request, cancellationToken);
        return await destination.GetRequiredService<IMediaLifecycleBus>().CreateMediaAsync(confirmed, cancellationToken);
    }

    private static string Key(string? path) => string.IsNullOrEmpty(path) ? string.Empty : Path.GetFullPath(path).ToUpperInvariant();

    private async Task SaveStateAsync(CancellationToken cancellationToken)
    {
        var path = Path.Combine(Directory, StateFileName);
        var temporary = path + ".tmp";
        await using (var stream = File.Create(temporary))
            await JsonSerializer.SerializeAsync(stream, _state, StateOptions, cancellationToken);
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Deletes the preview and everything in it. The media files themselves are not touched.</summary>
    public async Task DiscardAsync()
    {
        await DisposeAsync();
        await DeleteDirectoryAsync(Directory);
    }

    /// <summary>Deletes a preview directory left behind by an add window that is no longer open.</summary>
    public static async Task DeleteDirectoryAsync(string directory)
    {
        // SQLite may hold the file briefly after the provider is disposed.
        for (var attempt = 0; attempt < 10 && System.IO.Directory.Exists(directory); attempt++)
        {
            try { System.IO.Directory.Delete(directory, recursive: true); }
            catch (IOException) { await Task.Delay(100); }
            catch (UnauthorizedAccessException) { await Task.Delay(100); }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try {
            if (_disposed) return;
            _disposed = true;
            string connectionString;
            using (var scope = Services.CreateScope()) connectionString = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>().Database.GetConnectionString()!;
            try { await Services.GetRequiredService<ILibraryRuntime>().StopAsync(); }
            finally {
                await Services.DisposeAsync();
                using var connection = new Microsoft.Data.Sqlite.SqliteConnection(connectionString);
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
            }
        }
        finally { _gate.Release(); }
    }

    private sealed class PreviewState
    {
        public List<Guid> Items { get; set; } = [];
        public Dictionary<string, MediaImportCommitRequest> Requests { get; set; } = [];
        public Dictionary<Guid, HashSet<string>> EntityFiles { get; set; } = [];
        public Dictionary<Guid, MediaLibraryCategory> Incomplete { get; set; } = [];
        public List<MediaImportCommitRequest> Direct { get; set; } = [];
        /// <summary>Library collections mirrored into the preview; their own information is never overwritten.</summary>
        public HashSet<Guid> ExistingCollections { get; set; } = [];
        /// <summary>New collections whose information has already been copied to the library.</summary>
        public HashSet<Guid> CreatedCollections { get; set; } = [];
        /// <summary>Items added to the library, with the requests they came from, so the add can be undone.</summary>
        public Dictionary<Guid, List<MediaImportCommitRequest>> Added { get; set; } = [];
    }
}
