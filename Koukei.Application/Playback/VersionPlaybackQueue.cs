using System;
using System.Collections.Generic;
using System.Linq;

namespace Koukei.Application.Playback;

internal sealed record VersionQueueExpansion(IReadOnlyList<PlaybackQueueEntry> Items, int CurrentIndex, IReadOnlyList<int> IndexMap);

internal static class VersionPlaybackQueue
{
    public static VersionQueueExpansion Expand(IReadOnlyList<PlaybackQueueEntry> queue, int currentIndex,
        IReadOnlyList<PlaybackQueueEntry> parts)
    {
        if (currentIndex < 0 || currentIndex >= queue.Count) throw new ArgumentOutOfRangeException(nameof(currentIndex));
        var current = queue[currentIndex];
        if (current.VersionSequenceId is not null)
            return new(queue, currentIndex, Enumerable.Range(0, queue.Count).ToArray());
        if (parts.Count == 0 || current.VersionId is null || current.VersionPartId is null ||
            parts.Any(part => part.MediaId != current.MediaId || part.Kind != current.Kind || part.VersionId != current.VersionId || part.VersionPartId is null) ||
            parts.Select(part => part.VersionPartId).Distinct().Count() != parts.Count)
            throw new InvalidOperationException("A playback sequence must contain distinct parts of one explicit version.");
        var selected = parts.ToList().FindIndex(part => part.VersionPartId == current.VersionPartId);
        if (selected < 0) throw new InvalidOperationException("The selected part no longer belongs to this version.");
        var left = currentIndex; var firstPart = selected;
        while (left > 0 && firstPart > 0 && SamePart(queue[left - 1], parts[firstPart - 1])) { left--; firstPart--; }
        var right = currentIndex; var lastPart = selected;
        while (right + 1 < queue.Count && lastPart + 1 < parts.Count && SamePart(queue[right + 1], parts[lastPart + 1])) { right++; lastPart++; }
        var sequenceId = Guid.NewGuid();
        var expanded = parts.Select((part, index) => (index == selected ? current : part) with { VersionSequenceId = sequenceId }).ToArray();
        var result = queue.Take(left).Concat(expanded).Concat(queue.Skip(right + 1)).ToArray();
        var delta = parts.Count - (right - left + 1);
        var map = Enumerable.Range(0, queue.Count).Select(index => index < left ? index : index > right ? index + delta : left + firstPart + index - left).ToArray();
        return new(result, left + selected, map);
    }

    private static bool SamePart(PlaybackQueueEntry left, PlaybackQueueEntry right) =>
        left.VersionSequenceId is null && left.MediaId == right.MediaId && left.VersionPartId == right.VersionPartId;

    public static int Adjacent(IReadOnlyList<PlaybackQueueEntry> queue, int currentIndex, int direction)
    {
        var next = currentIndex + direction;
        return currentIndex >= 0 && currentIndex < queue.Count && next >= 0 && next < queue.Count &&
            queue[currentIndex].VersionSequenceId is { } sequence && queue[next].VersionSequenceId == sequence ? next : -1;
    }

    public static int First(IReadOnlyList<PlaybackQueueEntry> queue, int index)
    {
        while (Adjacent(queue, index, -1) is >= 0 and var previous) index = previous;
        return index;
    }

    public static bool IsStart(IReadOnlyList<PlaybackQueueEntry> queue, int index) => Adjacent(queue, index, -1) < 0;

    public static int UnitCount(IReadOnlyList<PlaybackQueueEntry> queue) => Enumerable.Range(0, queue.Count).Count(index => IsStart(queue, index));

    public static int CompletionTarget(IReadOnlyList<PlaybackQueueEntry> queue, int index, bool repeatOne)
    {
        var next = Adjacent(queue, index, 1);
        return next >= 0 ? next : repeatOne && index >= 0 && index < queue.Count && queue[index].VersionSequenceId is not null
            ? First(queue, index) : -1;
    }

    public static bool IsShuffleCandidate(IReadOnlyList<PlaybackQueueEntry> queue, int current, int candidate, IReadOnlySet<int> visited) =>
        candidate != current && !visited.Contains(candidate) && IsStart(queue, candidate) &&
        !(current >= 0 && current < queue.Count && queue[current].VersionSequenceId is { } sequence && queue[candidate].VersionSequenceId == sequence);
}
