using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Koukei.Data.Services;

internal sealed record FileOwnership(bool IsAssociated, Guid? UniqueMediaItemId, IReadOnlyList<MediaFileRole> Roles);

internal sealed class MediaFileService(KoukeiDbContext context)
{
    public Task<IReadOnlySet<string>> GetRegisteredPathsAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => GetRegisteredPathsCoreAsync(paths, cancellationToken), cancellationToken);

    public Task<IReadOnlySet<string>> GetImportedPathsAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => GetImportedPathsCoreAsync(paths, cancellationToken), cancellationToken);

    public Task<PagedResult<MediaFileAttentionItem>> SearchAttentionAsync(string? searchText, int take,
        CancellationToken cancellationToken = default, MediaAttentionAnchor? after = null, int? knownTotal = null) =>
        DataReadSnapshot.RunAsync(context, () => SearchAttentionCoreAsync(searchText, take, cancellationToken, after, knownTotal), cancellationToken);

    public Task<MediaFile?> GetTechnicalDetailsAsync(Guid fileId, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => GetTechnicalDetailsCoreAsync(fileId, cancellationToken), cancellationToken);

    public Task<MediaFile?> GetAsync(Guid id, bool includeDetails = true, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => GetCoreAsync(id, includeDetails, cancellationToken), cancellationToken);

    public Task<MediaFile?> GetByPathAsync(string path, bool includeDetails = true, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => GetByPathCoreAsync(path, includeDetails, cancellationToken), cancellationToken);

    public Task<PagedResult<MediaFile>> SearchAsync(MediaFileQuery query, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => SearchCoreAsync(query, cancellationToken), cancellationToken);

    public Task<MediaLibraryPlaybackItem> GetPartPlaybackAsync(Guid itemId, Guid partId, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => GetPartPlaybackCoreAsync(itemId, partId, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<MediaLibraryPlaybackItem>> GetPlaybackItemsByPathsAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => GetPlaybackItemsByPathsCoreAsync(paths, cancellationToken), cancellationToken);

    internal Task<IReadOnlyDictionary<Guid, FileOwnership>> GetOwnershipAsync(IReadOnlyCollection<Guid> fileIds, CancellationToken token = default) =>
        DataReadSnapshot.RunAsync(context, () => GetOwnershipCoreAsync(fileIds, token), token);

    private async Task<IReadOnlyDictionary<Guid, FileOwnership>> GetOwnershipCoreAsync(
        IReadOnlyCollection<Guid> fileIds, CancellationToken token = default)
    {
        var result = new Dictionary<Guid, FileOwnership>();
        foreach (var batch in fileIds.Distinct().Chunk(PathLookupBatchSize))
        {
            var direct = context.VersionParts.Where(part => batch.Contains(part.FileId))
                .Select(part => new { FileId = part.FileId, ItemId = part.Version.ItemId });
            var attached = context.FileAttachments.Where(link => batch.Contains(link.AttachmentFileId))
                .Join(context.VersionParts, link => link.OwnerFileId, part => part.FileId,
                    (link, part) => new { FileId = link.AttachmentFileId, ItemId = part.Version.ItemId });
            var documents = context.MediaMetadataDocuments.Where(document => batch.Contains(document.FileId))
                .Select(document => new { FileId = document.FileId, ItemId = document.ItemId });
            var artwork = context.LinkedImages.Where(image => image.MediaFileId != null && image.ItemId != null && batch.Contains(image.MediaFileId.Value))
                .Select(image => new { FileId = image.MediaFileId!.Value, ItemId = image.ItemId!.Value });
            var owners = await direct.Union(attached).Union(documents).Union(artwork).GroupBy(value => value.FileId)
                .Select(group => new { FileId = group.Key, Count = group.Count(), ItemId = group.Min(value => value.ItemId) })
                .ToDictionaryAsync(value => value.FileId, token);
            var roleRows = await context.FileAttachments.Where(link => batch.Contains(link.AttachmentFileId))
                .Select(link => new { FileId = link.AttachmentFileId, link.Role })
                .Union(documents.Select(document => new { document.FileId, Role = MediaFileRole.Metadata }))
                .Union(direct.Select(part => new { part.FileId, Role = MediaFileRole.Playable }))
                .Union(context.LinkedImages.Where(image => image.MediaFileId != null && batch.Contains(image.MediaFileId.Value))
                    .Select(image => new { FileId = image.MediaFileId!.Value, Role = MediaFileRole.Artwork }))
                .ToListAsync(token);
            var rolesByFile = roleRows.ToLookup(value => value.FileId, value => value.Role);
            foreach (var id in batch)
            {
                owners.TryGetValue(id, out var owner);
                var roles = rolesByFile[id].Order().ToArray();
                result[id] = new(owner is not null || roles.Length > 0, owner?.Count == 1 ? owner.ItemId : null, roles);
            }
        }
        return result;
    }

    private const int PathLookupBatchSize = 400;

    private Task<MediaFile?> GetTechnicalDetailsCoreAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        if (fileId == Guid.Empty) throw new ArgumentException("A file identity is required.", nameof(fileId));
        return context.MediaFiles.IgnoreAutoIncludes().AsNoTracking().Where(file => file.Id == fileId)
            .Include(file => file.StorageRoot).Include(file => file.MediaStreams)
            .AsSplitQuery().SingleOrDefaultAsync(cancellationToken);
    }

    private static readonly HashSet<string> LosslessAudioCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "alac", "ape", "flac", "pcm_s16le", "pcm_s24le", "pcm_s32le", "wavpack"
    };

    private Task<MediaFile?> GetCoreAsync(
        Guid id,
        bool includeDetails = true,
        CancellationToken cancellationToken = default)
    {
        var query = includeDetails ? IncludeDetails(context.MediaFiles) : context.MediaFiles.AsQueryable();
        return query.AsSplitQuery().FirstOrDefaultAsync(file => file.Id == id, cancellationToken);
    }

    private Task<MediaFile?> GetByPathCoreAsync(
        string path,
        bool includeDetails = true,
        CancellationToken cancellationToken = default)
    {
        var normalizedPath = PathNormalizer.Normalize(path);
        var files = FileLocationLookup.Files(context, [normalizedPath]);
        var query = includeDetails ? IncludeDetails(files) : files;
        return query.AsSplitQuery().FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<Guid?> GetUniqueMediaIdByPathAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalizedPath = PathNormalizer.Normalize(path);
        var matchingFiles = FileLocationLookup.Match(context, [normalizedPath]);
        var owners = await context.VersionParts.AsNoTracking()
            .Where(part => matchingFiles.Contains(part.FileId))
            .Select(part => part.Version.ItemId).Distinct().Take(2).ToListAsync(cancellationToken);
        if (owners.Count > 1)
            throw new InvalidOperationException("The file belongs to more than one media identity; select a media item explicitly.");
        return owners.Count == 0 ? null : owners[0];
    }

    /// <summary>Registered physical identities, including excluded and attachment-only files.</summary>
    private async Task<IReadOnlySet<string>> GetRegisteredPathsCoreAsync(
        IReadOnlyCollection<string> paths, CancellationToken cancellationToken = default)
    {
        var originals = paths.Where(path => !string.IsNullOrWhiteSpace(path))
            .GroupBy(PathNormalizer.Normalize).ToDictionary(group => group.Key, group => group.ToArray());
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var batch in originals.Keys.Chunk(PathLookupBatchSize))
        {
            var known = await FileLocationLookup.Files(context, batch).AsNoTracking()
                .Select(file => file.NormalizedPath).ToListAsync(cancellationToken);
            foreach (var key in known) result.UnionWith(originals[key]);
        }
        return result;
    }

    private async Task<IReadOnlySet<string>> GetImportedPathsCoreAsync(
        IReadOnlyCollection<string> paths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var normalizedToOriginal = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            var normalized = PathNormalizer.Normalize(path);
            if (!normalizedToOriginal.TryGetValue(normalized, out var originals))
            {
                originals = [];
                normalizedToOriginal.Add(normalized, originals);
            }
            originals.Add(path);
        }

        var normalizedPaths = normalizedToOriginal.Keys.ToArray();
        var matches = new HashSet<string>(StringComparer.Ordinal);
        for (var offset = 0; offset < normalizedPaths.Length; offset += PathLookupBatchSize)
        {
            var batch = normalizedPaths.Skip(offset).Take(PathLookupBatchSize).ToArray();
            matches.UnionWith(await FileLocationLookup.Files(context, batch).AsNoTracking()
                .Where(file => context.VersionParts.Any(part => part.FileId == file.Id))
                .Select(file => file.NormalizedPath)
                .ToListAsync(cancellationToken));
        }

        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var normalized in matches)
        {
            result.UnionWith(normalizedToOriginal[normalized]);
        }
        return result;
    }

    public Task<IReadOnlyList<MediaLibraryPlaybackItem>> GetVersionPlaybackAsync(
        Guid itemId, Guid versionId, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => ReadVersionPlaybackAsync(itemId, versionId, null, cancellationToken), cancellationToken);

    private async Task<IReadOnlyList<MediaLibraryPlaybackItem>> ReadVersionPlaybackAsync(
        Guid itemId, Guid versionId, Guid? partId, CancellationToken cancellationToken)
    {
        var item = await context.MediaItems.IgnoreAutoIncludes().AsNoTrackingWithIdentityResolution()
            .Where(value => value.Id == itemId && value.Versions.Any(version => version.Id == versionId))
            .Include(value => value.Versions.Where(version => version.Id == versionId))
                .ThenInclude(version => version.Parts.Where(part => partId == null || part.Id == partId)).ThenInclude(part => part.File).ThenInclude(file => file.StorageRoot)
            .Include(value => value.Versions.Where(version => version.Id == versionId))
                .ThenInclude(version => version.Parts.Where(part => partId == null || part.Id == partId)).ThenInclude(part => part.File).ThenInclude(file => file.MediaStreams)
            .Include(value => value.Versions.Where(version => version.Id == versionId))
                .ThenInclude(version => version.Parts.Where(part => partId == null || part.Id == partId)).ThenInclude(part => part.File).ThenInclude(file => file.AttachmentLinks).ThenInclude(link => link.AttachmentFile).ThenInclude(file => file.StorageRoot)
            .Include(value => value.Images).ThenInclude(image => image.MediaFile).ThenInclude(file => file!.StorageRoot)
            .Include(value => value.Artwork).ThenInclude(image => image.Asset)
            .Include(value => value.LibraryMemberships)
            .Include(value => value.RelatedPeople).ThenInclude(credit => credit.Person)
            .AsSplitQuery().SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("The version no longer belongs to this media item.");
        return item.Versions.Single(version => version.Id == versionId).Parts
            .OrderBy(part => part.SortOrder).ThenBy(part => part.Id)
            .Select(part => ToPlaybackItem(item, [], part)!)
            .ToArray();
    }

    private async Task<MediaLibraryPlaybackItem> GetPartPlaybackCoreAsync(
        Guid itemId, Guid partId, CancellationToken cancellationToken = default)
    {
        var selected = await context.VersionParts.AsNoTracking()
            .Where(part => part.Id == partId && part.Version.ItemId == itemId)
            .Select(part => new { part.VersionId, part.File.Availability }).SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("The part no longer belongs to this media item.");
        if (selected.Availability is not (MediaFileAvailability.Available or MediaFileAvailability.Unmanaged))
            throw new InvalidOperationException("The selected version part is not available for playback.");
        return (await ReadVersionPlaybackAsync(itemId, selected.VersionId, partId, cancellationToken))
            .Single(part => part.VersionPartId == partId);
    }

    private async Task<IReadOnlyList<MediaLibraryPlaybackItem>> GetPlaybackItemsByPathsCoreAsync(
        IReadOnlyCollection<string> paths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var normalizedPaths = paths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(PathNormalizer.Normalize)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (normalizedPaths.Length == 0) return [];

        var results = new List<MediaLibraryPlaybackItem>(normalizedPaths.Length);
        for (var offset = 0; offset < normalizedPaths.Length; offset += PathLookupBatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = normalizedPaths.Skip(offset).Take(PathLookupBatchSize).ToArray();
            var matchingFiles = FileLocationLookup.Match(context, batch);
            var items = await context.MediaItems
                .AsNoTracking()
                .Where(item => item.Versions.Any(version => version.Parts.Any(part =>
                    part.File.Availability != MediaFileAvailability.Excluded &&
                    matchingFiles.Contains(part.FileId))))
                .Include(item => item.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File).ThenInclude(file => file.MediaStreams)
                .Include(item => item.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File).ThenInclude(file => file.AttachmentLinks).ThenInclude(link => link.AttachmentFile)
                .Include(item => item.Images).ThenInclude(image => image.MediaFile)
                .Include(item => item.Artwork).ThenInclude(image => image.Asset)
                .Include(item => item.LibraryMemberships)
                .Include(item => item.RelatedPeople).ThenInclude(link => link.Person)
                .AsSplitQuery()
                .ToListAsync(cancellationToken);
            results.AddRange(items
                .Select(item => ToPlaybackItem(item, batch))
                .Where(item => item is not null)
                .Cast<MediaLibraryPlaybackItem>());
        }

        return results;
    }

    public Task<int> CountAsync(MediaFileQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return ApplyQuery(context.MediaFiles.IgnoreAutoIncludes().AsNoTracking(), query).CountAsync(cancellationToken);
    }

    private IQueryable<MediaFile> AttentionFiles(string? searchText)
    {
        var files = ApplyQuery(context.MediaFiles.IgnoreAutoIncludes().AsNoTracking(), new() { NeedsAttention = true });
        if (string.IsNullOrWhiteSpace(searchText)) return files;
        var matchingPaths = SqliteSearchIndex.Match(context, "MediaFiles", searchText);
        var search = SqliteSearchIndex.Normalize(searchText);
        return files.Where(file => matchingPaths.Contains(file.Id) || SqliteQueryFunctions.SearchKey(file.FileName).Contains(search));
    }

    public Task<int> CountAttentionAsync(string? searchText, CancellationToken cancellationToken = default) =>
        AttentionFiles(searchText).CountAsync(cancellationToken);

    private async Task<PagedResult<MediaFileAttentionItem>> SearchAttentionCoreAsync(string? searchText, int take,
        CancellationToken cancellationToken = default, MediaAttentionAnchor? after = null, int? knownTotal = null)
    {
        if (take is <= 0 or > 501) throw new ArgumentOutOfRangeException(nameof(take));
        var files = AttentionFiles(searchText);
        var count = knownTotal ?? await files.CountAsync(cancellationToken);
        if (after is not null)
            files = files.Where(file => (file.LastProbeAt ?? file.DateDiscovered) < after.DateCreated ||
                (file.LastProbeAt ?? file.DateDiscovered) == after.DateCreated &&
                (SqliteQueryFunctions.AfterText(SqliteQueryFunctions.SearchKey(file.FileName), after.NameKey) ||
                 SqliteQueryFunctions.SearchKey(file.FileName) == after.NameKey &&
                 (1 > after.Group || 1 == after.Group && SqliteQueryFunctions.AfterId(file.Id, after.Id))));
        IQueryable<MediaFile> ordered = files.OrderByDescending(file => file.LastProbeAt ?? file.DateDiscovered)
            .ThenBy(file => SqliteQueryFunctions.SearchKey(file.FileName)).ThenBy(file => file.Id);
        var items = await ordered.Take(take)
            .Select(file => new MediaFileAttentionItem(file.Id, file.FileName, file.Path, file.ProbeStatus,
                file.ProbeError, file.ProbeErrorCode, file.ProbeEvidenceJson, file.LastProbeAt, file.DateDiscovered))
            .ToListAsync(cancellationToken);
        return new() { Items = items, TotalCount = count, Take = take };
    }

    private async Task<PagedResult<MediaFile>> SearchCoreAsync(
        MediaFileQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var cursor = MediaFileCursor.Read(query);
        var files = ApplyQuery(context.MediaFiles.IgnoreAutoIncludes().AsNoTracking(), query);
        var totalCount = cursor?.Total ?? await files.CountAsync(cancellationToken);
        var take = Math.Clamp(query.Take, 1, 500);
        if (cursor is not null) files = cursor.Apply(files);
        var items = await files
            .Include(file => file.StorageRoot)
            .OrderByDescending(file => file.DateDiscovered)
            .ThenBy(file => file.Id)
            .Take(take + 1)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        var hasMore = items.Count > take;
        if (hasMore) items.RemoveAt(items.Count - 1);
        return new PagedResult<MediaFile>
        {
            Items = items, TotalCount = totalCount, Skip = cursor?.Offset ?? 0, Take = take,
            NextCursor = hasMore ? MediaFileCursor.Create(query, items[^1], totalCount, (cursor?.Offset ?? 0) + items.Count) : null
        };
    }

    private async Task<T> WriteFileInventoryAsync<T>(Func<Task<T>> write, CancellationToken token)
    {
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before changing file inventory.");
        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "file_inventory_" + Guid.NewGuid().ToString("N");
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
        finally { context.ChangeTracker.Clear(); }
    }

    public async Task<MediaFile> UpsertAsync(
        UpsertMediaFileRequest request,
        CancellationToken cancellationToken = default)
    {
        return await WriteFileInventoryAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentException.ThrowIfNullOrWhiteSpace(request.Path);
            var fullPath = Path.GetFullPath(request.Path.Trim());
            var normalizedPath = PathNormalizer.Normalize(fullPath);

            var matching = FileLocationLookup.Files(context, [normalizedPath]);
            var candidates = request.Id is { } id ? context.MediaFiles.Where(entity => entity.Id == id) : matching;
            var file = await candidates
                .Include(entity => entity.MetadataSnapshot)
                .SingleOrDefaultAsync(cancellationToken);
            if (request.Id is not null && file is null)
                throw new DbUpdateConcurrencyException("The file selected for update no longer exists.");
            if (request.Id is { } requestedId && await matching.AsNoTracking().AnyAsync(entity =>
                entity.Id != requestedId, cancellationToken))
                throw new InvalidOperationException("The path is already registered to a different file.");

            var resolvedLibraryId = request.MediaLibraryId;
            var resolvedRootId = request.LibraryRootId;
            if (request.MediaLibraryId is { } libraryId &&
                !await context.MediaLibraries.AnyAsync(entity => entity.Id == libraryId, cancellationToken))
            {
                throw new InvalidOperationException($"Media library '{libraryId}' does not exist.");
            }

            if (request.LibraryRootId is { } requestedRootId)
            {
                var root = await context.MediaLibraryRoots.AsNoTracking()
                    .FirstOrDefaultAsync(entity => entity.Id == requestedRootId, cancellationToken)
                    ?? throw new InvalidOperationException($"Media library root '{requestedRootId}' does not exist.");
                if (request.MediaLibraryId is { } requestedLibraryId && root.MediaLibraryId != requestedLibraryId)
                {
                    throw new InvalidOperationException("The file root does not belong to the supplied media library.");
                }
                if (!PathNormalizer.TryGetRelativeFilePath(root.Path, fullPath, out _))
                    throw new InvalidOperationException("The file path must be below the supplied filesystem root.");
                resolvedLibraryId = root.MediaLibraryId;
            }
            if (request.LastSeenScanId is { } scanId)
            {
                var scan = await context.MediaLibraryScans.AsNoTracking().Where(value => value.Id == scanId)
                    .Select(value => new { value.LibraryRootId, value.LibraryRoot.MediaLibraryId, value.LibraryRoot.Path })
                    .SingleOrDefaultAsync(cancellationToken)
                    ?? throw new InvalidOperationException("The file discovery scan no longer exists.");
                if ((resolvedLibraryId is not null && resolvedLibraryId != scan.MediaLibraryId) ||
                    (resolvedRootId is not null && resolvedRootId != scan.LibraryRootId) ||
                    !PathNormalizer.TryGetRelativeFilePath(scan.Path, fullPath, out _))
                    throw new InvalidOperationException("The discovery scan does not match the file library, root or path.");
                resolvedLibraryId = scan.MediaLibraryId;
                resolvedRootId = scan.LibraryRootId;
            }
            if (file is null)
            {
                file = new MediaFile { DateDiscovered = DateTimeOffset.UtcNow };
                context.MediaFiles.Add(file);
            }

            if (resolvedLibraryId is not null || resolvedRootId is not null || request.LastSeenScanId is not null)
            {
                file.Discovery ??= new FileDiscoveryState();
                file.Discovery.LibraryId = resolvedLibraryId;
                file.Discovery.RootId = resolvedRootId;
                file.Discovery.ScanId = request.LastSeenScanId;
            }
            file.Path = fullPath;
            
            file.FileName = Path.GetFileName(fullPath);
            file.Extension = Path.GetExtension(fullPath);
            file.FileIdentity = NormalizeOptional(request.FileIdentity);
            file.FileSize = request.FileSize;
            file.FileCreatedAt = request.FileCreatedAt;
            file.FileModifiedAt = request.FileModifiedAt;
            file.Container = NormalizeOptional(request.Container);
            file.MimeType = NormalizeOptional(request.MimeType);
            file.Hash = NormalizeOptional(request.Hash);
            file.Availability = request.Availability;
            file.ProbeStatus = request.ProbeStatus;
            file.LastProbeAt = request.LastProbeAt;
            file.ProbeError = NormalizeOptional(request.ProbeError);
            file.ProbeErrorCode = request.ProbeStatus switch
            {
                MediaFileProbeStatus.Failed => "probe.failed",
                MediaFileProbeStatus.Unsupported => "probe.unsupported",
                _ => null
            };
            file.ProbeEvidenceJson = file.ProbeError is null
                ? null
                : JsonSerializer.Serialize(new { message = file.ProbeError });
            file.MissingSince = request.Availability == MediaFileAvailability.Missing
                ? file.MissingSince ?? DateTimeOffset.UtcNow
                : null;

            if (request.EmbeddedMetadataJson is not null)
            {
                file.MetadataSnapshot ??= new MediaFileMetadataSnapshot { MediaFile = file, MediaFileId = file.Id };
                file.MetadataSnapshot.SchemaVersion = 1;
                file.MetadataSnapshot.PayloadJson = request.EmbeddedMetadataJson;
                file.MetadataSnapshot.DateExtracted = DateTimeOffset.UtcNow;
            }

            await context.SaveChangesAsync(cancellationToken);
            return file;
        }, cancellationToken);
    }

    public Task<PreparedArtworkInventory> PrepareArtworkAsync(string path, CancellationToken cancellationToken = default) =>
        new ArtworkInventoryPreparation(context).PrepareAsync(path, cancellationToken);

    public async Task<MediaFile> UpsertArtworkAsync(string path, CancellationToken cancellationToken = default) =>
        await SavePreparedArtworkAsync(await PrepareArtworkAsync(path, cancellationToken), cancellationToken);

    public Task<MediaFile> SavePreparedArtworkAsync(PreparedArtworkInventory prepared, CancellationToken cancellationToken = default) =>
        WriteFileInventoryAsync(async () =>
        {
            await new ArtworkInventoryPreparation(context).ValidateAsync(prepared, cancellationToken);
            var file = await ArtworkMediaFileInventory.ResolvePreparedAsync(context, prepared.Observation, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
            return file;
        }, cancellationToken);

    public async Task<MediaItem?> EnsureProvisionalMediaAsync(
        Guid mediaFileId,
        CancellationToken cancellationToken = default)
    {
        return await WriteFileInventoryAsync(async () =>
        {
            var file = await context.MediaFiles
                .FirstOrDefaultAsync(entity => entity.Id == mediaFileId, cancellationToken)
                ?? throw new InvalidOperationException($"Media file '{mediaFileId}' does not exist.");
            var owners = await context.MediaItems.Where(item => item.Versions.Any(version =>
                version.Parts.Any(part => part.FileId == mediaFileId))).Take(2).ToListAsync(cancellationToken);
            if (owners.Count > 1)
                throw new InvalidOperationException("The file already belongs to multiple media items; select one explicitly.");
            if (owners.Count == 1) return owners[0];
            if (file.Availability == MediaFileAvailability.Excluded ||
                await context.FileAttachments.AnyAsync(link => link.AttachmentFileId == mediaFileId, cancellationToken) ||
                await context.MediaMetadataDocuments.AnyAsync(document => document.FileId == mediaFileId, cancellationToken) ||
                await context.LinkedImages.AnyAsync(image => image.MediaFileId == mediaFileId, cancellationToken))
            {
                return null;
            }

            var library = file.Discovery?.LibraryId is { } libraryId
                ? await context.MediaLibraries.FirstOrDefaultAsync(entity => entity.Id == libraryId, cancellationToken)
                : null;
            if (library is null || library.ItemKind is MediaItemKind.Unknown or MediaItemKind.Music)
            {
                return null;
            }

            var item = MediaItemFactory.CreatePlayable(library.ItemKind);
            var displayName = Path.GetFileNameWithoutExtension(file.FileName);
            item.Name = string.IsNullOrWhiteSpace(displayName) ? file.FileName : displayName;
            item.SortName = item.Name;
            item.DateCreated = file.DateDiscovered;
            item.IdentificationStatus = MediaIdentificationStatus.Provisional;
            item.MetadataStatus = MediaMetadataStatus.NotStarted;
            item.OrganizationStatus = MediaItemFactory.GetInitialOrganizationStatus(item.Kind);
            item.SetDefaultFileId(file.Id);
            AttachToItem(item, file, new MediaFileAttachOptions
            {
                Role = MediaFileRole.Playable,
                Source = MediaFileAssociationSource.SystemDefault,
                Confidence = MediaOrganizationConfidence.Exact
            });
            context.MediaItems.Add(item);
            await context.SaveChangesAsync(cancellationToken);
            return item;
        }, cancellationToken);
    }

    internal Task<ProbeConfirmation> ReadProbeConfirmationAsync(ProbeTargetSelection selection,
        CancellationToken token = default) => new ProbeConfirmationService(context).ReadAsync(selection, token);

    internal async Task ValidateProbeConfirmationAsync(ProbeConfirmation original, MediaProbeRequest request,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(request);
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before preparing a probe.");
        if (context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Validate the original probe before opening the write transaction.");
        if (!StringComparer.Ordinal.Equals(PathNormalizer.Normalize(request.File.Path), original.OriginalPath))
            throw new InvalidOperationException("The probe result does not belong to the confirmed file.");
        await using var snapshot = await context.Database.BeginTransactionAsync(token);
        await new ProbeConfirmationService(context).ValidateAsync(original,
            new(original.Selection.FileId, request.MediaItemId, request.ExistingAlbumId, request.NewAlbumDraftId), token);
        await snapshot.CommitAsync(token);
    }

    /// <summary>Transfers image-resource ownership only after successful preparation.</summary>
    internal async Task<PreparedProbeWrite> PrepareConfirmedProbeAsync(ProbeConfirmation original,
        MediaProbeRequest request, IDisposable? resources = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        var frozen = PreparedProbeWrite.Freeze(request);
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before preparing a probe.");
        if (context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Prepare the complete probe before opening the write transaction.");
        var selection = new ProbeTargetSelection(original.Selection.FileId, frozen.MediaItemId,
            frozen.ExistingAlbumId, frozen.NewAlbumDraftId);
        if (!StringComparer.Ordinal.Equals(PathNormalizer.Normalize(frozen.File.Path), original.OriginalPath))
            throw new InvalidOperationException("The probe result does not belong to the confirmed file.");
        var paths = frozen.File.Attachments.Select(x => PathNormalizer.Normalize(x.Path))
            .Concat(frozen.ArtworkFiles.Where(x => x.IsDerived).Select(x => PathNormalizer.Normalize(x.Path)))
            .Append(original.OriginalPath).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        string inventory;
        await using (var snapshot = await context.Database.BeginTransactionAsync(token))
        {
            await new ProbeConfirmationService(context).ValidateAsync(original, selection, token);
            inventory = await ImportInventorySnapshotReader.ReadAsync(context, paths, [], [], token);
            await snapshot.CommitAsync(token);
        }
        ProbeDerivedArtworkPreparation.Prepare(context, [frozen], token);
        ValidateProbeResources(frozen);
        return new(original, frozen, new ArtworkAssetStore(context).Root, paths, inventory, resources);
    }

    internal async Task<PreparedImportProbeWrite> PrepareImportProbeAsync(ImportProbeConfirmation original,
        MediaProbeRequest request, ImportProbeDuplicatePolicy duplicatePolicy,
        IDisposable? resources = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (!Enum.IsDefined(duplicatePolicy)) throw new ArgumentOutOfRangeException(nameof(duplicatePolicy));
        var frozen = PreparedProbeWrite.Freeze(request);
        if (frozen.Media is null) throw new ArgumentException("Importing a file requires media facts.", nameof(request));
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before preparing an import.");
        if (context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Prepare imported file facts before opening the write transaction.");
        var paths = frozen.File.Attachments.Select(x => PathNormalizer.Normalize(x.Path))
            .Concat(frozen.ArtworkFiles.Where(x => x.IsDerived).Select(x => PathNormalizer.Normalize(x.Path)))
            .Append(original.Selection.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        string inventory;
        await using (var snapshot = await context.Database.BeginTransactionAsync(token))
        {
            await new ProbeConfirmationService(context).ValidateImportAsync(original,
                new(frozen.File.Path, frozen.MediaItemId, frozen.ExistingAlbumId, frozen.NewAlbumDraftId), token);
            inventory = await ImportInventorySnapshotReader.ReadAsync(context, paths, [], [], token);
            await snapshot.CommitAsync(token);
        }
        ProbeDerivedArtworkPreparation.Prepare(context, [frozen], token);
        ValidateProbeResources(frozen);
        return new(original, frozen, duplicatePolicy, new ArtworkAssetStore(context).Root, paths, inventory, resources);
    }

    internal async Task<IReadOnlyList<PreparedImportProbeResult>> CompletePreparedImportProbesAsync(
        IReadOnlyList<PreparedImportProbeWrite> input, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var batch = input.ToArray();
        var leases = new List<IDisposable>();
        try
        {
            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prepared in batch)
            {
                ArgumentNullException.ThrowIfNull(prepared);
                leases.Add(prepared.Acquire());
                if (!paths.Add(prepared.Confirmation.Selection.Path))
                    throw new ArgumentException("Import a physical path only once in a prepared batch.", nameof(input));
            }
            return await WriteFileInventoryAsync(async () =>
            {
                // Every original state is checked before registration or any planned
                // album creation changes the inventory observed by later batch items.
                var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
                foreach (var prepared in batch)
                {
                    ValidateProbeResources(prepared.Request);
                    if (!comparer.Equals(new ArtworkAssetStore(context).Root, prepared.AssetRoot))
                        throw new InvalidOperationException("The prepared import belongs to another asset store.");
                    await new ProbeConfirmationService(context).ValidateImportAsync(prepared.Confirmation,
                        new(prepared.Request.File.Path, prepared.Request.MediaItemId,
                            prepared.Request.ExistingAlbumId, prepared.Request.NewAlbumDraftId), token);
                    if (!StringComparer.Ordinal.Equals(prepared.InventoryFingerprint,
                        await ImportInventorySnapshotReader.ReadAsync(context, prepared.InventoryPaths, [], [], token)))
                        throw new DbUpdateConcurrencyException("The import attachment or image inventory changed after preparation.");
                }
                var results = new List<PreparedImportProbeResult>(batch.Length);
                foreach (var prepared in batch)
                {
                    results.Add(await ImportPreparedProbeCoreAsync(prepared, token));
                    context.ChangeTracker.Clear();
                }
                return (IReadOnlyList<PreparedImportProbeResult>)results;
            }, token);
        }
        finally { foreach (var lease in leases) lease.Dispose(); }
    }

    private async Task<PreparedImportProbeResult> ImportPreparedProbeCoreAsync(PreparedImportProbeWrite prepared,
        CancellationToken token)
    {
        var probe = prepared.Request;
        var fileId = prepared.Confirmation.FileId;
        var ownerIds = fileId is { } existingFileId
            ? await context.VersionParts.AsNoTracking().Where(part => part.FileId == existingFileId)
                .Select(part => part.Version.ItemId).Distinct().ToListAsync(token) : [];
        if (ownerIds.Count > 0)
        {
            if (prepared.DuplicatePolicy == ImportProbeDuplicatePolicy.Skip) return new(null, false, true);
            if (prepared.DuplicatePolicy == ImportProbeDuplicatePolicy.Reject)
                throw new InvalidOperationException("The confirmed import path already belongs to a media item.");
            var owner = probe.MediaItemId is { } selected && ownerIds.Contains(selected) ? selected
                : probe.MediaItemId is null && ownerIds.Count == 1 ? ownerIds[0]
                : throw new InvalidOperationException("Select an owning media item before reimporting a shared file.");
            if (probe.Media!.Kind != MediaItemKind.Music)
                return new(await new MediaLibraryService(context).GetAsync(owner, includeDetails: true, token)
                    ?? throw new DbUpdateConcurrencyException("The confirmed media owner no longer exists."), false, false);
        }
        else if (probe.MediaItemId is not null)
            throw new InvalidOperationException("The selected media item does not own the confirmed import file.");
        if (probe.Media!.Kind == MediaItemKind.Music &&
            ((probe.ExistingAlbumId is null) == (probe.NewAlbumDraftId is null) ||
             probe.NewAlbumDraftId is not null && string.IsNullOrWhiteSpace(probe.NewAlbumName)))
            throw new InvalidOperationException(MusicAlbumRules.Required);
        if (fileId is null)
        {
            var observed = probe.File;
            var registered = await UpsertAsync(new UpsertMediaFileRequest
            {
                Path = observed.Path, FileSize = observed.FileSize, FileCreatedAt = observed.FileCreatedAt,
                FileModifiedAt = observed.FileModifiedAt, Container = observed.Container, MimeType = observed.MimeType,
                Hash = observed.Hash, Availability = observed.Availability, ProbeStatus = MediaFileProbeStatus.Pending
            }, token);
            fileId = registered.Id;
        }
        return new(await CompleteProbeCoreAsync(fileId.Value, probe, token), true, false);
    }

    internal async Task<MediaItem> CompletePreparedProbeAsync(PreparedProbeWrite prepared,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        using var use = prepared.Acquire();
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before applying a probe.");
        ValidateProbeResources(prepared.Request);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (!comparer.Equals(new ArtworkAssetStore(context).Root, prepared.AssetRoot))
            throw new InvalidOperationException("The prepared probe belongs to another asset store.");
        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "prepared_probe_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            await ValidatePreparedProbeForCommitAsync(prepared, token);
            var result = await CompleteProbeCoreAsync(prepared.Confirmation.Selection.FileId, prepared.Request, token);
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
        finally { context.ChangeTracker.Clear(); }
    }

    private async Task ValidatePreparedProbeForCommitAsync(PreparedProbeWrite prepared, CancellationToken token)
    {
        ValidateProbeResources(prepared.Request);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (!comparer.Equals(new ArtworkAssetStore(context).Root, prepared.AssetRoot))
            throw new InvalidOperationException("The prepared probe belongs to another asset store.");
        await new ProbeConfirmationService(context).ValidateAsync(prepared.Confirmation,
            new(prepared.Confirmation.Selection.FileId, prepared.Request.MediaItemId,
                prepared.Request.ExistingAlbumId, prepared.Request.NewAlbumDraftId), token);
        if (!StringComparer.Ordinal.Equals(prepared.InventoryFingerprint,
            await ImportInventorySnapshotReader.ReadAsync(context, prepared.InventoryPaths, [], [], token)))
            throw new DbUpdateConcurrencyException("The probe attachment or image inventory changed after preparation.");
    }

    internal async Task CompletePreparedFileFactsAsync(IReadOnlyList<PreparedProbeWrite> input,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var batch = input.ToArray();
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before refreshing file facts.");
        var seen = new HashSet<Guid>();
        var leases = new List<IDisposable>();
        try
        {
            foreach (var prepared in batch)
            {
                ArgumentNullException.ThrowIfNull(prepared);
                leases.Add(prepared.Acquire());
                if (!seen.Add(prepared.Confirmation.Selection.FileId))
                    throw new ArgumentException("A physical file can only be refreshed once in a batch.", nameof(input));
                if (prepared.Request.Media is not null || prepared.Request.ArtworkFiles.Count != 0 ||
                    prepared.Request.ExistingAlbumId is not null || prepared.Request.NewAlbumDraftId is not null ||
                    prepared.Request.MediaItemId is not { } itemId || itemId == Guid.Empty)
                    throw new ArgumentException("A file-facts batch must contain only confirmed technical updates.", nameof(input));
            }
            if (batch.Length == 0) return;
            context.ChangeTracker.Clear();
            await using var owned = context.Database.CurrentTransaction is null
                ? await context.Database.BeginTransactionAsync(token) : null;
            var transaction = owned ?? context.Database.CurrentTransaction!;
            var savepoint = "prepared_file_facts_" + Guid.NewGuid().ToString("N");
            if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
            try
            {
                // Confirm the entire original batch before any write. Later technical
                // writes may change shared attachment inventory within this transaction.
                foreach (var prepared in batch)
                {
                    await ValidatePreparedProbeForCommitAsync(prepared, token);
                    if (!await context.VersionParts.AnyAsync(x => x.FileId == prepared.Confirmation.Selection.FileId &&
                        x.Version.ItemId == prepared.Request.MediaItemId, token))
                        throw new InvalidOperationException("The confirmed file is not attached to the selected media item.");
                }
                foreach (var prepared in batch)
                {
                    await CompleteProbeCoreAsync(prepared.Confirmation.Selection.FileId, prepared.Request, token);
                    context.ChangeTracker.Clear();
                }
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
        finally { foreach (var lease in leases) lease.Dispose(); }
    }

    private void ValidateProbeResources(MediaProbeRequest request)
    {
        foreach (var image in request.ArtworkFiles)
        {
            if (image.IsDerived)
            {
                if (image.PreparedDerivedObservation is null)
                    throw new InvalidOperationException("Prepare derived probe image facts before committing.");
            }
            else
            {
                if (image.PreparedAsset?.ReadLease?.CanRead != true)
                    throw new ObjectDisposedException(nameof(PreparedArtworkAsset), "A formal probe image requires an active prepared lease.");
                var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
                var expectedPath = new ArtworkAssetStore(context).ResolvePath(image.PreparedAsset.RelativePath);
                if (!comparer.Equals(expectedPath, image.PreparedAsset.AbsolutePath) ||
                    !comparer.Equals(expectedPath, image.PreparedAsset.ReadLease.Name))
                    throw new InvalidOperationException("The prepared probe image belongs to another asset store.");
            }
        }
    }

    private async Task<MediaItem> CompleteProbeCoreAsync(Guid mediaFileId, MediaProbeRequest request,
        CancellationToken cancellationToken)
    {
        var file = await context.MediaFiles
            .Include(entity => entity.MediaStreams)
            .Include(entity => entity.MetadataSnapshot)
            .Include(entity => entity.AttachmentLinks)
            .FirstOrDefaultAsync(entity => entity.Id == mediaFileId, cancellationToken)
            ?? throw new InvalidOperationException($"Media file '{mediaFileId}' does not exist.");
        var ownerIds = await context.VersionParts.Where(part => part.FileId == file.Id)
            .Select(part => part.Version.ItemId).Distinct().ToListAsync(cancellationToken);
        if (ownerIds.Count > 0 && request.MediaItemId is { } selectedOwner && !ownerIds.Contains(selectedOwner))
            throw new InvalidOperationException("The selected media item does not own a version of this file.");
        Guid? targetId = ownerIds.Count switch
        {
            0 => null,
            1 => ownerIds[0],
            _ when request.MediaItemId is { } requested && ownerIds.Contains(requested) => requested,
            _ => throw new InvalidOperationException("Select an owning media item before probing a shared file.")
        };
        var currentItem = targetId is { } ownerId
            ? await context.MediaItems.Include(value => value.Images).ThenInclude(image => image.MediaFile)
                .Include(value => value.Artwork).ThenInclude(image => image.Asset)
                .Include(value => value.MetadataFieldLocks).Include(value => value.MetadataFieldSources)
                .SingleAsync(value => value.Id == ownerId, cancellationToken)
            : null;
        var item = MediaItemFactory.CreateFromProbe(request, currentItem);

        var observed = item.Versions.SelectMany(version => version.Parts).Select(part => part.File).FirstOrDefault()
            ?? throw new ArgumentException("Probed media must contain a playable file.", nameof(item));
        if (!string.Equals(file.NormalizedPath, observed.NormalizedPath, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The probe result does not belong to the discovered file.");
        }

        // Discovery records where a physical file was observed. Formal inclusion is
        // an explicit operation and does not constrain a newly probed work's category.

        var attachmentPaths = observed.AttachmentLinks.Select(link => link.AttachmentFile.NormalizedPath).Distinct().ToArray();
        var knownAttachments = new Dictionary<string, MediaFile>(StringComparer.Ordinal);
        foreach (var batch in attachmentPaths.Chunk(PathLookupBatchSize))
            foreach (var existing in await FileLocationLookup.Files(context, batch).ToListAsync(cancellationToken))
                knownAttachments.Add(existing.NormalizedPath, existing);
        foreach (var link in observed.AttachmentLinks.ToArray())
        {
            if (!knownAttachments.TryGetValue(link.AttachmentFile.NormalizedPath, out var existing)) continue;
            if (file.AttachmentLinks.Any(value => value.AttachmentFileId == existing.Id && value.Role == link.Role))
            {
                observed.AttachmentLinks.Remove(link);
                continue;
            }
            if (await context.VersionParts.AnyAsync(part => part.FileId == existing.Id, cancellationToken))
                throw new InvalidOperationException("A playable part cannot be registered as a probing attachment.");
            link.AttachmentFile = existing;
            link.AttachmentFileId = existing.Id;
        }

        var targetItem = currentItem;
        var createsMedia = targetItem is null;
        if (targetItem is not null && targetItem.Kind != item.Kind)
        {
            throw new InvalidOperationException("The probed media category does not match the provisional media.");
        }
        if (targetItem is null)
        {
            targetItem = item;
            foreach (var image in targetItem.Artwork)
                image.Asset = await new ArtworkAssetStore(context).ResolveAsync(image.Asset, cancellationToken);
            await ProbeDerivedArtworkPreparation.ResolveImagesAsync(context, targetItem, cancellationToken);
            context.MediaItems.Add(targetItem);
        }
        else if (request.Media is not null &&
                 targetItem.IdentificationStatus == MediaIdentificationStatus.Provisional)
        {
            ApplyProbedSemanticData(targetItem, item);
        }

        var createdAlbumLibraries = new Dictionary<Guid, long>();
        if (targetItem is Koukei.Data.Entities.Audio.Music.Music music)
        {
            if (request.NewAlbumDraftId is { } draft &&
                !await context.MusicAlbums.AnyAsync(value => value.Id == draft, cancellationToken))
                createdAlbumLibraries = await context.LibraryMemberships.AsNoTracking()
                    .Where(link => link.ItemId == music.Id)
                    .Select(link => new { link.LibraryId, link.Library.Revision })
                    .ToDictionaryAsync(link => link.LibraryId, link => link.Revision, cancellationToken);
            await MusicAlbumRules.AssignAsync(context, music, request.ExistingAlbumId ??
                (request.NewAlbumDraftId is null ? (music.Membership == null ? (Guid?)null : music.Membership.ParentId) : null), request.NewAlbumDraftId, request.NewAlbumName, cancellationToken);
        }

        if (!ReferenceEquals(targetItem, item))
        {
            await CopyProbedArtworkAsync(targetItem, item, cancellationToken);
        }

        file.Container = observed.Container;
        file.MimeType = observed.MimeType;
        file.FileSize = observed.FileSize ?? file.FileSize;
        file.FileCreatedAt = observed.FileCreatedAt ?? file.FileCreatedAt;
        file.FileModifiedAt = observed.FileModifiedAt ?? file.FileModifiedAt;
        file.Hash = observed.Hash;
        file.ProbeStatus = MediaFileProbeStatus.Succeeded;
        file.LastProbeAt = DateTimeOffset.UtcNow;
        file.ProbeError = null;
        file.ProbeErrorCode = null;
        file.ProbeEvidenceJson = null;
        context.MediaStreams.RemoveRange(file.MediaStreams);
        file.MediaStreams.Clear();
        foreach (var stream in observed.MediaStreams)
        {
            stream.MediaFile = file;
            stream.MediaFileId = file.Id;
            file.MediaStreams.Add(stream);
        }
        observed.MediaStreams.Clear();
        MediaProbeSnapshot.Capture(file, request.Media);

        foreach (var part in targetItem.Versions.SelectMany(version => version.Parts).Where(part => part.FileId == observed.Id))
        {
            part.File = file;
            part.FileId = file.Id;
        }
        
        // A technical re-probe is not a new identification or an organization decision.
        if (currentItem is null || request.Media is not null)
        {
            targetItem.IdentificationStatus = MediaIdentificationStatus.Identified;
            if (targetItem.OrganizationStatus != MediaOrganizationStatus.UserResolved)
                targetItem.OrganizationStatus = MediaItemFactory.GetInitialOrganizationStatus(targetItem.Kind);
        }
        var targetParts = targetItem.Versions.SelectMany(version => version.Parts)
            .Where(part => part.FileId == file.Id).ToArray();
        if (targetParts.Length == 0)
        {
            targetParts = [targetItem.ConfigureFileVersion(file.Id, null, null, null)];
            createsMedia = true;
        }
        if (createsMedia)
            foreach (var part in targetParts)
            {
                part.AssociationSource = MediaFileAssociationSource.Scan;
                part.AssociationConfidence = MediaOrganizationConfidence.Exact;
            }
        foreach (var link in observed.AttachmentLinks.ToArray())
        {
            observed.AttachmentLinks.Remove(link);
            link.OwnerFile = file; link.OwnerFileId = file.Id;
            file.AttachmentLinks.Add(link);
            // Register the detached probe graph before SaveChanges prepares new file locations.
            context.FileAttachments.Add(link);
        }

        // The probe request is materialized as a detached graph. Once its facts
        // have been copied, never let EF insert the temporary playable file next
        // to the already registered MediaFile with the same normalized path.
        if (context.Entry(observed).State != EntityState.Detached)
        {
            context.Entry(observed).State = EntityState.Detached;
        }

        await context.SaveChangesAsync(cancellationToken);
        var savedAt = DateTimeOffset.UtcNow;
        foreach (var library in createdAlbumLibraries)
            if (await context.MediaLibraries.Where(value => value.Id == library.Key && value.Revision == library.Value)
                .ExecuteUpdateAsync(setters => setters.SetProperty(value => value.Revision, value => value.Revision + 1)
                    .SetProperty(value => value.DateLastSaved, savedAt), cancellationToken) != 1)
                throw new DbUpdateConcurrencyException("The album inclusion library changed during the probe.");
        return targetItem;
    }

    internal async Task<FileRegistrationConfirmation> ReadFileRegistrationConfirmationAsync(Guid mediaItemId,
        string path, long expectedRevision, MediaFileAttachOptions options, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ValidateAttachOptions(options);
        var frozen = new MediaFileAttachOptions
        {
            OwnerFileId = options.OwnerFileId, VersionId = options.VersionId, Role = options.Role,
            VersionLabel = options.VersionLabel, EditionName = options.EditionName, PartIndex = options.PartIndex,
            Source = options.Source, Confidence = options.Confidence
        };
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before confirming file registration.");
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var revision = await context.MediaItems.AsNoTracking().Where(x => x.Id == mediaItemId).Select(x => (long?)x.Revision).SingleOrDefaultAsync(token)
            ?? throw new KeyNotFoundException("The media item no longer exists.");
        if (revision != expectedRevision) throw new DbUpdateConcurrencyException("The media item changed before file registration was confirmed.");
        var ownerIds = await context.VersionParts.AsNoTracking().Where(x => x.Version.ItemId == mediaItemId)
            .Select(x => x.FileId).Distinct().ToArrayAsync(token);
        FileAttachmentState? attachments = null;
        if (frozen.Role != MediaFileRole.Playable && !(frozen.Role == MediaFileRole.Metadata && frozen.OwnerFileId is null && ownerIds.Length == 0))
        {
            var ownerId = frozen.OwnerFileId ?? (ownerIds.Length == 1 ? ownerIds[0]
                : throw new InvalidOperationException("Select the physical owner file explicitly for this attachment."));
            if (!ownerIds.Contains(ownerId)) throw new InvalidOperationException("The owner file is not attached to this media item.");
            attachments = await new FileAttachmentStore(context).ReadAsync(ownerId, token);
        }
        var target = await new ProbeConfirmationService(context).ReadImportAsync(new(path, mediaItemId), token);
        var result = new FileRegistrationConfirmation(mediaItemId, expectedRevision, target, frozen, attachments);
        if (owned is not null) await owned.CommitAsync(token);
        return result;
    }

    private async Task ValidateFileRegistrationAsync(FileRegistrationConfirmation original, CancellationToken token)
    {
        await new ProbeConfirmationService(context).ValidateImportAsync(original.Target,
            new(original.Target.Selection.Path, original.ItemId), token);
        var revision = await context.MediaItems.AsNoTracking().Where(x => x.Id == original.ItemId)
            .Select(x => (long?)x.Revision).SingleOrDefaultAsync(token);
        if (revision != original.ExpectedRevision) throw new DbUpdateConcurrencyException("The media item changed before registration.");
        if (original.Attachments is { } attachments)
            await new ProbeConfirmationService(context).ValidateAsync(attachments.Confirmation, attachments.Confirmation.Selection, token);
    }

    internal async Task<PreparedFileRegistration> PrepareFileRegistrationAsync(FileRegistrationConfirmation original,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before preparing file registration.");
        if (context.Database.CurrentTransaction is not null) throw new InvalidOperationException("Prepare registration before opening the write transaction.");
        await using (var snapshot = await context.Database.BeginTransactionAsync(token))
        {
            await ValidateFileRegistrationAsync(original, token);
            await snapshot.CommitAsync(token);
        }
        if (original.Attachments is { } attachments)
            return new(original, await new FileAttachmentStore(context).PrepareSidecarAsync(attachments,
                original.Options.Role, original.Target.Selection.Path, false, token), null, null);
        var info = new FileInfo(original.Target.Selection.Path);
        var exists = info.Exists;
        return new(original, null, exists ? info.Length : null, exists ? info.LastWriteTimeUtc : null);
    }

    internal Task<FileRegistrationResult> CompleteFileRegistrationAsync(PreparedFileRegistration prepared,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(prepared); prepared.ThrowIfDisposed();
        return WriteFileInventoryAsync(async () =>
        {
            var original = prepared.Original;
            await ValidateFileRegistrationAsync(original, token);
            if (prepared.Sidecar is { } sidecar)
            {
                var result = await new FileAttachmentStore(context).CompleteSidecarAsync(sidecar, token);
                var attachment = await context.MediaFiles.AsNoTracking().SingleAsync(x => x.Id == result.FileId, token);
                return new FileRegistrationResult(attachment, result.HasChanges);
            }
            var existing = await GetByPathAsync(original.Target.Selection.Path, false, token);
            var file = existing ?? await UpsertAsync(new UpsertMediaFileRequest
            {
                Path = original.Target.Selection.Path, FileSize = prepared.Length, FileModifiedAt = prepared.Modified,
                Availability = MediaFileAvailability.Available
            }, token);
            var revision = await AttachFileAsync(original.ItemId, file.Id, original.ExpectedRevision, original.Options, token);
            return new FileRegistrationResult(file, revision != original.ExpectedRevision);
        }, token);
    }

    public async Task<long> AttachFileAsync(
        Guid mediaItemId,
        Guid mediaFileId,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        return await AttachFileAsync(mediaItemId, mediaFileId, expectedRevision, new MediaFileAttachOptions(), cancellationToken);
    }

    public Task<long> AttachFileAsync(
        Guid mediaItemId,
        Guid mediaFileId,
        long expectedRevision,
        MediaFileAttachOptions options,
        CancellationToken cancellationToken = default)
    {
        ValidateAttachOptions(options);
        return WriteFileInventoryAsync(async () =>
        {
            var item = await context.MediaItems.Include(entity => entity.MetadataDocument).FirstOrDefaultAsync(entity => entity.Id == mediaItemId, cancellationToken)
                ?? throw new InvalidOperationException($"Media item '{mediaItemId}' does not exist.");
            if (item.Revision != expectedRevision || await context.MediaItems.AsNoTracking()
                .Where(entity => entity.Id == mediaItemId).Select(entity => entity.Revision)
                .SingleAsync(cancellationToken) != expectedRevision)
                throw new DbUpdateConcurrencyException("The media item changed before the file was attached.");
            var file = await context.MediaFiles
                .FirstOrDefaultAsync(entity => entity.Id == mediaFileId, cancellationToken)
                ?? throw new InvalidOperationException($"Media file '{mediaFileId}' does not exist.");
            if (options.Role == MediaFileRole.Playable)
            {
                // A physical file may participate in several works. Only the selected work's
                // version graph is edited; physical ownership and role are not rewritten.
                var versions = item.Versions.Where(value => value.Parts.Any(part => part.FileId == file.Id)).Take(2).ToArray();
                if (versions.Length > 1 && options.VersionId is null)
                    throw new InvalidOperationException("Select a version explicitly before editing a shared file's participation.");
                var version = options.VersionId is { } versionId
                    ? item.Versions.SingleOrDefault(value => value.Id == versionId)
                        ?? throw new InvalidOperationException("The selected version does not belong to this media item.")
                    : versions.SingleOrDefault();
                var part = item.ConfigureFileVersion(file.Id, options.VersionLabel ?? version?.Name,
                    options.EditionName ?? version?.Edition, options.PartIndex, options.VersionId);
                part.AssociationSource = options.Source;
                part.AssociationConfidence = options.Confidence;
                await context.SaveChangesAsync(cancellationToken);
                return item.Revision;
            }
            if (options.Role == MediaFileRole.Metadata && options.OwnerFileId is null && item.Versions.Count == 0)
            {
                if (await context.VersionParts.AnyAsync(part => part.FileId == file.Id, cancellationToken))
                    throw new ArgumentException("A playback file cannot be a metadata document.", nameof(mediaFileId));
                item.MetadataDocument ??= new MediaMetadataDocument { ItemId = item.Id };
                item.MetadataDocument.FileId = file.Id;
                item.MetadataDocument.File = file;
                await context.SaveChangesAsync(cancellationToken);
                return item.Revision;
            }
            var ownerIds = item.Versions.SelectMany(version => version.Parts).Select(part => part.FileId).Distinct().ToArray();
            var ownerId = options.OwnerFileId ?? (ownerIds.Length == 1 ? ownerIds[0]
                : throw new InvalidOperationException("Select the physical owner file explicitly for this attachment."));
            if (!ownerIds.Contains(ownerId))
                throw new InvalidOperationException("The owner file is not attached to this media item.");
            var attachments = new FileAttachmentStore(context);
            var state = await attachments.ReadAsync(ownerId, cancellationToken);
            if (!state.MediaRevisions.TryGetValue(mediaItemId, out var currentRevision) || currentRevision != expectedRevision)
                throw new DbUpdateConcurrencyException("The media item changed before the attachment was saved.");
            var values = state.Attachments.ToList();
            if (!values.Any(link => link.AttachmentFileId == file.Id && link.Role == options.Role))
                values.Add(new(Guid.NewGuid(), file.Id, options.Role,
                    values.Count == 0 ? 0 : checked(values.Max(link => link.SortOrder) + 1)));
            await attachments.SaveAsync(ownerId, values, state.MediaRevisions, cancellationToken);
            return await context.MediaItems.AsNoTracking().Where(value => value.Id == mediaItemId)
                .Select(value => value.Revision).SingleAsync(cancellationToken);
        }, cancellationToken);
    }

    private static void ValidateAttachOptions(MediaFileAttachOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Role == MediaFileRole.Artwork) throw new ArgumentException("Use artwork metadata editing for images.", nameof(options));
        if (options.OwnerFileId == Guid.Empty || (options.Role == MediaFileRole.Playable && options.OwnerFileId is not null))
            throw new ArgumentException("An owner file is only valid for sidecar attachments.", nameof(options));
        if (!Enum.IsDefined(options.Role)) throw new ArgumentOutOfRangeException(nameof(options.Role));
        if (!Enum.IsDefined(options.Source)) throw new ArgumentOutOfRangeException(nameof(options.Source));
        if (!Enum.IsDefined(options.Confidence)) throw new ArgumentOutOfRangeException(nameof(options.Confidence));
        if (options.PartIndex < 0) throw new ArgumentOutOfRangeException(nameof(options.PartIndex));
        if (options.VersionId == Guid.Empty) throw new ArgumentException("A non-empty version identity is required.", nameof(options));
        if (options.Role != MediaFileRole.Playable &&
            (options.VersionId is not null || options.PartIndex is not null || options.VersionLabel is not null || options.EditionName is not null))
            throw new ArgumentException("Version options require a playable file participation.", nameof(options));
    }

    public Task<long> DetachFileAsync(Guid mediaItemId, Guid mediaFileId, long expectedRevision,
        CancellationToken cancellationToken = default) =>
        DetachFileCoreAsync(mediaItemId, mediaFileId, null, expectedRevision, cancellationToken);

    public Task<long> DetachVersionPartAsync(Guid mediaItemId, Guid mediaFileId, Guid partId,
        long expectedRevision, CancellationToken cancellationToken = default) =>
        DetachFileCoreAsync(mediaItemId, mediaFileId, partId, expectedRevision, cancellationToken);

    private Task<long> DetachFileCoreAsync(Guid mediaItemId, Guid mediaFileId, Guid? partId,
        long expectedRevision, CancellationToken cancellationToken)
    {
        return WriteFileInventoryAsync(async () =>
        {
            var item = await context.MediaItems.Include(entity => entity.MetadataDocument).SingleOrDefaultAsync(entity => entity.Id == mediaItemId, cancellationToken)
                ?? throw new InvalidOperationException($"Media item '{mediaItemId}' does not exist.");
            if (item.Revision != expectedRevision)
                throw new DbUpdateConcurrencyException("The media item changed before the file was detached.");
            var file = await context.MediaFiles.SingleOrDefaultAsync(entity => entity.Id == mediaFileId, cancellationToken)
                ?? throw new InvalidOperationException($"Media file '{mediaFileId}' does not exist.");
            if (partId is null && item.MetadataDocument?.FileId == mediaFileId)
            {
                context.MediaMetadataDocuments.Remove(item.MetadataDocument);
                await context.SaveChangesAsync(cancellationToken);
                return item.Revision;
            }
            if (!item.Versions.Any(version => version.Parts.Any(part => part.FileId == mediaFileId)))
                throw new InvalidOperationException("The file is not attached to this media item.");
            if (partId is { } selectedId)
            {
                var part = item.Versions.SelectMany(version => version.Parts)
                    .SingleOrDefault(value => value.Id == selectedId && value.FileId == mediaFileId)
                    ?? throw new InvalidOperationException("The selected part does not belong to this media item and file.");
                var version = item.Versions.Single(value => value.Parts.Contains(part));
                version.Parts.Remove(part);
                if (version.Parts.Count == 0) item.Versions.Remove(version);
            }
            else item.RemoveVersionFile(file.Id);
            context.Entry(item).Property(value => value.Revision).IsModified = true;
            await context.SaveChangesAsync(cancellationToken);
            return item.Revision;
        }, cancellationToken);
    }

    public Task<long> SetDefaultVersionAsync(
        Guid mediaItemId,
        Guid versionId,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        return WriteFileInventoryAsync(async () =>
        {
            var revision = await context.MediaItems.AsNoTracking().Where(item => item.Id == mediaItemId)
                .Select(item => (long?)item.Revision).SingleOrDefaultAsync(cancellationToken)
                ?? throw new KeyNotFoundException("The media item no longer exists.");
            if (revision != expectedRevision)
                throw new DbUpdateConcurrencyException("The media item changed after it was read.");
            var item = await context.MediaItems.SingleAsync(entity => entity.Id == mediaItemId, cancellationToken);
            if (item.Revision != expectedRevision)
                throw new DbUpdateConcurrencyException("The tracked media item must be refreshed before editing.");
            var selected = item.Versions.SingleOrDefault(version => version.Id == versionId)
                ?? throw new InvalidOperationException("The version does not belong to this media item.");
            if (selected.Parts.Count == 0)
                throw new InvalidOperationException("An empty version cannot be the default.");
            if (!selected.IsDefault)
            {
                context.Entry(item).Property(value => value.Revision).OriginalValue = expectedRevision;
                foreach (var version in item.Versions) version.IsDefault = version.Id == versionId;
                await context.SaveChangesAsync(cancellationToken);
            }
            return item.Revision;
        }, cancellationToken);
    }
    /// <summary>
    /// Moves every version of <paramref name="sourceItemId"/> into <paramref name="targetItemId"/>, keeping the
    /// target's default. The emptied source item is left for the caller to remove; no file record changes.
    /// </summary>
    public Task<long> MergeVersionsAsync(
        Guid targetItemId,
        long expectedTargetRevision,
        Guid sourceItemId,
        long expectedSourceRevision,
        CancellationToken cancellationToken = default)
    {
        if (targetItemId == sourceItemId) throw new InvalidOperationException("A media item cannot be merged into itself.");
        return WriteFileInventoryAsync(async () =>
        {
            var target = await context.MediaItems.SingleOrDefaultAsync(entity => entity.Id == targetItemId, cancellationToken)
                ?? throw new KeyNotFoundException("The media item no longer exists.");
            var source = await context.MediaItems.SingleOrDefaultAsync(entity => entity.Id == sourceItemId, cancellationToken)
                ?? throw new KeyNotFoundException("The media item to merge no longer exists.");
            if (target.Revision != expectedTargetRevision || source.Revision != expectedSourceRevision)
                throw new DbUpdateConcurrencyException("The media items changed after they were read.");
            if (target.PrimaryCategory != source.PrimaryCategory || target.ContentForm != source.ContentForm)
                throw new InvalidOperationException("Only media of the same type can be merged as versions.");
            if (source.Versions.Count == 0)
                throw new InvalidOperationException("The media item to merge has no files.");
            var hasDefault = target.Versions.Any(version => version.IsDefault);
            foreach (var version in source.Versions.ToArray())
            {
                // An unnamed version keeps the merged item's name, so the two stay distinguishable.
                version.Name ??= source.Name;
                version.IsDefault = !hasDefault && version.IsDefault;
                hasDefault |= version.IsDefault;
                version.ItemId = target.Id;
                version.Item = target;
                source.Versions.Remove(version);
                target.Versions.Add(version);
            }
            context.Entry(target).Property(value => value.Revision).OriginalValue = expectedTargetRevision;
            context.Entry(source).Property(value => value.Revision).OriginalValue = expectedSourceRevision;
            target.DateLastSaved = source.DateLastSaved = DateTimeOffset.UtcNow;
            await context.SaveChangesAsync(cancellationToken);
            return target.Revision;
        }, cancellationToken);
    }

    /// <summary>
    /// Moves one version of an item with several versions into a new item of the same type, grouping and
    /// libraries, named like the original. Returns the new item's ID; no file record changes.
    /// </summary>
    public Task<Guid> SplitVersionAsync(
        Guid mediaItemId,
        Guid versionId,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        return WriteFileInventoryAsync(async () =>
        {
            var source = await context.MediaItems.Include(item => item.LibraryMemberships)
                .SingleOrDefaultAsync(entity => entity.Id == mediaItemId, cancellationToken)
                ?? throw new KeyNotFoundException("The media item no longer exists.");
            if (source.Revision != expectedRevision)
                throw new DbUpdateConcurrencyException("The media item changed after it was read.");
            var version = source.Versions.SingleOrDefault(value => value.Id == versionId)
                ?? throw new InvalidOperationException("The version does not belong to this media item.");
            if (source.Versions.Count < 2)
                throw new InvalidOperationException("The only version of a media item cannot be split off.");

            // Same concrete type and scalar values (numbers, year, title); identity, history and links start fresh.
            var values = context.Entry(source).CurrentValues.Clone();
            var split = (MediaItem)values.ToObject();
            split.Id = Guid.NewGuid();
            split.Revision = 0;
            split.DateCreated = DateTimeOffset.UtcNow;
            split.DateLastSaved = null;
            split.DateLastRefreshed = null;
            // A named version names the new item, so the two can be told apart in every list.
            var label = version.Name ?? version.Edition;
            split.Disambiguation = label ?? source.Disambiguation;
            if (!string.IsNullOrWhiteSpace(label))
            {
                split.Name = label.Contains(source.Name, StringComparison.OrdinalIgnoreCase) ? label : $"{source.Name} ({label})";
                split.SortName = split.Name;
            }
            split.SetParentId(source.Membership?.ParentId);
            foreach (var library in source.LibraryMemberships)
                split.LibraryMemberships.Add(new LibraryMembership { LibraryId = library.LibraryId, ItemId = split.Id });
            context.MediaItems.Add(split);

            source.Versions.Remove(version);
            version.ItemId = split.Id;
            version.Item = split;
            split.Versions.Add(version);
            if (version.IsDefault) source.Versions.OrderBy(value => value.Name).First().IsDefault = true;
            version.IsDefault = true;
            context.Entry(source).Property(value => value.Revision).OriginalValue = expectedRevision;
            source.DateLastSaved = DateTimeOffset.UtcNow;
            await context.SaveChangesAsync(cancellationToken);
            return split.Id;
        }, cancellationToken);
    }

    public async Task<MediaFile?> SelectPlaybackFileAsync(
        Guid mediaItemId,
        CancellationToken cancellationToken = default)
    {
        var item = await context.MediaItems.AsNoTracking()
            .FirstOrDefaultAsync(entity => entity.Id == mediaItemId, cancellationToken);
        if (item is null) return null;

        var files = await context.MediaFiles.AsNoTracking()
            .Include(file => file.MediaStreams)
            .Where(file => file.VersionParts.Any(part => part.Version.ItemId == mediaItemId) &&
                (file.Availability == MediaFileAvailability.Available || file.Availability == MediaFileAvailability.Unmanaged))
            .ToListAsync(cancellationToken);
        var preferred = files.FirstOrDefault(file => file.Id == (item.GetPlaybackPart()?.FileId ?? item.GetDefaultFileId()));
        if (preferred is not null) return preferred;

        return IsVideo(item.Kind)
            ? files.OrderByDescending(VideoPixels)
                .ThenByDescending(TotalBitRate)
                .ThenBy(file => file.DateDiscovered)
                .ThenBy(file => file.Id)
                .FirstOrDefault()
            : files.OrderByDescending(IsLossless)
                .ThenByDescending(AudioBitDepth)
                .ThenByDescending(AudioSampleRate)
                .ThenByDescending(TotalBitRate)
                .ThenBy(file => file.DateDiscovered)
                .ThenBy(file => file.Id)
                .FirstOrDefault();
    }

    public Task<bool> SetAvailabilityAsync(
        IReadOnlyCollection<Guid> mediaFileIds, MediaFileAvailability availability,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaFileIds);
        if (!Enum.IsDefined(availability)) throw new ArgumentOutOfRangeException(nameof(availability));
        var frozen = mediaFileIds.ToArray();
        return WriteFileInventoryAsync(async () =>
        {
            var files = await LoadBatchFilesAsync(frozen, cancellationToken);
            foreach (var file in files)
            {
                file.Availability = availability;
                file.MissingSince = availability == MediaFileAvailability.Missing
                    ? file.MissingSince ?? DateTimeOffset.UtcNow : null;
            }
            if (!context.HasPendingChanges) return false;
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Points a missing file at its new location. The record, its relations and its history stay; the
    /// content revision moves forward because the bytes may differ, so the file is analysed again.
    /// </summary>
    public Task RelocateAsync(Guid mediaFileId, string newPath, CancellationToken cancellationToken = default)
    {
        if (mediaFileId == Guid.Empty) throw new ArgumentException("A file identity is required.", nameof(mediaFileId));
        ArgumentException.ThrowIfNullOrWhiteSpace(newPath);
        var fullPath = System.IO.Path.GetFullPath(newPath.Trim());
        return WriteFileInventoryAsync(async () =>
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists) throw new FileNotFoundException("The selected file does not exist.", fullPath);
            if (await FileLocationLookup.Files(context, [fullPath]).AnyAsync(file => file.Id != mediaFileId, cancellationToken))
                throw new InvalidOperationException("Another library file already uses this path.");
            var file = await context.MediaFiles.SingleOrDefaultAsync(value => value.Id == mediaFileId, cancellationToken)
                ?? throw new KeyNotFoundException("The file no longer exists.");
            file.Path = fullPath;
            file.FileName = info.Name;
            file.Extension = info.Extension;
            file.FileSize = info.Length;
            file.FileModifiedAt = info.LastWriteTimeUtc;
            file.Availability = MediaFileAvailability.Available;
            file.MissingSince = null;
            file.ProbeStatus = MediaFileProbeStatus.Pending;
            file.ContentRevision++;
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }

    public Task<bool> RetryProbesAsync(IReadOnlyCollection<Guid> mediaFileIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaFileIds);
        var frozen = mediaFileIds.ToArray();
        return WriteFileInventoryAsync(async () =>
        {
            var files = await LoadBatchFilesAsync(frozen, cancellationToken);
            foreach (var file in files)
            {
                file.ProbeStatus = MediaFileProbeStatus.Pending;
                file.ProbeError = null;
                file.ProbeErrorCode = null;
                file.ProbeEvidenceJson = null;
            }
            if (!context.HasPendingChanges) return false;
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }

    private async Task<List<MediaFile>> LoadBatchFilesAsync(IReadOnlyCollection<Guid> ids, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0 || ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Count)
            throw new ArgumentException("Distinct, non-empty file ids are required.", nameof(ids));
        var files = new List<MediaFile>(ids.Count);
        foreach (var batch in ids.Chunk(400))
            files.AddRange(await context.MediaFiles.IgnoreAutoIncludes().Include(file => file.StorageRoot).Where(file => batch.Contains(file.Id)).ToListAsync(token));
        if (files.Count != ids.Count)
            throw new InvalidOperationException("One or more selected files no longer exist.");
        return files;
    }

    public async Task SetAvailabilityAsync(
        Guid mediaFileId,
        MediaFileAvailability availability,
        DateTimeOffset? missingSince = null,
        CancellationToken cancellationToken = default)
    {
        await WriteFileInventoryAsync(async () =>
        {
            var file = await context.MediaFiles.FirstOrDefaultAsync(entity => entity.Id == mediaFileId, cancellationToken)
                ?? throw new InvalidOperationException($"Media file '{mediaFileId}' does not exist.");
            file.Availability = availability;
            file.MissingSince = availability == MediaFileAvailability.Missing
                ? missingSince ?? file.MissingSince ?? DateTimeOffset.UtcNow
                : null;
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }

    public async Task SetProbeStatusAsync(
        Guid mediaFileId,
        MediaFileProbeStatus status,
        string? errorMessage = null,
        CancellationToken cancellationToken = default)
    {
        await WriteFileInventoryAsync(async () =>
        {
            if (status == MediaFileProbeStatus.Unknown)
            {
                throw new ArgumentOutOfRangeException(nameof(status), "A persisted probe status must be explicit.");
            }

            var file = await context.MediaFiles.FirstOrDefaultAsync(
                entity => entity.Id == mediaFileId,
                cancellationToken)
                ?? throw new InvalidOperationException($"Media file '{mediaFileId}' does not exist.");
            file.ProbeStatus = status;
            file.LastProbeAt = status == MediaFileProbeStatus.Pending ? file.LastProbeAt : DateTimeOffset.UtcNow;
            file.ProbeError = status is MediaFileProbeStatus.Failed or MediaFileProbeStatus.Unsupported
                ? NormalizeOptional(errorMessage) ?? "Media probing failed."
                : null;
            file.ProbeErrorCode = status switch
            {
                MediaFileProbeStatus.Failed => "probe.failed",
                MediaFileProbeStatus.Unsupported => "probe.unsupported",
                _ => null
            };
            file.ProbeEvidenceJson = file.ProbeError is null
                ? null
                : JsonSerializer.Serialize(new { message = file.ProbeError });
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }

    public async Task PromoteMetadataAsync(
        Guid mediaFileId,
        PromoteFileMetadataRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SourceKind is not MetadataSourceKind.EmbeddedTag and not MetadataSourceKind.FileName)
        {
            throw new ArgumentException("File metadata can only be promoted from embedded tags or a file name.", nameof(request));
        }

        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before promoting metadata.");
        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
        try
        {
            var item = await context.MediaItems
                .Include(value => value.MetadataFieldLocks).Include(value => value.MetadataFieldSources)
                .SingleOrDefaultAsync(value => value.Id == request.MediaItemId &&
                    value.Versions.Any(version => version.Parts.Any(part => part.FileId == mediaFileId)), cancellationToken)
                ?? throw new InvalidOperationException("The file is not part of the selected media item.");
            if (item.Revision != request.ExpectedRevision)
                throw new DbUpdateConcurrencyException("The media item changed before file metadata was applied.");

            ApplyText(MetadataField.Name, request.Name, () => item.Name, value => item.Name = value, request, item);
            ApplyText(MetadataField.SortName, request.SortName, () => item.SortName, value => item.SortName = value, request, item);
            ApplyText(MetadataField.OriginalTitle, request.OriginalTitle, () => item.OriginalTitle, value => item.OriginalTitle = value, request, item);
            ApplyText(MetadataField.Overview, request.Overview, () => item.Overview, value => item.Overview = value, request, item);
            if (item is Audio audio)
            {
                ApplyText(MetadataField.Album, request.Album, () => audio.AlbumTitle, value => audio.AlbumTitle = value, request, item);
            }
            ApplyValue(MetadataField.ProductionYear, request.ProductionYear, item.ProductionYear, value => item.ProductionYear = value, request, item);
            ApplyValue(MetadataField.IndexNumber, request.IndexNumber, item.IndexNumber, value => item.IndexNumber = value, request, item);
            ApplyValue(MetadataField.ParentIndexNumber, request.ParentIndexNumber, item.ParentIndexNumber, value => item.ParentIndexNumber = value, request, item);
            if (context.HasPendingChanges) context.Entry(item).Property(value => value.Revision).IsModified = true;
            await context.SaveChangesAsync(cancellationToken);
            if (owned is not null) await owned.CommitAsync(cancellationToken);
        }
        catch
        {
            if (owned is not null) await owned.RollbackAsync(CancellationToken.None);
            context.ChangeTracker.Clear();
            throw;
        }
    }

    private static IQueryable<MediaFile> ApplyQuery(IQueryable<MediaFile> files, MediaFileQuery query)
    {
        if (query.MediaLibraryId is { } libraryId) files = files.Where(file => file.Discovery!.LibraryId == libraryId);
        if (query.LibraryRootId is { } rootId) files = files.Where(file => file.Discovery!.RootId == rootId);
        if (query.MediaItemId is { } itemId) files = files.Where(file =>
            file.LinkedImages.Any(image => image.ItemId == itemId) ||
            file.MetadataDocuments.Any(document => document.ItemId == itemId) ||
            file.VersionParts.Any(part => part.Version.ItemId == itemId) ||
            file.AttachedToFiles.Any(link => link.OwnerFile.VersionParts.Any(part => part.Version.ItemId == itemId)));
        if (query.Role is { } role)
        {
            var ownerId = query.MediaItemId;
            files = role switch
            {
                MediaFileRole.Playable => files.Where(file => file.VersionParts.Any(part =>
                    ownerId == null || part.Version.ItemId == ownerId)),
                MediaFileRole.Metadata => files.Where(file =>
                    file.MetadataDocuments.Any(document => ownerId == null || document.ItemId == ownerId) ||
                    file.AttachedToFiles.Any(link => link.Role == role && (ownerId == null || link.OwnerFile.VersionParts.Any(part => part.Version.ItemId == ownerId)))),
                MediaFileRole.Artwork => files.Where(file => file.LinkedImages.Any(image => ownerId == null || image.ItemId == ownerId)),
                _ => files.Where(file => file.AttachedToFiles.Any(link => link.Role == role &&
                    (ownerId == null || link.OwnerFile.VersionParts.Any(part => part.Version.ItemId == ownerId))))
            };
        }
        if (query.Availability is { } availability) files = files.Where(file => file.Availability == availability);
        else files = files.Where(file => file.Availability != MediaFileAvailability.Excluded);
        if (!string.IsNullOrWhiteSpace(query.SearchText))
        {
            var pattern = "%" + query.SearchText.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            files = files.Where(file => EF.Functions.Like(file.FileName, pattern, "\\") || EF.Functions.Like(file.RelativePath, pattern, "\\"));
        }
        if (query.NeedsManagement) files = files.Where(file =>
            file.Availability == MediaFileAvailability.Missing ||
            file.ProbeStatus != MediaFileProbeStatus.Pending &&
            (file.ProbeStatus == MediaFileProbeStatus.Failed || file.ProbeStatus == MediaFileProbeStatus.Unsupported ||
                (!file.VersionParts.Any() && !file.AttachedToFiles.Any() && !file.MetadataDocuments.Any() && !file.LinkedImages.Any())));
        if (query.ProbeStatus is { } probeStatus) files = files.Where(file => file.ProbeStatus == probeStatus);
        if (query.OnlyUnassigned) files = files.Where(file => !file.VersionParts.Any() && !file.AttachedToFiles.Any() && !file.MetadataDocuments.Any() && !file.LinkedImages.Any());
        if (query.NeedsAttention) files = files.Where(file =>
            file.ProbeStatus != MediaFileProbeStatus.Pending && file.Availability != MediaFileAvailability.Excluded &&
            (file.ProbeStatus == MediaFileProbeStatus.Failed || file.ProbeStatus == MediaFileProbeStatus.Unsupported ||
                (!file.VersionParts.Any() && !file.AttachedToFiles.Any() && !file.MetadataDocuments.Any() && !file.LinkedImages.Any())));
        return files;
    }

    private static IQueryable<MediaFile> IncludeDetails(IQueryable<MediaFile> files) => files
        .Include(file => file.MediaStreams)
        .Include(file => file.MetadataSnapshot)
        .Include(file => file.AttachmentLinks).ThenInclude(link => link.AttachmentFile)
        .Include(file => file.Discovery!).ThenInclude(state => state.Root);

    private static void AttachToItem(MediaItem item, MediaFile file, MediaFileAttachOptions options)
    {
        if (options.Role != MediaFileRole.Playable)
            throw new ArgumentException("Sidecars must use a file attachment relationship.", nameof(options));
        var version = item.Versions.SingleOrDefault(value => value.Parts.Any(part => part.FileId == file.Id));
        var part = item.ConfigureFileVersion(file.Id, options.VersionLabel ?? version?.Name,
            options.EditionName ?? version?.Edition, options.PartIndex);
        part.AssociationSource = options.Source;
        part.AssociationConfidence = options.Confidence;
    }

    private static void ApplyProbedSemanticData(MediaItem target, MediaItem observed)
    {
        target.Name = string.IsNullOrWhiteSpace(observed.Name) ? target.Name : observed.Name;
        target.SortName = string.IsNullOrWhiteSpace(observed.SortName) ? target.SortName : observed.SortName;
        target.OriginalTitle = observed.OriginalTitle;
        target.Overview = observed.Overview;
        target.ProductionYear = observed.ProductionYear;
        target.IndexNumber = observed.IndexNumber;
        target.ParentIndexNumber = observed.ParentIndexNumber;
        if (target is Audio targetAudio && observed is Audio observedAudio)
        {
            targetAudio.AlbumTitle = observedAudio.AlbumTitle;
        }

    }

    private async Task CopyProbedArtworkAsync(
        MediaItem target,
        MediaItem observed,
        CancellationToken cancellationToken)
    {
        if (!target.IsLocked && !target.MetadataFieldLocks.Any(field => field.Field == MetadataField.Images) &&
            !target.MetadataFieldSources.Any(field => field.Field == MetadataField.Images && field.SourceKind == MetadataSourceKind.User))
        {
            foreach (var image in observed.Artwork)
            {
                var current = target.Artwork.FirstOrDefault(candidate => candidate.ImageType == image.ImageType && candidate.ImageIndex == image.ImageIndex);
                if (current is not null && (current.IsUserSelected || current.SourceKind is not (MetadataImageSourceKind.Unknown or MetadataImageSourceKind.LocalFile)))
                    continue;
                var asset = await new ArtworkAssetStore(context).ResolveAsync(image.Asset, cancellationToken);
                if (current is null)
                {
                    current = new MediaArtwork { ImageType = image.ImageType, ImageIndex = image.ImageIndex };
                    target.Artwork.Add(current);
                }
                current.Asset = asset; current.AssetId = asset.Id;
                current.SourceKind = MetadataImageSourceKind.LocalFile;
            }
        }
        foreach (var image in observed.Images)
        {
            var current = target.Images.FirstOrDefault(candidate =>
                candidate.ImageType == image.ImageType && candidate.ImageIndex == image.ImageIndex);
            if (current is not null && (current.IsUserSelected ||
                current.SourceKind is not (MetadataImageSourceKind.Unknown or MetadataImageSourceKind.LocalFile)))
                continue;
            var observedFile = image.MediaFile ?? throw new InvalidOperationException("A derived image requires frozen file facts.");
            var artworkFile = await ArtworkMediaFileInventory.ResolvePreparedAsync(
                context, ArtworkFileObservation.FromFile(observedFile), cancellationToken);
            if (current is null)
            {
                target.Images.Add(new LinkedImage
                {
                    ImageType = image.ImageType,
                    ImageIndex = image.ImageIndex,
                    MediaFile = artworkFile,
                    MediaFileId = artworkFile?.Id,
                    BlurHash = image.BlurHash,
                    SourceKind = image.SourceKind,
                    ProviderKey = image.ProviderKey,
                    RemoteUrl = image.RemoteUrl,
                    Width = image.Width,
                    Height = image.Height,
                    Language = image.Language,
                    ContentHash = image.ContentHash,
                    IsUserSelected = image.IsUserSelected
                });
            }
            else if (current.SourceKind is MetadataImageSourceKind.Unknown or MetadataImageSourceKind.LocalFile)
            {
                current.MediaFile = artworkFile;
                current.MediaFileId = artworkFile?.Id;
                current.BlurHash = image.BlurHash;
                current.SourceKind = image.SourceKind;
            }
        }
    }

    private static MediaLibraryPlaybackItem? ToPlaybackItem(
        MediaItem item,
        IReadOnlyCollection<string> requestedPaths,
        VersionPart? requestedPart = null)
    {
        var candidates = item.Versions.SelectMany(version => version.Parts).Select(part => part.File)
            .DistinctBy(file => file.Id)
            .Where(file =>
                file.Availability is MediaFileAvailability.Available or MediaFileAvailability.Unmanaged &&
                requestedPaths.Contains(file.NormalizedPath))
            .ToList();
        var file = requestedPart?.File ?? candidates.FirstOrDefault(candidate => candidate.Id == (item.GetPlaybackPart()?.FileId ?? item.GetDefaultFileId())) ??
            (IsVideo(item.Kind)
                ? candidates.OrderByDescending(VideoPixels)
                    .ThenByDescending(TotalBitRate)
                    .ThenBy(candidate => candidate.DateDiscovered)
                    .ThenBy(candidate => candidate.Id)
                    .FirstOrDefault()
                : candidates.OrderByDescending(IsLossless)
                    .ThenByDescending(AudioBitDepth)
                    .ThenByDescending(AudioSampleRate)
                    .ThenByDescending(TotalBitRate)
                    .ThenBy(candidate => candidate.DateDiscovered)
                    .ThenBy(candidate => candidate.Id)
                    .FirstOrDefault());
        if (file is null) return null;

        var versionPart = requestedPart ?? item.Versions.OrderByDescending(version => version.IsDefault)
            .ThenBy(version => version.Id).SelectMany(version => version.Parts.OrderBy(part => part.SortOrder).ThenBy(part => part.Id))
            .FirstOrDefault(part => part.FileId == file.Id);
        var audio = item as Audio;
        return new MediaLibraryPlaybackItem
        {
            MediaItemId = item.Id,
            MediaFileId = file.Id,
            VersionId = versionPart?.VersionId,
            VersionPartId = versionPart?.Id,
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
            PrimaryCategory = item.PrimaryCategory, ContentForm = item.ContentForm,
            MediaClass = versionPart?.Version.MediaClass ?? MediaType.Unknown,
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

    private static bool IsVideo(MediaItemKind kind) => kind is
        MediaItemKind.Video or MediaItemKind.VideoRecording or MediaItemKind.Movie or
        MediaItemKind.TvEpisode or MediaItemKind.MusicVideo;

    private static long VideoPixels(MediaFile file) => file.MediaStreams.OfType<VideoStreamInfo>()
        .Select(stream => (long)(stream.Width ?? 0) * (stream.Height ?? 0)).DefaultIfEmpty().Max();
    private static long TotalBitRate(MediaFile file) => file.MediaStreams.Sum(stream => stream.BitRate ?? 0);
    private static bool IsLossless(MediaFile file) => file.MediaStreams.OfType<AudioStreamInfo>()
        .Any(stream => stream.Codec is not null && LosslessAudioCodecs.Contains(stream.Codec));
    private static int AudioBitDepth(MediaFile file) => file.MediaStreams.OfType<AudioStreamInfo>()
        .Select(stream => stream.BitDepth ?? 0).DefaultIfEmpty().Max();
    private static int AudioSampleRate(MediaFile file) => file.MediaStreams.OfType<AudioStreamInfo>()
        .Select(stream => stream.SampleRate ?? 0).DefaultIfEmpty().Max();

    private static string? NormalizeOptional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void ApplyText(
        MetadataField field,
        string? proposed,
        Func<string?> current,
        Action<string> assign,
        PromoteFileMetadataRequest request,
        MediaItem item)
    {
        if (IsProtected(item, field) || string.IsNullOrWhiteSpace(proposed) || (request.FillMissingOnly && !string.IsNullOrWhiteSpace(current()))) return;
        assign(proposed.Trim());
        SetSource(item, field, request.SourceKind);
    }

    private void ApplyValue<T>(
        MetadataField field,
        T? proposed,
        T? current,
        Action<T?> assign,
        PromoteFileMetadataRequest request,
        MediaItem item) where T : struct
    {
        if (IsProtected(item, field) || proposed is null || (request.FillMissingOnly && current is not null)) return;
        assign(proposed);
        SetSource(item, field, request.SourceKind);
    }

    private static bool IsProtected(MediaItem item, MetadataField field) => item.IsLocked ||
        item.MetadataFieldLocks.Any(value => value.Field == field) ||
        item.MetadataFieldSources.Any(value => value.Field == field && value.SourceKind == MetadataSourceKind.User);

    private void SetSource(MediaItem item, MetadataField field, MetadataSourceKind sourceKind)
    {
        var source = item.MetadataFieldSources.FirstOrDefault(entity => entity.Field == field);
        if (source is null)
        {
            source = new MediaMetadataFieldSource { Item = item, ItemId = item.Id, Field = field };
            item.MetadataFieldSources.Add(source);
            context.MediaMetadataFieldSources.Add(source);
        }
        source.SourceKind = sourceKind;
        source.ProviderKey = null;
        source.ExternalId = null;
        source.DateApplied = DateTimeOffset.UtcNow;
    }
}
