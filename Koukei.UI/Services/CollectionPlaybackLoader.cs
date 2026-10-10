using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Helpers;

namespace Koukei.UI.Services;

internal sealed record CollectionPlayback(IReadOnlyList<PlaybackQueueEntry> Entries, int MissingCount);

internal static class CollectionPlaybackLoader
{
    internal static async Task<CollectionPlayback> LoadAsync(
        IMediaCollectionBus collections, Guid id, CancellationToken cancellationToken)
    {
        var entries = new List<PlaybackQueueEntry>();
        var missing = 0;
        string? cursor = null;
        while (true)
        {
            var page = await collections.GetItemsAsync(new MediaCollectionItemsQuery
            {
                CollectionId = id, Cursor = cursor, Take = 100
            }, cancellationToken);
            foreach (var item in page.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(item.Path) || !File.Exists(item.Path)) { missing++; continue; }
                entries.Add(new PlaybackQueueEntry(item.Id, item.Name, item.Path, item.Kind,
                    item.Artist, item.Album, item.ThumbnailPath, item.PlaybackPosition,
                    MediaAttachmentSelector.FindPreferredPath(item.Attachments, item.Kind)));
            }
            cursor = page.NextCursor;
            if (page.Items.Count == 0 || cursor is null) return new(entries, missing);
        }
    }
}
