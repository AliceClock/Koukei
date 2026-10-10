using Koukei.Application.Models;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using ProbePreparedWrite = Koukei.Application.Models.ProbePreparedWrite;
using FileRegistrationConfirmation = Koukei.Application.Models.FileRegistrationConfirmation;

namespace Koukei.Application.Services;

internal sealed class MediaFileBus(
    MediaLibraryService mediaLibrary,
    UserMediaStateService userMediaState,
    MediaFileService mediaFiles,
    FileAttachmentStore attachments,
    MediaContentChangeNotifier changes,
    ProbeArtworkPreparation artwork,
    KoukeiDbContext context) : IMediaFileBus
{
    public async Task<MediaFileSummary?> GetTechnicalDetailsAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        var file = await mediaFiles.GetTechnicalDetailsAsync(fileId, cancellationToken);
        return file is null ? null : MediaBusMapper.ToBusFile(file, null);
    }

    public async Task<FileAttachmentEditState> GetAttachmentEditStateAsync(Guid ownerFileId, CancellationToken cancellationToken = default)
    {
        var state = await attachments.ReadAsync(ownerFileId, cancellationToken);
        return new(ownerFileId, state.MediaRevisions, state);
    }

    public async Task SetSidecarAsync(FileAttachmentEditState state, MediaFileRole role, string? path, CancellationToken cancellationToken = default)
    {
        using var prepared = await PrepareSidecarAsync(state, role, path, cancellationToken);
        await CompletePreparedSidecarAsync(prepared, cancellationToken);
    }

    public async Task<SidecarPreparedWrite> PrepareSidecarAsync(FileAttachmentEditState state,
        MediaFileRole role, string? path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Payload is not FileAttachmentState original || original.Confirmation.Selection.FileId != state.OwnerFileId)
            throw new ArgumentException("The attachment confirmation is invalid.", nameof(state));
        var prepared = await attachments.PrepareSidecarAsync(original, (Koukei.Data.Enums.MediaFileRole)role,
            path, replace: true, cancellationToken);
        return new(state.OwnerFileId, prepared);
    }

    public async Task CompletePreparedSidecarAsync(SidecarPreparedWrite prepared, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        if (prepared.Payload is not PreparedSidecarWrite data || data.Original.Confirmation.Selection.FileId != prepared.OwnerFileId)
            throw new ArgumentException("The prepared attachment is invalid.", nameof(prepared));
        var ownsCommit = context.Database.CurrentTransaction is null;
        var result = await attachments.CompleteSidecarAsync(data, cancellationToken);
        if (ownsCommit && result.HasChanges) changes.Publish();
    }

    public async Task RelocateFileAsync(Guid mediaFileId, string newPath, CancellationToken cancellationToken = default)
    {
        var ownsCommit = context.Database.CurrentTransaction is null;
        await mediaFiles.RelocateAsync(mediaFileId, newPath, cancellationToken);
        if (ownsCommit) changes.Publish();
    }

    public async Task<long> MergeVersionsAsync(Guid targetItemId, long expectedTargetRevision, Guid sourceItemId, long expectedSourceRevision,
        CancellationToken cancellationToken = default)
    {
        var ownsCommit = context.Database.CurrentTransaction is null;
        long revision;
        try { revision = await mediaFiles.MergeVersionsAsync(targetItemId, expectedTargetRevision, sourceItemId, expectedSourceRevision, cancellationToken); }
        catch (DbUpdateConcurrencyException) { throw new MediaVersionConflictException(); }
        if (ownsCommit) changes.Publish();
        return revision;
    }

    public async Task<Guid> SplitVersionAsync(Guid mediaItemId, Guid versionId, long expectedRevision, CancellationToken cancellationToken = default)
    {
        var ownsCommit = context.Database.CurrentTransaction is null;
        Guid split;
        try { split = await mediaFiles.SplitVersionAsync(mediaItemId, versionId, expectedRevision, cancellationToken); }
        catch (DbUpdateConcurrencyException) { throw new MediaVersionConflictException(); }
        if (ownsCommit) changes.Publish();
        return split;
    }

    public async Task AddAttachmentAsync(FileAttachmentEditState state, MediaFileRole role, string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var original = RequireAttachmentState(state);
        var ownsCommit = context.Database.CurrentTransaction is null;
        await attachments.RegisterSidecarAsync(original, (Koukei.Data.Enums.MediaFileRole)role, path, cancellationToken);
        if (ownsCommit) changes.Publish();
    }

    public Task RemoveAttachmentAsync(FileAttachmentEditState state, Guid attachmentFileId,
        CancellationToken cancellationToken = default) =>
        SaveAttachmentsAsync(state, values => values.Where(value => value.AttachmentFileId != attachmentFileId).ToList(), cancellationToken);

    public Task ChangeAttachmentRoleAsync(FileAttachmentEditState state, Guid attachmentFileId, MediaFileRole role,
        CancellationToken cancellationToken = default)
    {
        var dataRole = (Koukei.Data.Enums.MediaFileRole)role;
        return SaveAttachmentsAsync(state, values =>
        {
            var existing = values.FirstOrDefault(value => value.AttachmentFileId == attachmentFileId);
            if (existing is null || existing.Role == dataRole) return values.ToList();
            // A role change is a new relation; the old one is replaced so each file and role pair stays unique.
            var changed = values.Where(value => value.AttachmentFileId != attachmentFileId).ToList();
            changed.Add(new FileAttachmentValue(Guid.NewGuid(), attachmentFileId, dataRole, existing.SortOrder));
            return changed;
        }, cancellationToken);
    }

    private async Task SaveAttachmentsAsync(FileAttachmentEditState state,
        Func<IReadOnlyList<FileAttachmentValue>, List<FileAttachmentValue>> change, CancellationToken cancellationToken)
    {
        var original = RequireAttachmentState(state);
        var values = change(original.Attachments);
        if (values.OrderBy(value => value.Id).SequenceEqual(original.Attachments.OrderBy(value => value.Id))) return;
        var ownsCommit = context.Database.CurrentTransaction is null;
        await attachments.SaveAsync(state.OwnerFileId, values, original.MediaRevisions, cancellationToken);
        if (ownsCommit) changes.Publish();
    }

    private static FileAttachmentState RequireAttachmentState(FileAttachmentEditState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Payload is FileAttachmentState original && original.Confirmation.Selection.FileId == state.OwnerFileId
            ? original
            : throw new ArgumentException("The attachment confirmation is invalid.", nameof(state));
    }

    public async Task<IReadOnlyList<MediaLibraryPlaybackItem>> GetVersionPlaybackAsync(
        Guid itemId, Guid versionId, CancellationToken cancellationToken = default)
    {
        var parts = await mediaFiles.GetVersionPlaybackAsync(itemId, versionId, cancellationToken);
        var versionState = (await userMediaState.GetManyVersionStatesAsync([versionId], cancellationToken)).SingleOrDefault();
        return parts.Select(part => MediaBusMapper.ToPlaybackItem(part, null, versionState)).ToArray();
    }

    public async Task<MediaLibraryPlaybackItem> GetPartPlaybackAsync(
        Guid itemId, Guid partId, CancellationToken cancellationToken = default)
    {
        var part = await mediaFiles.GetPartPlaybackAsync(itemId, partId, cancellationToken);
        var state = (await userMediaState.GetManyVersionStatesAsync([part.VersionId!.Value], cancellationToken)).SingleOrDefault();
        return MediaBusMapper.ToPlaybackItem(part, null, state);
    }

    public async Task<IReadOnlyList<MediaLibraryPlaybackItem>> GetPlaybackItemsByPathsAsync(
        IReadOnlyCollection<string> paths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var items = await mediaFiles.GetPlaybackItemsByPathsAsync(paths, cancellationToken);
        var states = await userMediaState.GetManyAsync(
            items.Select(item => item.MediaItemId).ToArray(),
            cancellationToken);
        var statesByItemId = states.ToDictionary(state => state.ItemId);
        var versionStates = await userMediaState.GetManyVersionStatesAsync(
            items.Where(item => item.VersionId != null).Select(item => item.VersionId!.Value).ToArray(),
            cancellationToken);
        var statesByVersionId = versionStates.ToDictionary(state => state.VersionId);
        return items.Select(item =>
        {
            statesByItemId.TryGetValue(item.MediaItemId, out var state);
            statesByVersionId.TryGetValue(item.VersionId ?? Guid.Empty, out var versionState);
            return MediaBusMapper.ToPlaybackItem(item, state, versionState);
        }).ToList();
    }

    public async Task<MediaLibraryItem?> GetByPathAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (await mediaFiles.GetUniqueMediaIdByPathAsync(path, cancellationToken) is not { } mediaItemId) return null;

        var item = await mediaLibrary.GetAsync(mediaItemId, includeDetails: true, cancellationToken);
        if (item is null) return null;

        var state = await userMediaState.GetAsync(item.Id, cancellationToken);
        return MediaBusMapper.ToBusItem(item, state);
    }

    public async Task<PagedResult<MediaFileSummary>> SearchFilesAsync(
        MediaFileSearchQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var result = await mediaFiles.SearchAsync(new Koukei.Data.Dtos.MediaFileQuery
        {
            MediaLibraryId = query.LibraryId,
            OnlyUnassigned = query.OnlyUnassigned,
            NeedsManagement = query.NeedsAttention,
            SearchText = string.IsNullOrWhiteSpace(query.SearchText) ? null : query.SearchText.Trim(),
            Availability = query.Availability switch
            {
                null => null,
                MediaAvailability.Available => Koukei.Data.Enums.MediaFileAvailability.Available,
                MediaAvailability.Missing => Koukei.Data.Enums.MediaFileAvailability.Missing,
                MediaAvailability.Excluded => Koukei.Data.Enums.MediaFileAvailability.Excluded,
                _ => Koukei.Data.Enums.MediaFileAvailability.Unmanaged
            },
            ProbeStatus = query.ProbeStatus is null
                ? null
                : (Koukei.Data.Enums.MediaFileProbeStatus)(int)query.ProbeStatus.Value,
            Cursor = query.Cursor,
            Take = query.Take
        }, cancellationToken);
        var ownership = await mediaFiles.GetOwnershipAsync(result.Items.Select(file => file.Id).ToArray(), cancellationToken);
        return new PagedResult<MediaFileSummary>
        {
            Items = result.Items
                .Select(file => MediaBusMapper.ToBusFile(file, null, ownership[file.Id].UniqueMediaItemId,
                    roles: ownership[file.Id].Roles))
                .ToList(),
            TotalCount = result.TotalCount,
            Skip = result.Skip,
            NextCursor = result.NextCursor,
            Take = Math.Clamp(query.Take, 1, 500)
        };
    }

    private async Task<T> WriteInventoryPipelineAsync<T>(Func<Task<T>> write, CancellationToken token)
    {
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before registering files.");
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "file_pipeline_" + Guid.NewGuid().ToString("N");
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
            context.ChangeTracker.Clear();
            throw;
        }
    }

    public async Task<MediaFileSummary> RegisterDiscoveredFileAsync(
        MediaFileDiscovery discovery,
        CancellationToken cancellationToken = default)
    {
        return await WriteInventoryPipelineAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(discovery);
            ArgumentException.ThrowIfNullOrWhiteSpace(discovery.Path);
            var existing = await mediaFiles.GetByPathAsync(
                discovery.Path,
                includeDetails: false,
                cancellationToken);
            var availability = discovery.LibraryId is null
                ? Koukei.Data.Enums.MediaFileAvailability.Unmanaged
                : Koukei.Data.Enums.MediaFileAvailability.Available;
            var file = await mediaFiles.UpsertAsync(new Koukei.Data.Dtos.UpsertMediaFileRequest
            {
                Id = existing?.Id,
                MediaLibraryId = discovery.LibraryId,
                LibraryRootId = discovery.RootId,
                Path = discovery.Path,
                FileIdentity = discovery.FileIdentity,
                FileSize = discovery.FileSize,
                FileCreatedAt = discovery.FileCreatedAt,
                FileModifiedAt = discovery.FileModifiedAt,
                LastSeenScanId = discovery.ScanId,
                Availability = availability,
                ProbeStatus = Koukei.Data.Enums.MediaFileProbeStatus.Pending,
                LastProbeAt = existing?.LastProbeAt
            }, cancellationToken);
            var provisional = await mediaFiles.EnsureProvisionalMediaAsync(file.Id, cancellationToken);
            return MediaBusMapper.ToBusFile(file, provisional?.GetDefaultFileId(), provisional?.Id,
                versionPart: provisional?.Versions.SelectMany(version => version.Parts)
                    .FirstOrDefault(part => part.FileId == file.Id));
        }, cancellationToken);
    }

    public Task SetFileProbeStatusAsync(
        Guid mediaFileId,
        MediaFileProbeStatus status,
        string? errorMessage = null,
        CancellationToken cancellationToken = default) => mediaFiles.SetProbeStatusAsync(
        mediaFileId,
        (Koukei.Data.Enums.MediaFileProbeStatus)(int)status,
        errorMessage,
        cancellationToken);

    public async Task<ProbeTargetConfirmation> ReadProbeConfirmationAsync(Guid fileId, Guid? itemId = null,
        Guid? existingAlbumId = null, Guid? newAlbumDraftId = null, CancellationToken cancellationToken = default)
    {
        var original = await mediaFiles.ReadProbeConfirmationAsync(new(fileId, itemId, existingAlbumId, newAlbumDraftId), cancellationToken);
        return new(fileId, itemId, original);
    }

    public async Task<ProbePreparedWrite> PrepareConfirmedProbeAsync(ProbeTargetConfirmation original,
        MediaImportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.Payload is not ProbeConfirmation data || data.Selection.FileId != original.FileId ||
            data.Selection.ItemId != original.ItemId)
            throw new ArgumentException("Invalid probe confirmation.", nameof(original));
        var probe = MediaBusMapper.ToDataProbe(request, original.ItemId);
        await mediaFiles.ValidateProbeConfirmationAsync(data, probe, cancellationToken);
        var resources = await artwork.PrepareAsync(probe, cancellationToken);
        try
        {
            var prepared = await mediaFiles.PrepareConfirmedProbeAsync(data, probe, resources, cancellationToken);
            return new(original.FileId, prepared);
        }
        catch { resources.Dispose(); throw; }
    }

    public async Task<MediaLibraryItem> CompletePreparedProbeAsync(ProbePreparedWrite prepared,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        if (prepared.Payload is not Koukei.Data.Services.PreparedProbeWrite data ||
            data.Confirmation.Selection.FileId != prepared.FileId)
            throw new ArgumentException("Invalid prepared probe.", nameof(prepared));
        var ownsTransaction = context.Database.CurrentTransaction is null;
        var persisted = await mediaFiles.CompletePreparedProbeAsync(data, cancellationToken);
        if (ownsTransaction) changes.Publish();
        return MediaBusMapper.ToBusItem(persisted, state: null);
    }

    public async Task<MediaLibraryItem> CompleteDiscoveredFileAsync(
        ProbeTargetConfirmation original,
        MediaImportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var prepared = await PrepareConfirmedProbeAsync(original, request, cancellationToken);
        return await CompletePreparedProbeAsync(prepared, cancellationToken);
    }

    public async Task<FileImportConfirmation> ReadFileImportConfirmationAsync(string path, Guid? itemId = null,
        Guid? existingAlbumId = null, Guid? newAlbumDraftId = null, CancellationToken cancellationToken = default)
    {
        var original = await new ProbeConfirmationService(context).ReadImportAsync(
            new(path, itemId, existingAlbumId, newAlbumDraftId), cancellationToken);
        return new(original.Selection.Path, original.FileId, original.Selection.ItemId, original);
    }

    public async Task<FileImportPreparedWrite> PrepareFileImportsAsync(IReadOnlyList<ConfirmedFileImport> requests,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before preparing file imports.");
        if (context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Prepare file imports before opening the write transaction.");
        var paths = new Dictionary<string, (ImportProbeConfirmation Original, ImportProbeDuplicatePolicy Policy)>(StringComparer.Ordinal);
        var skippedInputs = 0;
        // Copy all caller data before the first await, including each target selection.
        var batch = requests.Select(input =>
        {
            ArgumentNullException.ThrowIfNull(input);
            ArgumentNullException.ThrowIfNull(input.Original);
            if (!Enum.IsDefined(input.DuplicatePolicy)) throw new ArgumentOutOfRangeException(nameof(requests));
            if (input.Original.Payload is not ImportProbeConfirmation original ||
                original.FileId != input.Original.FileId || original.Selection.ItemId != input.Original.ItemId ||
                original.Selection.Path != input.Original.Path)
                throw new ArgumentException("Invalid import confirmation.", nameof(requests));
            var probe = MediaBusMapper.ToDataProbe(input.Request, original.Selection.ItemId);
            if (PathNormalizer.Normalize(probe.File.Path) != original.Selection.Path)
                throw new ArgumentException("The import facts belong to another confirmed path.", nameof(requests));
            if (paths.TryGetValue(original.Selection.Path, out var previous))
            {
                if (input.DuplicatePolicy != FileImportDuplicatePolicy.Skip || previous.Policy != ImportProbeDuplicatePolicy.Skip || previous.Original != original)
                    throw new ArgumentException("Repeated import paths require the same original confirmation and explicit skip policy.", nameof(requests));
                skippedInputs++;
                return ((ImportProbeConfirmation Original, Koukei.Data.Dtos.MediaProbeRequest Probe, ImportProbeDuplicatePolicy Policy)?)null;
            }
            paths.Add(original.Selection.Path, (original, (ImportProbeDuplicatePolicy)input.DuplicatePolicy));
            return (original, probe, (ImportProbeDuplicatePolicy)input.DuplicatePolicy);
        }).Where(input => input.HasValue).Select(input => input!.Value).ToArray();
        var skipImages = new HashSet<string>(StringComparer.Ordinal);
        await using (var snapshot = await context.Database.BeginTransactionAsync(cancellationToken))
        {
            foreach (var input in batch)
            {
                await new ProbeConfirmationService(context).ValidateImportAsync(input.Original,
                    new(input.Probe.File.Path, input.Probe.MediaItemId, input.Probe.ExistingAlbumId, input.Probe.NewAlbumDraftId), cancellationToken);
                if (input.Policy == ImportProbeDuplicatePolicy.Skip && input.Original.FileId is { } fileId &&
                    await context.VersionParts.AnyAsync(part => part.FileId == fileId, cancellationToken))
                    skipImages.Add(input.Original.Selection.Path);
            }
            await snapshot.CommitAsync(cancellationToken);
        }
        var prepared = new List<PreparedImportProbeWrite>(batch.Length);
        try
        {
            foreach (var input in batch)
            {
                var probe = skipImages.Contains(input.Original.Selection.Path)
                    ? new Koukei.Data.Dtos.MediaProbeRequest
                    {
                        Media = input.Probe.Media, File = input.Probe.File, MediaItemId = input.Probe.MediaItemId,
                        ExistingAlbumId = input.Probe.ExistingAlbumId, NewAlbumDraftId = input.Probe.NewAlbumDraftId,
                        NewAlbumName = input.Probe.NewAlbumName
                    } : input.Probe;
                var resources = await artwork.PrepareAsync(probe, cancellationToken);
                try
                {
                    prepared.Add(await mediaFiles.PrepareImportProbeAsync(input.Original, probe, input.Policy,
                        resources, cancellationToken));
                }
                catch { resources.Dispose(); throw; }
            }
            return new(prepared.Select(item => item.Confirmation.Selection.Path).ToArray(), prepared.ToArray(), skippedInputs);
        }
        catch { foreach (var item in prepared) item.Dispose(); throw; }
    }

    public async Task<MediaLibraryImportResult> CompletePreparedFileImportsAsync(FileImportPreparedWrite prepared,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ObjectDisposedException.ThrowIf(prepared.IsDisposed, prepared);
        if (prepared.Payload is not PreparedImportProbeWrite[] batch ||
            !batch.Select(item => item.Confirmation.Selection.Path).SequenceEqual(prepared.Paths))
            throw new ArgumentException("Invalid prepared imports.", nameof(prepared));
        var ownsCommit = context.Database.CurrentTransaction is null;
        var results = await mediaFiles.CompletePreparedImportProbesAsync(batch, cancellationToken);
        if (ownsCommit && results.Any(result => result.HasChanges)) changes.Publish();
        return new MediaLibraryImportResult
        {
            AddedItems = results.Where(result => result.Item is not null)
                .Select(result => MediaBusMapper.ToBusItem(result.Item!, state: null)).ToArray(),
            SkippedDuplicateCount = results.Count(result => result.Skipped) + prepared.SkippedInputs
        };
    }

    public async Task<MediaLibraryItem> ImportFileAsync(FileImportConfirmation original,
        MediaImportRequest request, bool rejectDuplicatePath = true, CancellationToken cancellationToken = default)
    {
        using var prepared = await PrepareFileImportsAsync([new()
        {
            Original = original, Request = request,
            DuplicatePolicy = rejectDuplicatePath ? FileImportDuplicatePolicy.Reject : FileImportDuplicatePolicy.Reuse
        }], cancellationToken);
        return (await CompletePreparedFileImportsAsync(prepared, cancellationToken)).AddedItems.Single();
    }

    public async Task<MediaLibraryImportResult> ImportFilesAsync(IReadOnlyList<ConfirmedFileImport> requests,
        CancellationToken cancellationToken = default)
    {
        using var prepared = await PrepareFileImportsAsync(requests, cancellationToken);
        return await CompletePreparedFileImportsAsync(prepared, cancellationToken);
    }

    public Task AttachFileAsync(
        Guid mediaItemId,
        Guid mediaFileId,
        long expectedRevision,
        CancellationToken cancellationToken = default) =>
        AttachFileAsync(mediaItemId, mediaFileId, expectedRevision, new MediaFileAttachOptions(), cancellationToken);

    public async Task AttachFileAsync(
        Guid mediaItemId,
        Guid mediaFileId,
        long expectedRevision,
        MediaFileAttachOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var ownsCommit = context.Database.CurrentTransaction is null;
        var revision = await mediaFiles.AttachFileAsync(mediaItemId, mediaFileId, expectedRevision, new Koukei.Data.Dtos.MediaFileAttachOptions
        {
            VersionId = options.VersionId,
            OwnerFileId = options.OwnerFileId,
            Role = (Koukei.Data.Enums.MediaFileRole)(int)options.Role,
            VersionLabel = options.VersionLabel,
            EditionName = options.EditionName,
            PartIndex = options.PartIndex,
            Source = (Koukei.Data.Enums.MediaFileAssociationSource)(int)options.Source,
            Confidence = (Koukei.Data.Enums.MediaOrganizationConfidence)(int)options.Confidence
        }, cancellationToken);
        if (ownsCommit && revision != expectedRevision) changes.Publish();
    }

    public async Task<long> DetachFileAsync(Guid mediaItemId, Guid mediaFileId, long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var ownsCommit = context.Database.CurrentTransaction is null;
        var revision = await mediaFiles.DetachFileAsync(mediaItemId, mediaFileId, expectedRevision, cancellationToken);
        if (ownsCommit && revision != expectedRevision) changes.Publish();
        return revision;
    }

    public async Task<long> DetachVersionPartAsync(Guid mediaItemId, Guid mediaFileId, Guid partId,
        long expectedRevision, CancellationToken cancellationToken = default)
    {
        var ownsCommit = context.Database.CurrentTransaction is null;
        var revision = await mediaFiles.DetachVersionPartAsync(mediaItemId, mediaFileId, partId,
            expectedRevision, cancellationToken);
        if (ownsCommit && revision != expectedRevision) changes.Publish();
        return revision;
    }

    public async Task<long> SetDefaultVersionAsync(
        Guid mediaItemId,
        Guid versionId,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var ownsCommit = context.Database.CurrentTransaction is null;
        long revision;
        try { revision = await mediaFiles.SetDefaultVersionAsync(mediaItemId, versionId, expectedRevision, cancellationToken); }
        catch (DbUpdateConcurrencyException) { throw new MediaVersionConflictException(); }
        if (ownsCommit && revision != expectedRevision) changes.Publish();
        return revision;
    }

    public async Task<FileRegistrationConfirmation> ReadFileRegistrationConfirmationAsync(Guid mediaItemId,
        long expectedRevision, string path, MediaFileRole role, Guid? parentFileId = null, CancellationToken cancellationToken = default)
    {
        var original = await mediaFiles.ReadFileRegistrationConfirmationAsync(mediaItemId, path, expectedRevision,
            new Koukei.Data.Dtos.MediaFileAttachOptions
            {
                Role = (Koukei.Data.Enums.MediaFileRole)role, OwnerFileId = parentFileId,
                Source = Koukei.Data.Enums.MediaFileAssociationSource.User,
                Confidence = Koukei.Data.Enums.MediaOrganizationConfidence.Exact
            }, cancellationToken);
        return new(mediaItemId, expectedRevision, original.Target.Selection.Path, role,
            original.Attachments?.Confirmation.Selection.FileId, original);
    }

    public async Task<FileRegistrationPreparedWrite> PrepareFileRegistrationAsync(FileRegistrationConfirmation original,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.Payload is not Koukei.Data.Services.FileRegistrationConfirmation data || data.ItemId != original.ItemId)
            throw new ArgumentException("The registration confirmation is invalid.", nameof(original));
        var prepared = await mediaFiles.PrepareFileRegistrationAsync(data, cancellationToken);
        return new(original.ItemId, prepared);
    }

    public async Task<MediaFileSummary> RegisterFileAsync(FileRegistrationConfirmation original, CancellationToken cancellationToken = default)
    {
        using var prepared = await PrepareFileRegistrationAsync(original, cancellationToken);
        return await CompletePreparedFileRegistrationAsync(prepared, cancellationToken);
    }

    public async Task<MediaFileSummary> CompletePreparedFileRegistrationAsync(FileRegistrationPreparedWrite prepared,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        if (prepared.Payload is not PreparedFileRegistration data || data.Original.ItemId != prepared.ItemId)
            throw new ArgumentException("The prepared registration is invalid.", nameof(prepared));
        var ownsCommit = context.Database.CurrentTransaction is null;
        var result = await mediaFiles.CompleteFileRegistrationAsync(data, cancellationToken);
        if (ownsCommit && result.HasChanges) changes.Publish();
        var item = await mediaLibrary.GetAsync(prepared.ItemId, includeDetails: true, cancellationToken)
            ?? throw new InvalidOperationException("The registered media no longer exists.");
        if (data.Original.Attachments is { } originalAttachments)
        {
            var ownerId = originalAttachments.Confirmation.Selection.FileId;
            var savedLink = (await attachments.ReadAsync(ownerId, cancellationToken)).Attachments.Single(x =>
                x.AttachmentFileId == result.File.Id && x.Role == data.Original.Options.Role);
            return MediaBusMapper.ToBusFile(result.File, item.GetDefaultFileId(), item.Id,
                new FileAttachment { Id = savedLink.Id, OwnerFileId = ownerId, AttachmentFileId = result.File.Id,
                    Role = savedLink.Role, SortOrder = savedLink.SortOrder });
        }
        var part = item.Versions.SelectMany(x => x.Parts).FirstOrDefault(x => x.FileId == result.File.Id);
        return MediaBusMapper.ToBusFile(result.File, item.GetDefaultFileId(), item.Id,
            versionPart: part, roles: part is null ? [data.Original.Options.Role] : null);
    }

    public async Task<ThumbnailPreparedWrite> PrepareThumbnailAsync(Guid mediaItemId, string? path, CancellationToken cancellationToken = default)
    {
        var prepared = await mediaLibrary.PrepareThumbnailAsync(mediaItemId, path, cancellationToken);
        return new ThumbnailPreparedWrite(prepared.ItemId, prepared.ExpectedRevision, prepared);
    }

    public async Task<MediaFileSummary?> SavePreparedThumbnailAsync(ThumbnailPreparedWrite prepared, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        if (prepared.Payload is not Koukei.Data.Services.PreparedThumbnailWrite data ||
            data.ItemId != prepared.ItemId || data.ExpectedRevision != prepared.ExpectedRevision)
            throw new ArgumentException("Invalid thumbnail preparation.", nameof(prepared));
        var file = await mediaLibrary.SavePreparedThumbnailAsync(data, cancellationToken);
        return file is null ? null : MediaBusMapper.ToBusFile(file, preferredFileId: null);
    }

    public async Task<MediaFileSummary?> SetThumbnailFileAsync(Guid mediaItemId, string? path, CancellationToken cancellationToken = default) =>
        await SavePreparedThumbnailAsync(await PrepareThumbnailAsync(mediaItemId, path, cancellationToken), cancellationToken);

    public Task<IReadOnlySet<string>> GetImportedPathsAsync(
        IReadOnlyCollection<string> paths,
        CancellationToken cancellationToken = default) =>
        mediaFiles.GetImportedPathsAsync(paths, cancellationToken);

    public async Task<FileFactsPreparedWrite> PrepareFileFactsAsync(
        IReadOnlyList<MediaFileProbeUpdate> updates, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updates);
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before preparing file facts.");
        if (context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Prepare file facts before opening the write transaction.");
        var seen = new HashSet<Guid>();
        var frozen = updates.Select(update =>
        {
            ArgumentNullException.ThrowIfNull(update);
            ArgumentNullException.ThrowIfNull(update.OriginalConfirmation);
            if (update.MediaItemId == Guid.Empty)
                throw new ArgumentException("File probe updates require non-empty media item ids.", nameof(updates));
            if (update.OriginalConfirmation.Payload is not ProbeConfirmation original ||
                original.Selection.FileId != update.OriginalConfirmation.FileId ||
                original.Selection.ItemId != update.MediaItemId || update.OriginalConfirmation.ItemId != update.MediaItemId)
                throw new InvalidOperationException("The original probe confirmation belongs to another selected media item.");
            if (!seen.Add(original.Selection.FileId))
                throw new ArgumentException("A physical file can only be refreshed once in a batch.", nameof(updates));
            return (Original: original, Probe: MediaBusMapper.ToDataProbe(update.ProbeResult, update.MediaItemId));
        }).ToArray();
        var prepared = new List<Koukei.Data.Services.PreparedProbeWrite>();
        try
        {
            foreach (var entry in frozen)
                prepared.Add(await mediaFiles.PrepareConfirmedProbeAsync(entry.Original, entry.Probe, token: cancellationToken));
            return new(prepared.Select(x => x.Confirmation.Selection.FileId).ToArray(), prepared.ToArray());
        }
        catch { foreach (var entry in prepared) entry.Dispose(); throw; }
    }

    public async Task RefreshPreparedFileFactsAsync(FileFactsPreparedWrite prepared, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ObjectDisposedException.ThrowIf(prepared.IsDisposed, prepared);
        if (prepared.Payload is not Koukei.Data.Services.PreparedProbeWrite[] batch ||
            !batch.Select(x => x.Confirmation.Selection.FileId).SequenceEqual(prepared.FileIds))
            throw new ArgumentException("Invalid prepared file-facts batch.", nameof(prepared));
        var ownsTransaction = context.Database.CurrentTransaction is null;
        await mediaFiles.CompletePreparedFileFactsAsync(batch, cancellationToken);
        if (ownsTransaction && batch.Length > 0) changes.Publish();
    }

    public async Task RefreshFileFactsAsync(IReadOnlyList<MediaFileProbeUpdate> updates,
        CancellationToken cancellationToken = default)
    {
        using var prepared = await PrepareFileFactsAsync(updates, cancellationToken);
        await RefreshPreparedFileFactsAsync(prepared, cancellationToken);
    }
}
