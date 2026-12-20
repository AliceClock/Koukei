namespace Koukei.Application.Playback;

internal sealed record QueueUnit(Guid Id, string Title, bool Current, Guid[] Entries)
{
    public override string ToString() => Current ? "▶  " + Title : Title;
}

internal sealed partial class PlaybackQueueState
{
    internal QueueUnit[] CaptureEdit()
    {
        var groups = new List<QueueUnit>();
        for (var start = 0; start < _entries.Count;)
        {
            var end = start;
            while (VersionPlaybackQueue.Adjacent(_entries, end, 1) >= 0) end++;
            var item = _entries[start];
            var ids = _entries.GetRange(start, end - start + 1).Select(e => e.QueueEntryId).ToArray();
            groups.Add(new(item.QueueEntryId, item.Title, CurrentIndex >= start && CurrentIndex <= end, ids));
            start = end + 1;
        }
        return groups.ToArray();
    }

    // Reject a stale dialog before mutating anything. Metadata and progress can keep changing.
    internal bool ApplyEdit(QueueUnit[] original, IReadOnlyList<Guid> order)
    {
        var groups = CaptureEdit();
        if (groups.Length != original.Length || order.Distinct().Count() != order.Count) return false;
        for (var i = 0; i < groups.Length; i++)
            if (groups[i].Current != original[i].Current || !groups[i].Entries.SequenceEqual(original[i].Entries)) return false;
        var lookup = groups.ToDictionary(row => row.Id);
        var selected = Current?.QueueEntryId;
        if (order.Any(id => !lookup.ContainsKey(id)) ||
            groups.Any(row => row.Current && !order.Contains(row.Id))) return false;
        var items = _entries.ToDictionary(e => e.QueueEntryId);
        var ids = order.SelectMany(id => lookup[id].Entries).ToArray();
        if (ids.SequenceEqual(_entries.Select(e => e.QueueEntryId))) return true;
        _entries.Clear();
        _entries.AddRange(ids.Select(id => items[id]));
        CurrentIndex = selected is { } playing ? IndexOf(playing) : -1;
        _played.IntersectWith(ids);
        if (_resumeId.HasValue && !Contains(_resumeId.Value)) _resumeId = null;
        Changed();
        return true;
    }
}

public sealed partial class PlaybackCoordinator
{
    internal QueueUnit[] CaptureQueueEdit()
    {
        lock (_queueLock) return _queue.CaptureEdit();
    }

    internal bool ApplyQueueEdit(QueueUnit[] original, IReadOnlyList<Guid> order)
    {
        lock (_queueLock) if (!_queue.ApplyEdit(original, order)) return false;
        RaisePlaybackQueueChanged();
        return true;
    }
}
