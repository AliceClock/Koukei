using System.Security.Cryptography;
using System.Text;

namespace Koukei.Application.Playback;

// Keep queue.json backwards compatible. A stale sidecar (e.g. after a crash)
// must never select a position in a different sequence of paths.
internal sealed record LocalQueueContext(string Fingerprint, int Index,
    int[] Played, int[] Visited, int[] Previous, int[] Forward)
{
    public Dictionary<int, Koukei.Audio.CueTrack>? Cues { get; init; }
    internal static string Identify(string[] files) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', files))));
}

internal sealed partial class PlaybackQueueState
{
    // Restoring a queue does not activate a decoder or start a playback session.
    private Guid? _resumeId;

    public (string[] Files, LocalQueueContext Context) CaptureLocal()
    {
        var files = new List<string>();
        Dictionary<int, Koukei.Audio.CueTrack>? cues = null;
        var played = new List<int>();
        var selected = Current?.QueueEntryId ?? _resumeId;
        var index = -1;
        var local = new Dictionary<int, int>();
        for (int i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            if (entry.RequestId != null || entry.Network != null) continue;
            if (entry.Cue != null) (cues ??= [])[files.Count] = entry.Cue;
            if (entry.QueueEntryId == selected) index = files.Count;
            if (_played.Contains(entry.QueueEntryId)) played.Add(files.Count);
            if (IsShuffleEnabled) local[i] = files.Count;
            files.Add(entry.FilePath);
        }
        int[] Map(IEnumerable<int> indices) => indices.Where(local.ContainsKey).Select(i => local[i]).ToArray();
        var paths = files.ToArray();
        return (paths, new(LocalQueueContext.Identify(paths), index, played.ToArray(),
            Map(_shuffleVisitedIndices), Map(_shufflePreviousHistory), Map(_shuffleForwardHistory)) { Cues = cues });
    }

    public void RestoreLocal(IReadOnlyList<PlaybackQueueEntry> items, LocalQueueContext? saved)
    {
        Replace(items, -1);
        if (saved is null || saved.Fingerprint != LocalQueueContext.Identify(LocalFiles())) return;
        bool Valid(int i) => (uint)i < (uint)_entries.Count;
        bool Online(int i) => Valid(i) && !_entries[i].IsOffline;
        if (Valid(saved.Index)) _resumeId = _entries[saved.Index].QueueEntryId;
        foreach (var index in saved.Played ?? [])
            if (Valid(index)) _played.Add(_entries[index].QueueEntryId);
        if (!IsShuffleEnabled) return;
        _shuffleVisitedIndices.UnionWith((saved.Visited ?? []).Where(Online));
        _shufflePreviousHistory.AddRange((saved.Previous ?? []).Where(Online).TakeLast(MaximumShuffleHistoryLength));
        _shuffleForwardHistory.AddRange((saved.Forward ?? []).Where(Online).TakeLast(MaximumShuffleHistoryLength));
    }

    public bool Reconnect(IReadOnlyDictionary<Guid, string> paths)
    {
        var changed = false;
        for (int i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            if (!entry.IsOffline || !paths.TryGetValue(entry.QueueEntryId, out var path)) continue;
            _entries[i] = entry with { FilePath = path, Title = entry.Cue?.Title ?? Path.GetFileNameWithoutExtension(path),
                Artist = entry.Cue?.Artist, Album = entry.Cue?.Album, IsOffline = false };
            changed = true;
        }
        if (changed) Changed(resetShuffle: false);
        return changed;
    }
}

public sealed partial class PlaybackCoordinator
{
    internal (string[] Files, LocalQueueContext Context) CaptureLocalQueue()
    {
        lock (_queueLock) return _queue.CaptureLocal();
    }

    internal void RestoreLocalQueue(IReadOnlyList<PlaybackQueueEntry> items, LocalQueueContext? context)
    {
        lock (_queueLock)
        {
            if (!_queue.IsEmpty) return;
            _queue.RestoreLocal(items, context);
        }
        RaisePlaybackQueueChanged();
    }

    internal void ReconnectQueue(IReadOnlyDictionary<Guid, string> paths)
    {
        lock (_queueLock) if (!_queue.Reconnect(paths)) return;
        RaisePlaybackQueueChanged();
    }
}
