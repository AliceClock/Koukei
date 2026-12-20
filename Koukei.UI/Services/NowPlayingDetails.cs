using System;
using Koukei.Application.Models;

namespace Koukei.UI.Services;

// Both desktop surfaces can receive a new queue item before the decoder publishes its tags.
internal readonly record struct NowPlayingDetails(Guid Entry, MediaLibraryItemKind Kind,
    string Title, string? Artist, string? Album, string? ThumbnailPath, byte[]? AlbumArt)
{
    public static NowPlayingDetails? From(PlaybackSnapshot state, AudioPlayerSession audio)
    {
        if (state.CurrentItem is not { } item) return null;
        var tags = item.Kind == MediaLibraryItemKind.Audio ? audio.MetadataFor(state.SessionId) : null;
        return new(item.QueueEntryId, item.Kind, item.ReadFileTags && !string.IsNullOrWhiteSpace(tags?.Title) ? tags.Title : item.Title,
            item.Artist ?? (item.MediaId == null ? tags?.Artist : null), item.Album ?? tags?.Album,
            item.ThumbnailPath, tags?.AlbumArt);
    }
}
