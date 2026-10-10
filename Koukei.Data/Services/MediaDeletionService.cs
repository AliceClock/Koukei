using System.Security.Cryptography;
using System.Text.Json;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

/// <summary>Shared deletion planning and atomic execution. Never deletes physical files.</summary>
internal sealed class MediaDeletionService(KoukeiDbContext context)
{
    private sealed record Plan(MediaDeletionRequest Request, MediaDeletionPreview Preview,
        Guid[] DeletedIds, Guid[] EntryIds, Guid[] PlaylistIds);

    internal bool HasTransaction => context.Database.CurrentTransaction is not null;
    public async Task<MediaDeletionPreview> PreviewAsync(MediaDeletionRequest request, CancellationToken token = default)
    {
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var result = (await BuildPlanAsync(request, token)).Preview;
        if (owned is not null) await owned.CommitAsync(token);
        return result;
    }

    public async Task<MediaDeletionResult> DeleteAsync(MediaDeletionRequest request, string previewToken,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(previewToken);
        if (context.HasPendingChanges)
            throw new InvalidOperationException("Pending changes must be saved before deleting media.");
        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "deletion_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            Plan plan;
            try { plan = await BuildPlanAsync(request, token); }
            catch (KeyNotFoundException) { throw new MediaDeletionChangedException(); }
            catch (InvalidOperationException) { throw new MediaDeletionChangedException(); }
            if (!string.Equals(plan.Preview.Token, previewToken, StringComparison.Ordinal))
                throw new MediaDeletionChangedException();

            switch (plan.Request.Operation)
            {
                case MediaDeletionOperation.LibraryRecords:
                    var items = await PrepareRecordRemovalAsync(plan.DeletedIds, token);
                    context.MediaItems.RemoveRange(items);
                    break;
                case MediaDeletionOperation.CollectionStructure:
                    await PrepareRecordRemovalAsync(plan.DeletedIds, token);
                    await context.SaveChangesAsync(token);
                    var collections = new MediaCollectionService(context);
                    // A series may already have removed a season selected in the same request.
                    foreach (var id in plan.Request.Ids)
                        await collections.DeleteStructureCoreAsync(id, token);
                    break;
                case MediaDeletionOperation.CollectionMembership:
                    await new MediaCollectionService(context).RemoveMembershipsCoreAsync(plan.Request.OwnerId!.Value, plan.Request.Ids, token);
                    break;
                case MediaDeletionOperation.Playlists:
                    context.Playlists.RemoveRange(await context.Playlists.Where(item => plan.PlaylistIds.Contains(item.Id)).ToListAsync(token));
                    break;
                case MediaDeletionOperation.PlaylistMembership:
                case MediaDeletionOperation.ClearPlaylist:
                    var playlists = new PlaylistService(context);
                    var playlistRevision = await context.Playlists.Where(x => x.Id == plan.Request.OwnerId!.Value).Select(x => x.Revision).SingleAsync(token);
                    if (plan.Request.Operation == MediaDeletionOperation.ClearPlaylist)
                        await playlists.ClearAsync(plan.Request.OwnerId!.Value, playlistRevision, token);
                    else
                        await playlists.RemoveItemsAsync(plan.Request.OwnerId!.Value, plan.EntryIds, playlistRevision, token);
                    break;
            }
            await context.SaveChangesAsync(token);
            if (owned is not null) await transaction.CommitAsync(token);
            else await transaction.ReleaseSavepointAsync(savepoint, token);
            return new MediaDeletionResult(plan.DeletedIds,
                plan.Request.Operation == MediaDeletionOperation.ClearPlaylist ? plan.EntryIds.Length : plan.Request.Ids.Count);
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

    private async Task<List<MediaItem>> PrepareRecordRemovalAsync(Guid[] ids, CancellationToken token)
    {
        var items = await context.MediaItems.Where(item => ids.Contains(item.Id)).ToListAsync(token);
        var images = await context.LinkedImages.Where(image => image.ItemId != null && ids.Contains(image.ItemId.Value)).ToListAsync(token);
        context.LinkedImages.RemoveRange(images);
        foreach (var item in items) item.SetDefaultFileId(null);
        return items;
    }

    private async Task<Plan> BuildPlanAsync(MediaDeletionRequest input, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!Enum.IsDefined(input.Operation) || input.Ids is null || input.Ids.Any(id => id == Guid.Empty))
            throw new ArgumentException("A valid deletion operation and nonempty ids are required.", nameof(input));
        var request = input with { Ids = input.Ids.Distinct().Order().ToArray() };
        var membership = request.Operation is MediaDeletionOperation.CollectionMembership or MediaDeletionOperation.PlaylistMembership or MediaDeletionOperation.ClearPlaylist;
        if (membership != (request.OwnerId is not null) || request.OwnerId == Guid.Empty ||
            (request.Operation != MediaDeletionOperation.ClearPlaylist && request.Ids.Count == 0) ||
            (request.Operation == MediaDeletionOperation.ClearPlaylist && request.Ids.Count != 0))
            throw new ArgumentException("The deletion scope is invalid.", nameof(input));

        var deleted = new Dictionary<Guid, MediaItem>();
        var affected = new Dictionary<Guid, MediaItem>();
        var entries = new List<PlaylistItem>();
        var playlists = new List<Playlist>();
        if (request.Operation is MediaDeletionOperation.Playlists or MediaDeletionOperation.PlaylistMembership or MediaDeletionOperation.ClearPlaylist)
        {
            var ids = request.Operation == MediaDeletionOperation.Playlists ? request.Ids : new[] { request.OwnerId!.Value };
            playlists = await context.Playlists.AsNoTracking().Where(item => ids.Contains(item.Id)).ToListAsync(token);
            if (playlists.Count != ids.Count) throw new KeyNotFoundException("A playlist no longer exists.");
            entries = await context.PlaylistItems.AsNoTracking().Where(item => ids.Contains(item.PlaylistId) &&
                (request.Operation != MediaDeletionOperation.PlaylistMembership || request.Ids.Contains(item.Id))).ToListAsync(token);
            if (request.Operation == MediaDeletionOperation.PlaylistMembership && entries.Count != request.Ids.Count)
                throw new KeyNotFoundException("A selected playlist entry no longer belongs to this playlist.");
        }
        else
        {
            var ids = request.Operation == MediaDeletionOperation.CollectionMembership ? new[] { request.OwnerId!.Value } : request.Ids;
            var targets = await context.MediaItems.AsNoTracking().Where(item => ids.Contains(item.Id)).ToListAsync(token);
            if (targets.Count != ids.Count) throw new KeyNotFoundException("A selected media record no longer exists.");
            foreach (var target in targets)
            {
                affected[target.Id] = target;
                if (request.Operation == MediaDeletionOperation.LibraryRecords)
                {
                    deleted[target.Id] = target;
                    var pending = new Queue<MediaItem>();
                    pending.Enqueue(target);
                    while (pending.TryDequeue(out var parent))
                    {
                        if (!IsCollection(parent.Kind)) continue;
                        foreach (var member in await Members(parent).AsNoTracking().ToListAsync(token))
                            if (deleted.TryAdd(member.Id, member)) pending.Enqueue(member);
                    }
                }
                else
                {
                    if (!IsCollection(target.Kind)) throw new InvalidOperationException("The target is not a supported collection.");
                    var members = await Members(target).AsNoTracking().ToListAsync(token);
                    if (target.Kind == MediaItemKind.MusicAlbum && (request.Operation == MediaDeletionOperation.CollectionMembership || members.Count > 0))
                        throw new InvalidOperationException(MusicAlbumRules.Required);
                    if (request.Operation == MediaDeletionOperation.CollectionMembership)
                    {
                        members = members.Where(item => request.Ids.Contains(item.Id)).ToList();
                        if (members.Count != request.Ids.Count || members.Any(item => IsCollection(item.Kind)))
                            throw new InvalidOperationException("Selected media no longer belongs to this collection.");
                    }
                    else deleted[target.Id] = target;
                    foreach (var member in members)
                    {
                        affected[member.Id] = member;
                        if (request.Operation == MediaDeletionOperation.CollectionStructure && target.Kind == MediaItemKind.TvSeries && member.Kind == MediaItemKind.TvSeason)
                            deleted[member.Id] = member;
                    }
                }
            }
        }
        foreach (var pair in deleted) affected[pair.Key] = pair.Value;
        var deletedIds = deleted.Keys.Order().ToArray();
        var versionFiles = context.VersionParts.Where(part => deletedIds.Contains(part.Version.ItemId))
            .Select(part => new { Id = part.FileId, MediaItemId = (Guid?)part.Version.ItemId });
        var attachmentFiles = context.FileAttachments.Join(context.VersionParts,
            link => link.OwnerFileId, part => part.FileId, (link, part) => new { link.AttachmentFileId, part.Version.ItemId })
            .Where(value => deletedIds.Contains(value.ItemId))
            .Select(value => new { Id = value.AttachmentFileId, MediaItemId = (Guid?)value.ItemId });
        var documentFiles = context.MediaMetadataDocuments.Where(document => deletedIds.Contains(document.ItemId))
            .Select(document => new { Id = document.FileId, MediaItemId = (Guid?)document.ItemId });
        var files = await versionFiles.Union(attachmentFiles).Union(documentFiles).ToListAsync(token);
        var relatedRevisions = await new MediaLibraryService(context).ReadReclassificationRevisionsAsync(affected.Keys.ToArray(), token);
        var referencingPlaylists = await context.Playlists.AsNoTracking()
            .Where(list => list.Items.Any(entry => deletedIds.Contains(entry.ItemId)))
            .Select(list => new { list.Id, list.Revision }).ToListAsync(token);
        // Include affected membership and revisions, so confirmation cannot silently expand in scope.
        var fingerprint = JsonSerializer.Serialize(new
        {
            request,
            Deleted = deletedIds,
            RelatedRevisions = relatedRevisions.OrderBy(pair => pair.Key),
            ReferencingPlaylists = referencingPlaylists.OrderBy(list => list.Id),
            Affected = affected.Values.OrderBy(item => item.Id).Select(item => new { item.Id, item.Kind, item.Name, item.Revision, ParentId=(item.Membership == null ? (Guid?)null : item.Membership.ParentId) }),
            Playlists = playlists.OrderBy(item => item.Id).Select(item => new { item.Id, item.Name, item.Revision }),
            Entries = entries.OrderBy(item => item.Id).Select(item => new { item.Id, item.ItemId, item.PlaylistId }),
            Files = files.OrderBy(file => file.Id).ThenBy(file => file.MediaItemId)
        });
        var preview = new MediaDeletionPreview
        {
            Token = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(fingerprint))),
            MediaCount = deleted.Values.Count(item => !IsCollection(item.Kind)),
            CollectionCount = deleted.Values.Count(item => IsCollection(item.Kind)),
            PlaylistCount = request.Operation == MediaDeletionOperation.Playlists ? playlists.Count : 0,
            MembershipCount = request.Operation == MediaDeletionOperation.CollectionMembership ? request.Ids.Count : entries.Count,
            PreservedMediaCount = affected.Values.Count(item => !deleted.ContainsKey(item.Id) && !IsCollection(item.Kind)),
            FileCount = files.Select(file => file.Id).Distinct().Count()
        };
        return new Plan(request, preview, deletedIds, entries.Select(item => item.Id).Order().ToArray(), playlists.Select(item => item.Id).ToArray());
    }

    private IQueryable<MediaItem> Members(MediaItem owner) => owner.Kind switch
    {
        MediaItemKind.MusicAlbum => context.MusicTracks.Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == owner.Id),
        MediaItemKind.AudioBookSeries => context.AudioBooks.Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == owner.Id),
        MediaItemKind.Radio => context.RadioEpisodes.Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == owner.Id),
        MediaItemKind.MovieSeries => context.Movies.Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == owner.Id),
        MediaItemKind.TvSeason => context.TvEpisodes.Where(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == owner.Id),
        MediaItemKind.TvSeries => context.MediaItems.Where(item =>
            context.TvSeasons.Where(season => (season.Membership == null ? (Guid?)null : season.Membership.ParentId) == owner.Id).Select(season => season.Id).Contains(item.Id) ||
            context.TvEpisodes.Where(episode => (episode.Ancestry == null ? (Guid?)null : episode.Ancestry.RootId) == owner.Id ||
                context.TvSeasons.Any(season => season.Id == (episode.Membership == null ? (Guid?)null : episode.Membership.ParentId) && (season.Membership == null ? (Guid?)null : season.Membership.ParentId) == owner.Id))
                .Select(episode => episode.Id).Contains(item.Id)),
        _ => context.MediaItems.Where(item => false)
    };

    private static bool IsCollection(MediaItemKind kind) => kind is MediaItemKind.MusicAlbum or MediaItemKind.AudioBookSeries or
        MediaItemKind.Radio or MediaItemKind.MovieSeries or MediaItemKind.TvSeason or MediaItemKind.TvSeries;
}

internal sealed class MediaDeletionChangedException() : InvalidOperationException("Deletion scope changed. Preview and confirm again.");
