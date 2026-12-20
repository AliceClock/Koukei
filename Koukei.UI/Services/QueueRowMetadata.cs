using System;
using Koukei.Application.Models;

namespace Koukei.UI.Services;

// Exclude position and selection so playback ticks can reuse existing rows and keyboard focus.
internal readonly record struct QueueRowMetadata(Guid EntryId, string Title, string FilePath,
    MediaLibraryItemKind Kind, string? Artist, string? ThumbnailPath, bool IsOffline, bool IsResumeTarget)
{
    internal static QueueRowMetadata From(PlaybackQueueItem item) =>
        new(item.QueueEntryId, item.Title, item.FilePath, item.Kind, item.Artist, item.ThumbnailPath, item.IsOffline, item.IsResumeTarget);
}
