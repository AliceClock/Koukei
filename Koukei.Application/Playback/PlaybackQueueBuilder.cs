using Koukei.Application.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.Application.Playback;

public sealed record PlaybackQueueSelection(
    Guid Id,
    string Title,
    string FilePath,
    MediaLibraryItemKind Kind,
    string? Artist,
    string? Album,
    string? ThumbnailPath,
    TimeSpan? PlaybackPosition,
    string? PreferredAttachmentPath, Guid? VersionId = null, Guid? VersionPartId = null);

public sealed record PlaybackQueueEntry(
    Guid? MediaId,
    string Title,
    string FilePath,
    MediaLibraryItemKind Kind,
    string? Artist = null,
    string? Album = null,
    string? ThumbnailPath = null,
    TimeSpan? PlaybackPosition = null,
    string? PreferredAttachmentPath = null,
    int? PreferredAudioFfIndex = null,
    int? PreferredSubtitleFfIndex = null,
    bool DisableSubtitles = false,
    Guid? MediaFileId = null,
    IReadOnlyList<string>? AvailableSubtitlePaths = null,
    Guid? VersionPartId = null,
    Guid? VersionId = null,
    Guid? VersionSequenceId = null)
{
    public Guid QueueEntryId { get; init; } = Guid.NewGuid();
    public Guid? RequestId { get; init; }
    internal Koukei.Mpv.NetworkMedia? Network { get; init; }
    internal bool IsOffline { get; init; }
    internal bool IsLocalFile { get; init; }
    internal Koukei.Audio.CueTrack? Cue { get; init; }
}

public static class PlaybackQueueIdentity
{
    public static bool SameSelection(PlaybackQueueEntry left, PlaybackQueueEntry right) =>
        left.Kind == right.Kind && left.MediaId == right.MediaId && left.VersionPartId == right.VersionPartId && left.Cue == right.Cue &&
        (left.VersionPartId is not null || string.Equals(left.FilePath, right.FilePath, StringComparison.OrdinalIgnoreCase));

    public static PlaybackQueueEntry ReuseSelection(PlaybackQueueEntry existing, PlaybackQueueEntry requested) =>
        SameSelection(existing, requested)
            ? requested with { QueueEntryId = existing.QueueEntryId, VersionSequenceId = existing.VersionSequenceId, VersionId = requested.VersionId ?? existing.VersionId }
            : requested;

    public static PlaybackQueueEntry? Match(IEnumerable<PlaybackQueueEntry> candidates,
        Guid? mediaId, Guid? partId, string path, MediaLibraryItemKind kind)
    {
        var groups = candidates.Where(item => item.MediaId is not null && item.Kind == kind &&
                string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase) &&
                (mediaId is null || item.MediaId == mediaId) &&
                (partId is null || item.VersionPartId == partId))
            .GroupBy(item => (item.MediaId, item.VersionPartId)).Take(2).ToArray();
        return groups.Length == 1 ? groups[0].Last() : null;
    }
}

public sealed record PlaybackQueueContext(
    MediaLibraryItemKind Kind,
    IReadOnlyList<PlaybackQueueEntry> Items,
    int StartIndex);

public sealed class PlaybackQueueBuilder
{
    public Task<PlaybackQueueContext> BuildDisplayedQueueAsync(
        IReadOnlyList<PlaybackQueueSelection> displayedItems,
        Guid selectedId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(displayedItems);
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = displayedItems.ToArray();

        return Task.Run(
            () => BuildDisplayedQueue(snapshot, selectedId, cancellationToken),
            cancellationToken);
    }

    private static PlaybackQueueContext BuildDisplayedQueue(
        IReadOnlyList<PlaybackQueueSelection> displayedItems,
        Guid selectedId,
        CancellationToken cancellationToken)
    {
        var selectedItem = displayedItems.FirstOrDefault(item => item.Id == selectedId)
            ?? throw new InvalidOperationException("The selected media item is not in the displayed library view.");
        if (string.IsNullOrWhiteSpace(selectedItem.FilePath) || !File.Exists(selectedItem.FilePath))
        {
            throw new FileNotFoundException("The selected media file does not exist.", selectedItem.FilePath);
        }

        var entries = new List<PlaybackQueueEntry>(displayedItems.Count);
        var queuedItems = new HashSet<Guid>();
        var startIndex = -1;
        foreach (var item in displayedItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.Kind is not (MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video) ||
                string.IsNullOrWhiteSpace(item.FilePath) ||
                !File.Exists(item.FilePath) ||
                !queuedItems.Add(item.Id))
            {
                continue;
            }

            if (item.Id == selectedId)
            {
                startIndex = entries.Count;
            }

            entries.Add(new PlaybackQueueEntry(
                item.Id,
                ResolveTitle(item.Title, item.FilePath),
                item.FilePath,
                item.Kind,
                item.Artist,
                item.Album,
                item.ThumbnailPath,
                item.PlaybackPosition,
                item.PreferredAttachmentPath, VersionId: item.VersionId, VersionPartId: item.VersionPartId));
        }

        if (startIndex < 0)
        {
            throw new InvalidOperationException("The selected media file was not included in the playback queue.");
        }

        return new PlaybackQueueContext(
            selectedItem.Kind,
            entries,
            startIndex);
    }

    private static string ResolveTitle(string? title, string filePath)
    {
        return string.IsNullOrWhiteSpace(title)
            ? Path.GetFileNameWithoutExtension(filePath)
            : title.Trim();
    }

}
