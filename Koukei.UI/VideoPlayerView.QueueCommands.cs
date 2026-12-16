using Koukei.Application.Models;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    // Keep the original index-based entry points for callers. Resolve indexes once,
    // then use the coordinator's entry IDs so a later edit cannot retarget a command.
    private static PlaybackCoordinator Coordinator =>
        s_current?._playbackCoordinator ?? App.Services.GetRequiredService<PlaybackCoordinator>();

    public static event EventHandler? VideoQueueChanged
    {
        add => Coordinator.PlaybackQueueChanged += value;
        remove => Coordinator.PlaybackQueueChanged -= value;
    }

    public static Task ShowAsync(string title, string filePath)
    {
        var current = Coordinator.PlaybackQueue.FirstOrDefault(item => item.Kind == MediaLibraryItemKind.Video &&
            string.Equals(item.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        return current is null
            ? Coordinator.PlayItemAsync(new(null, title, filePath, MediaLibraryItemKind.Video))
            : PlayQueueEntryAsync(current);
    }

    public static Task ShowPlaylistAsync(
        IReadOnlyList<(string Title, string FilePath)> items,
        int startIndex = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        return Coordinator.PlayPlaylistAsync(
            items.Select(item => new PlaybackQueueEntry(null, item.Title, item.FilePath, MediaLibraryItemKind.Video)).ToArray(),
            startIndex, cancellationToken);
    }

    public static Task EnqueueAsync(string title, string filePath) =>
        Coordinator.EnqueueItemAsync(new(null, title, filePath, MediaLibraryItemKind.Video));

    public static IReadOnlyList<VideoQueueItem> GetCurrentQueue() =>
        Coordinator.PlaybackQueue.Select(item => new VideoQueueItem(item.Title, item.FilePath, item.IsCurrent)).ToArray();

    public static Task PlayQueueItemAsync(int index) =>
        Coordinator.PlaybackQueue.ElementAtOrDefault(index) is { } item ? PlayQueueEntryAsync(item) : Task.CompletedTask;

    private static Task PlayQueueEntryAsync(PlaybackQueueItem item) =>
        item.IsCurrent && s_current is { _isClosed: false, _isClosing: false }
            ? ShowCurrentAsync()
            : Coordinator.PlayQueueItemAsync(item.QueueEntryId);

    public static Task RemoveQueueItemAsync(int index) =>
        Coordinator.PlaybackQueue.ElementAtOrDefault(index) is { } item
            ? Coordinator.RemoveQueueItemAsync(item.QueueEntryId)
            : Task.CompletedTask;

    public static Task ClearQueueAsync() => Coordinator.ClearQueueAsync();

    public static Task MoveQueueItemAsync(int index, int targetIndex)
    {
        var items = Coordinator.PlaybackQueue;
        if (index == targetIndex || index < 0 || index >= items.Count || targetIndex < 0 || targetIndex >= items.Count)
            return Task.CompletedTask;

        return Coordinator.MoveQueueItemAsync(items[index].QueueEntryId, items[targetIndex].QueueEntryId,
            index < targetIndex ? QueuePlacement.After : QueuePlacement.Before);
    }
}
