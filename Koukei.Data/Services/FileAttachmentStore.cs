using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed record FileAttachmentValue(Guid Id, Guid AttachmentFileId, MediaFileRole Role, int SortOrder);
internal sealed record FileAttachmentState(IReadOnlyList<FileAttachmentValue> Attachments,
    IReadOnlyDictionary<Guid, long> MediaRevisions, ProbeConfirmation Confirmation);

internal sealed class FileAttachmentStore(KoukeiDbContext context)
{
    internal async Task<bool> SetSidecarAsync(FileAttachmentState original, MediaFileRole role, string? path,
        CancellationToken token = default)
    {
        using var prepared = await PrepareSidecarAsync(original, role, path, replace: true, token);
        return (await CompleteSidecarAsync(prepared, token)).HasChanges;
    }

    internal async Task<Guid> RegisterSidecarAsync(FileAttachmentState original, MediaFileRole role, string path,
        CancellationToken token = default)
    {
        using var prepared = await PrepareSidecarAsync(original, role, path, replace: false, token);
        return (await CompleteSidecarAsync(prepared, token)).FileId!.Value;
    }

    internal async Task<PreparedSidecarWrite> PrepareSidecarAsync(FileAttachmentState original,
        MediaFileRole role, string? path, bool replace, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        var revisions = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, long>(original.MediaRevisions.ToDictionary(x => x.Key, x => x.Value));
        var frozen = original with { Attachments = Array.AsReadOnly(original.Attachments.ToArray()), MediaRevisions = revisions };
        if (role is not (MediaFileRole.Subtitle or MediaFileRole.Lyrics or MediaFileRole.Metadata or MediaFileRole.Other) ||
            (replace && role is not (MediaFileRole.Subtitle or MediaFileRole.Lyrics)) || (!replace && path is null))
            throw new ArgumentOutOfRangeException(nameof(role));
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before preparing attachments.");
        if (context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Prepare attachments before opening the write transaction.");
        var fullPath = path is null ? null : Path.GetFullPath(path);
        ImportProbeConfirmation? target = null;
        await using (var snapshot = await context.Database.BeginTransactionAsync(token))
        {
            await ValidateOriginalAsync(frozen, token);
            if (fullPath is not null)
            {
                target = await new ProbeConfirmationService(context).ReadImportAsync(new(fullPath), token);
                if (target.FileId is { } id && await context.VersionParts.AnyAsync(x => x.FileId == id, token))
                    throw new ArgumentException("A playable part cannot be selected as a sidecar.", nameof(path));
            }
            await snapshot.CommitAsync(token);
        }
        // The snapshot transaction is closed before physical facts are observed.
        var info = fullPath is null ? null : new FileInfo(fullPath);
        var exists = info?.Exists == true;
        return new(frozen, target, role, fullPath, replace,
            exists ? info!.Length : null, exists ? info!.LastWriteTimeUtc : null);
    }

    private async Task ValidateOriginalAsync(FileAttachmentState original, CancellationToken token)
    {
        await new ProbeConfirmationService(context).ValidateAsync(original.Confirmation, original.Confirmation.Selection, token);
        var revisions = await ReadRevisionsAsync(original.Confirmation.Selection.FileId, token);
        if (revisions.Count == 0) throw new InvalidOperationException("Attach the owner file to a media version before editing its attachments.");
        if (revisions.Count != original.MediaRevisions.Count || revisions.Any(x =>
            !original.MediaRevisions.TryGetValue(x.Key, out var revision) || revision != x.Value))
            throw new DbUpdateConcurrencyException("The file's media owners changed after confirmation.");
    }

    internal async Task<SidecarWriteResult> CompleteSidecarAsync(PreparedSidecarWrite prepared, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        prepared.ThrowIfDisposed();
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before changing attachments.");
        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "sidecar_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            await ValidateOriginalAsync(prepared.Original, token);
            if (prepared.Target is { } target)
                await new ProbeConfirmationService(context).ValidateImportAsync(target, new(prepared.Path!), token);
            var ownerFileId = prepared.Original.Confirmation.Selection.FileId;
            var state = prepared.Original;
            Guid? registeredFileId = null;
            var values = state.Attachments.Where(x => !prepared.Replace || x.Role != prepared.Role).ToList();
            if (prepared.Path is { } fullPath)
            {
                var file = await FileLocationLookup.Files(context, [fullPath]).SingleOrDefaultAsync(token);
                if (file is not null && await context.VersionParts.AnyAsync(x => x.FileId == file.Id, token))
                    throw new ArgumentException("A playable part cannot be selected as a sidecar.", nameof(prepared));
                if (file is null)
                {
                    file = new Entities.MediaFile { Path = fullPath,
                        FileName = Path.GetFileName(fullPath), Extension = Path.GetExtension(fullPath),
                        FileSize = prepared.Length, FileModifiedAt = prepared.Modified,
                        Availability = MediaFileAvailability.Unmanaged };
                    context.Add(file);
                    await context.SaveChangesAsync(token);
                }
                var previous = state.Attachments.FirstOrDefault(x => x.AttachmentFileId == file.Id && x.Role == prepared.Role);
                registeredFileId = file.Id;
                if (prepared.Replace || previous is null)
                    values.Add(previous ?? new(Guid.NewGuid(), file.Id, prepared.Role, values.Count == 0 ? 0 : checked(values.Max(x => x.SortOrder) + 1)));
            }
            var changed = !state.Attachments.OrderBy(x => x.Id).SequenceEqual(values.OrderBy(x => x.Id));
            await SaveAsync(ownerFileId, values, state.MediaRevisions, token);
            if (owned is not null) await transaction.CommitAsync(token);
            else await transaction.ReleaseSavepointAsync(savepoint, token);
            return new(registeredFileId, changed);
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

    internal async Task<FileAttachmentState> ReadAsync(Guid ownerFileId, CancellationToken token = default)
    {
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(token) : null;
        if (!await context.MediaFiles.AnyAsync(x => x.Id == ownerFileId, token))
            throw new KeyNotFoundException("The owner file no longer exists.");
        var result = new FileAttachmentState(await ReadValuesAsync(ownerFileId, token),
            await ReadRevisionsAsync(ownerFileId, token),
            await new ProbeConfirmationService(context).ReadAsync(new(ownerFileId), token));
        if (owned is not null) await owned.CommitAsync(token);
        return result;
    }

    internal async Task SaveAsync(Guid ownerFileId, IReadOnlyList<FileAttachmentValue> values,
        IReadOnlyDictionary<Guid, long> expectedRevisions, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(expectedRevisions);
        if (context.HasPendingChanges)
            throw new InvalidOperationException("Save pending edits before changing attachments.");
        if (ownerFileId == Guid.Empty || values.Any(x => x.Id == Guid.Empty || x.AttachmentFileId == Guid.Empty ||
            x.AttachmentFileId == ownerFileId || x.SortOrder < 0 ||
            x.Role is not (MediaFileRole.Subtitle or MediaFileRole.Lyrics or MediaFileRole.Metadata or MediaFileRole.Other)) ||
            values.DistinctBy(x => x.Id).Count() != values.Count ||
            values.DistinctBy(x => (x.AttachmentFileId, x.Role)).Count() != values.Count)
            throw new ArgumentException("Invalid file attachments.", nameof(values));
        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "attachments_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            var fileIds = values.Select(x => x.AttachmentFileId).Append(ownerFileId).Distinct().ToArray();
            foreach (var batch in fileIds.Chunk(400))
                if (await context.MediaFiles.CountAsync(x => batch.Contains(x.Id), token) != batch.Length)
                    throw new KeyNotFoundException("An attachment file no longer exists.");
            foreach (var batch in values.Select(value => value.AttachmentFileId).Distinct().Chunk(400))
                if (await context.VersionParts.AnyAsync(part => batch.Contains(part.FileId), token))
                    throw new ArgumentException("A playable part cannot be selected as a sidecar.", nameof(values));
            var revisions = await ReadRevisionsAsync(ownerFileId, token);
            // Unassigned files are registered by probing/import transactions; interactive edits
            // require an owning media aggregate and its concurrency token.
            if (revisions.Count == 0)
                throw new InvalidOperationException("Attach the owner file to a media version before editing its attachments.");
            if (revisions.Count != expectedRevisions.Count || revisions.Any(x =>
                !expectedRevisions.TryGetValue(x.Key, out var expected) || expected != x.Value))
                throw new DbUpdateConcurrencyException("The file's media owners changed after they were read.");
            foreach (var batch in values.Select(x => x.Id).Chunk(400))
                if (await context.FileAttachments.AnyAsync(x => batch.Contains(x.Id) && x.OwnerFileId != ownerFileId, token))
                    throw new ArgumentException("An attachment relation belongs to another file.", nameof(values));
            var previous = await ReadValuesAsync(ownerFileId, token);
            if (!previous.OrderBy(x => x.Id).SequenceEqual(values.OrderBy(x => x.Id)))
            {
                var requested = values.ToDictionary(value => value.Id);
                var retained = previous.Where(value => requested.TryGetValue(value.Id, out var next) &&
                    next.AttachmentFileId == value.AttachmentFileId && next.Role == value.Role)
                    .ToDictionary(value => value.Id);
                foreach (var removed in previous.Where(value => !retained.ContainsKey(value.Id)).Select(value => value.Id).Chunk(400))
                    await context.FileAttachments.Where(link => link.OwnerFileId == ownerFileId && removed.Contains(link.Id))
                        .ExecuteDeleteAsync(token);
                foreach (var value in values.Where(value => retained.TryGetValue(value.Id, out var old) && old.SortOrder != value.SortOrder))
                    await context.FileAttachments.Where(link => link.Id == value.Id && link.OwnerFileId == ownerFileId)
                        .ExecuteUpdateAsync(update => update.SetProperty(link => link.SortOrder, value.SortOrder), token);
                foreach (var value in values.Where(value => !retained.ContainsKey(value.Id)))
                    await context.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO FileAttachments (Id, OwnerFileId, AttachmentFileId, Role, SortOrder)
                        VALUES ({value.Id}, {ownerFileId}, {value.AttachmentFileId}, {(int)value.Role}, {value.SortOrder})
                        """, token);
                var now = DateTimeOffset.UtcNow;
                foreach (var revision in revisions)
                    if (await context.MediaItems.Where(x => x.Id == revision.Key && x.Revision == revision.Value)
                        .ExecuteUpdateAsync(update => update.SetProperty(x => x.Revision, x => x.Revision + 1)
                            .SetProperty(x => x.DateLastSaved, now), token) != 1)
                        throw new DbUpdateConcurrencyException("An attachment owner was changed.");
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
    }

    private Task<List<FileAttachmentValue>> ReadValuesAsync(Guid ownerFileId, CancellationToken token) =>
        context.FileAttachments.AsNoTracking().Where(x => x.OwnerFileId == ownerFileId)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id)
            .Select(x => new FileAttachmentValue(x.Id, x.AttachmentFileId, x.Role, x.SortOrder)).ToListAsync(token);

    private Task<Dictionary<Guid, long>> ReadRevisionsAsync(Guid ownerFileId, CancellationToken token) =>
        context.MediaItems.AsNoTracking().Where(item => context.VersionParts.Any(part =>
                part.FileId == ownerFileId && part.Version.ItemId == item.Id))
            .Select(x => new { x.Id, x.Revision }).ToDictionaryAsync(x => x.Id, x => x.Revision, token);
}
