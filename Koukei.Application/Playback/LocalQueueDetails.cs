namespace Koukei.Application.Playback;

internal readonly record struct LocalTrackTags(string Title, string? Artist, string? Album);

internal sealed partial class PlaybackQueueState
{
    internal bool ApplyNetworkTags(Koukei.Mpv.NetworkStatus? tags)
    {
        if (tags == null || Current is not { Network: not null } entry ||
            entry.Title == tags.Title && entry.Artist == tags.Artist && entry.Album == tags.Album) return false;
        _entries[CurrentIndex] = entry with { Title = tags.Title, Artist = tags.Artist, Album = tags.Album };
        _version++;
        return true;
    }

    internal bool ApplyTags(IReadOnlyDictionary<string, LocalTrackTags> tags)
    {
        var changed = false;
        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            if (!entry.IsLocalFile || entry.Kind != Koukei.Application.Models.MediaLibraryItemKind.Audio || entry.Cue != null || entry.IsOffline || !tags.TryGetValue(entry.FilePath, out var tag)) continue;
            if (entry.Title == tag.Title && entry.Artist == tag.Artist && entry.Album == tag.Album) continue;
            _entries[i] = entry with { Title = tag.Title, Artist = tag.Artist, Album = tag.Album };
            changed = true;
        }
        if (changed) _version++;
        return changed;
    }
}

public sealed partial class PlaybackCoordinator
{
    internal void ApplyLocalTags(IReadOnlyDictionary<string, LocalTrackTags> tags)
    {
        lock (_queueLock) if (!_queue.ApplyTags(tags)) return;
        // Metadata is not a change of playback order: never rebuild gapless preloads.
        PlaybackQueueChanged?.Invoke(this, EventArgs.Empty);
        SnapshotChanged?.Invoke(this, new(Snapshot));
    }
}
