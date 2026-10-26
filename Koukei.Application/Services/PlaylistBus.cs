using Koukei.Application.Models;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;

namespace Koukei.Application.Services;

internal sealed class PlaylistBus(
    PlaylistService playlists,
    MediaFileService mediaFiles,
    UserMediaStateService userMediaState, MediaContentChangeNotifier changes) : IPlaylistBus
{
    public async Task<IReadOnlyList<PlaylistSummary>> ListAsync(CancellationToken cancellationToken = default)
    {
        var summaries = await playlists.ListAsync(cancellationToken);
        return summaries.Select(summary => new PlaylistSummary
            {
                Id = summary.Id,
                Revision = summary.Revision,
                Name = summary.Name,
                Description = summary.Description,
                ItemCount = summary.ItemCount,
                AudioItemCount = summary.AudioItemCount,
                ThumbnailPaths = summary.ThumbnailPaths,
                DateCreated = summary.DateCreated,
                DateLastSaved = summary.DateLastSaved
            })
            .ToList();
    }

    public async Task<PlaylistDetail?> GetAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var playlist = await playlists.GetAsync(id, cancellationToken);
        if (playlist is null)
        {
            return null;
        }

        var orderedItems = playlist.Items
            .OrderBy(item => item.SortOrder)
            .ThenBy(item => item.DateAdded)
            .ToArray();
        var paths = orderedItems
            .Select(item => GetPrimaryMediaFile(item.Item)?.Path)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Cast<string>()
            .ToArray();
        var mediaItems = await mediaFiles.GetPlaybackItemsByPathsAsync(paths, cancellationToken);
        var mediaById = mediaItems.GroupBy(item => (item.MediaItemId, item.VersionId, item.VersionPartId)).ToDictionary(group => group.Key, group => group.First());
        var states = await userMediaState.GetManyAsync(
            orderedItems.Select(item => item.ItemId).ToArray(),
            cancellationToken);
        var statesByItemId = states.ToDictionary(state => state.ItemId);

        return new PlaylistDetail
        {
            Id = playlist.Id,
            Revision = playlist.Revision,
            Name = playlist.Name,
            Description = playlist.Description,
            DateCreated = playlist.DateCreated,
            DateLastSaved = playlist.DateLastSaved,
            Items = orderedItems.Select(item =>
            {
                var version = MediaVersionSelection.Select(item.Item);
                var part = MediaVersionSelection.Part(version);
                mediaById.TryGetValue((item.ItemId, version?.Id, part?.Id), out var media);
                statesByItemId.TryGetValue(item.ItemId, out var state);
                var fallbackFile = GetPrimaryMediaFile(item.Item);
                var path = media?.Path ?? fallbackFile?.Path ?? string.Empty;
                return new PlaylistMediaItem
                {
                    VersionId = version?.Id, VersionPartId = part?.Id,
                    PrimaryCategory = item.Item.PrimaryCategory, ContentForm = item.Item.ContentForm,
                    PlaylistItemId = item.Id,
                    MediaId = item.ItemId,
                    Title = string.IsNullOrWhiteSpace(media?.Name)
                        ? item.Item.Name
                        : media.Name,
                    Path = path,
                    Attachments = media?.Attachments
                        .Select(MediaBusMapper.ToBusAttachment)
                        .ToList() ?? fallbackFile?.AttachmentLinks
                        .Where(attachment => attachment.AttachmentFile.Availability is
                            Koukei.Data.Enums.MediaFileAvailability.Available or
                            Koukei.Data.Enums.MediaFileAvailability.Unmanaged)
                        .OrderBy(attachment => attachment.SortOrder)
                        .ThenBy(attachment => attachment.Id)
                        .Select(MediaBusMapper.ToBusAttachment)
                        .ToList() ?? [],
                    Kind = version is not null ? (MediaLibraryItemKind)(int)version.MediaClass : ToBusKind(item.Item.Kind),
                    Duration = media?.DurationSeconds is > 0 and var duration
                        ? TimeSpan.FromSeconds(duration)
                        : null,
                    Artist = media?.Artist,
                    Album = media?.Album,
                    ThumbnailPath = media?.ThumbnailPath,
                    PlaybackPosition = version?.UserState is { } versionState && versionState.PartId == part?.Id && versionState.PlaybackPositionTicks is >= 0 and var ticks
                        ? TimeSpan.FromTicks(ticks)
                        : null,
                    SortOrder = item.SortOrder,
                    DateAdded = item.DateAdded,
                    Note = item.Note
                };
            }).ToArray()
        };
    }

    private static MediaFile? GetPrimaryMediaFile(MediaItem item) => MediaVersionSelection.Part(MediaVersionSelection.Select(item))?.File;

    public async Task<PlaylistSummary> CreateAsync(
        string name,
        string? description = null,
        CancellationToken cancellationToken = default)
    {
        var playlist = await WithCommitAsync(() => playlists.CreateAsync(name, description, cancellationToken), _ => true);
        return ToSummary(playlist);
    }

    public async Task<PlaylistSummary> UpdateAsync(
        Guid id,
        long expectedRevision,
        string name,
        string? description = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var playlist = await WithCommitAsync(() => playlists.UpdateAsync(id, expectedRevision, name, description, cancellationToken), value => value.Revision != expectedRevision);
            return ToSummary(playlist);
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException) { throw new PlaylistConflictException(); }
    }

    public Task<bool> DeleteAsync(Guid id, long expectedRevision, CancellationToken cancellationToken = default)
    {
        return WithCommitAsync(() => playlists.DeleteAsync(id, expectedRevision, cancellationToken), value => value);
    }

    public async Task<PlaylistItemsAddResult> AddItemsAsync(
        Guid playlistId,
        IReadOnlyCollection<Guid> itemIds,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var result = await WithCommitAsync(() => playlists.AddItemsAsync(playlistId, itemIds, expectedRevision, cancellationToken), value => value.AddedCount > 0);
        return new PlaylistItemsAddResult
        {
            Revision = result.Revision,
            AddedCount = result.AddedCount,
            DuplicateCount = result.DuplicateCount,
            MissingCount = result.MissingCount
        };
    }

    public Task<bool> RemoveItemAsync(
        Guid playlistItemId,
        long expectedRevision,
        CancellationToken cancellationToken = default) =>
        WithCommitAsync(() => playlists.RemoveItemAsync(playlistItemId, expectedRevision, cancellationToken), value => value);

    public async Task<bool> MoveItemAsync(
        Guid playlistItemId,
        int newSortOrder,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        try { return await WithCommitAsync(() => playlists.MoveItemAsync(playlistItemId, newSortOrder, expectedRevision, cancellationToken), value => value); }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException) { throw new PlaylistConflictException(); }
    }

    public Task<int> ClearAsync(
        Guid playlistId,
        long expectedRevision,
        CancellationToken cancellationToken = default) =>
        WithCommitAsync(() => playlists.ClearAsync(playlistId, expectedRevision, cancellationToken), value => value > 0);

    private async Task<T> WithCommitAsync<T>(Func<Task<T>> action, Func<T, bool> changed)
    {
        var ownsCommit = !playlists.HasTransaction;
        var result = await WithConflictAsync(action);
        if (ownsCommit && changed(result)) changes.Publish();
        return result;
    }

    private static async Task<T> WithConflictAsync<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException) { throw new PlaylistConflictException(); }
    }

    private static PlaylistSummary ToSummary(Playlist playlist)
    {
        return new PlaylistSummary
        {
            Id = playlist.Id,
            Revision = playlist.Revision,
            Name = playlist.Name,
            Description = playlist.Description,
            ItemCount = playlist.Items.Count,
            AudioItemCount = playlist.Items.Count(item => MediaVersionSelection.Select(item.Item) is { } version
                ? version.MediaClass == MediaType.Audio : item.Item is Koukei.Data.Entities.Audio.Audio),
            DateCreated = playlist.DateCreated,
            DateLastSaved = playlist.DateLastSaved
        };
    }

    private static MediaLibraryItemKind ToBusKind(MediaItemKind kind)
    {
        return kind switch
        {
            MediaItemKind.Audio or
            MediaItemKind.AudioRecording or
            MediaItemKind.Music or
            MediaItemKind.AudioBook or
            MediaItemKind.RadioEpisode => MediaLibraryItemKind.Audio,
            MediaItemKind.Video or
            MediaItemKind.VideoRecording or
            MediaItemKind.Movie or
            MediaItemKind.TvEpisode or
            MediaItemKind.MusicVideo => MediaLibraryItemKind.Video,
            MediaItemKind.Image or
            MediaItemKind.Photo or
            MediaItemKind.Illustration => MediaLibraryItemKind.Image,
            _ => MediaLibraryItemKind.Unknown
        };
    }
}
