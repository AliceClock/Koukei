using System.Collections.Immutable;
using Koukei.Application.Models;

namespace Koukei.Application.Playback;

// All mutations and reads are serialized by PlaybackCoordinator's queue lock.
// Progress ticks can share both the immutable rows and navigation availability.
internal sealed class PlaybackQueueState
{
    private readonly List<PlaybackQueueEntry> _entries = [];
    private readonly HashSet<Guid> _played = [];
    private long _version;
    private long _projectedVersion = -1;
    private ImmutableArray<PlaybackQueueItem> _rows;
    private (bool Previous, bool Next)? _navigation;

    public int CurrentIndex { get; private set; } = -1;
    public PlaybackQueueEntry? Current => CurrentIndex >= 0 ? _entries[CurrentIndex] : null;
    public bool IsShuffleEnabled { get; private set; }
    public AudioRepeatMode RepeatMode { get; private set; }
    public bool IsEmpty => _entries.Count == 0;
    public bool Contains(Guid id) => IndexOf(id) >= 0;
    private int IndexOf(Guid id) => _entries.FindIndex(item => item.QueueEntryId == id);

    public ImmutableArray<PlaybackQueueItem> Rows
    {
        get
        {
            if (_projectedVersion != _version)
            {
                var builder = ImmutableArray.CreateBuilder<PlaybackQueueItem>(_entries.Count);
                for (var i = 0; i < _entries.Count; i++)
                    builder.Add(Project(i));
                _rows = builder.MoveToImmutable();
                _projectedVersion = _version;
            }
            return _rows;
        }
    }

    private PlaybackQueueItem Project(int index)
    {
        var item = _entries[index];
        return new PlaybackQueueItem(item.MediaId, item.Title, item.FilePath, item.Kind, index == CurrentIndex,
            item.Artist, item.Album, item.ThumbnailPath, item.PlaybackPosition, item.PreferredAttachmentPath)
        {
            QueueEntryId = item.QueueEntryId
        };
    }

    public void SetPosition(Guid id, TimeSpan? position)
    {
        int index = Current?.QueueEntryId == id ? CurrentIndex : IndexOf(id);
        if (index < 0 || _entries[index].PlaybackPosition == position) return;
        _entries[index] = _entries[index] with { PlaybackPosition = position };
        // A save can finish after a queue change. Never edit rows held by earlier snapshots.
        if (_projectedVersion == _version)
        {
            _rows = _rows.SetItem(index, Project(index));
            _projectedVersion = _version + 1;
        }
        _version++;
    }

    private void Changed(bool resetShuffle = true)
    {
        _version++;
        _navigation = null;
        if (resetShuffle) ResetShuffleState();
    }

    private void SelectIndex(int index, bool resetShuffle)
    {
        int previous = CurrentIndex;
        CurrentIndex = index;
        if (_projectedVersion == _version)
        {
            // Reuse the unchanged rows even when a large queue advances.
            if (previous != index)
            {
                var builder = _rows.ToBuilder();
                if (previous >= 0) builder[previous] = Project(previous);
                if (index >= 0) builder[index] = Project(index);
                _rows = builder.MoveToImmutable();
            }
            _projectedVersion = _version + 1;
        }
        Changed(resetShuffle);
    }

    public void Enqueue(IReadOnlyList<PlaybackQueueEntry> items)
    {
        _entries.AddRange(items);
        Changed(resetShuffle: CurrentIndex < 0);
    }

    public void Replace(IReadOnlyList<PlaybackQueueEntry> items, int index)
    {
        _played.Clear();
        _entries.Clear();
        _entries.AddRange(items);
        CurrentIndex = index;
        Changed();
    }

    public PlaybackQueueEntry SelectOrAppend(PlaybackQueueEntry requested)
    {
        int index = _entries.FindIndex(item => PlaybackQueueIdentity.SameSelection(item, requested));
        if (index < 0)
        {
            index = _entries.Count;
            _entries.Add(requested);
        }
        else
        {
            _entries[index] = PlaybackQueueIdentity.ReuseSelection(_entries[index], requested);
        }
        CurrentIndex = index;
        Changed();
        return _entries[index];
    }

    public PlaybackQueueEntry? Select(Guid id)
    {
        int index = IndexOf(id);
        if (index < 0) return null;
        SelectIndex(index, resetShuffle: true);
        return _entries[index];
    }

    public void Deselect()
    {
        SelectIndex(-1, resetShuffle: true);
    }

    public bool Remove(Guid id)
    {
        int index = IndexOf(id);
        if (index < 0) return false;
        _played.Remove(id);
        _entries.RemoveAt(index);
        if (index < CurrentIndex) CurrentIndex--;
        else if (index == CurrentIndex) CurrentIndex = Math.Min(index, _entries.Count - 1);
        Changed();
        return true;
    }

    public bool Move(Guid id, Guid target, QueuePlacement placement)
    {
        var index = IndexOf(id);
        var targetIndex = IndexOf(target);
        if (index < 0 || targetIndex < 0 || index == targetIndex) return false;
        if (!Enum.IsDefined(placement)) throw new ArgumentOutOfRangeException(nameof(placement));

        var first = VersionPlaybackQueue.First(_entries, index);
        var last = LastPart(index);
        if (targetIndex >= first && targetIndex <= last) return false;

        var currentId = Current?.QueueEntryId;
        var insertion = placement == QueuePlacement.Before
            ? VersionPlaybackQueue.First(_entries, targetIndex)
            : LastPart(targetIndex) + 1;
        var group = _entries.GetRange(first, last - first + 1);
        _entries.RemoveRange(first, group.Count);
        if (insertion > first) insertion -= group.Count;
        _entries.InsertRange(insertion, group);
        CurrentIndex = currentId is { } selected ? IndexOf(selected) : -1;
        Changed();
        return true;

        int LastPart(int part)
        {
            while (VersionPlaybackQueue.Adjacent(_entries, part, 1) is >= 0 and var next) part = next;
            return part;
        }
    }

    public void MarkPlayed(Guid id)
    {
        if (Contains(id)) _played.Add(id);
    }

    public Guid? Neighbor(Guid id, int direction)
    {
        int index = IndexOf(id);
        if (index < 0) return null;
        if (direction < 0) index = VersionPlaybackQueue.First(_entries, index) - 1;
        else
        {
            while (VersionPlaybackQueue.Adjacent(_entries, index, 1) is >= 0 and var next) index = next;
            index++;
        }
        return index >= 0 && index < _entries.Count ? _entries[index].QueueEntryId : null;
    }

    public bool Trim(bool keepOnlyCurrent)
    {
        var selected = Current?.QueueEntryId;
        if (selected is null && keepOnlyCurrent) return false;
        var remove = new HashSet<Guid>();
        for (int start = 0; start < _entries.Count;)
        {
            var end = start;
            while (VersionPlaybackQueue.Adjacent(_entries, end, 1) is >= 0 and var next) end = next;
            if (CurrentIndex < start || CurrentIndex > end)
            {
                var group = _entries.GetRange(start, end - start + 1);
                if (keepOnlyCurrent || group.All(item => _played.Contains(item.QueueEntryId)))
                    foreach (var item in group) remove.Add(item.QueueEntryId);
            }
            start = end + 1;
        }
        if (remove.Count == 0) return false;
        _entries.RemoveAll(item => remove.Contains(item.QueueEntryId));
        _played.ExceptWith(remove);
        CurrentIndex = selected is { } id ? IndexOf(id) : -1;
        Changed();
        return true;
    }

    public IEnumerable<PlaybackQueueEntry> SequentialAudio(bool resumeAudio)
    {
        if (IsShuffleEnabled || RepeatMode == AudioRepeatMode.One ||
            Current is not { Kind: MediaLibraryItemKind.Audio, RequestId: null }) yield break;
        for (int i = CurrentIndex + 1; i < _entries.Count; i++)
        {
            var item = _entries[i];
            if (item is not { Kind: MediaLibraryItemKind.Audio, RequestId: null } ||
                (resumeAudio && item.PlaybackPosition is not null)) yield break;
            yield return item;
        }
    }

    public string[] LocalFiles() => _entries.Where(item => item.RequestId is null).Select(item => item.FilePath).ToArray();

    public bool AdvanceSequence(bool repeatCurrent)
    {
        var target = VersionPlaybackQueue.CompletionTarget(_entries, CurrentIndex, repeatCurrent);
        if (target < 0) return false;
        SelectIndex(target, resetShuffle: false);
        return true;
    }

    public void SetOptions(bool shuffle, AudioRepeatMode repeat)
    {
        var shuffleChanged = IsShuffleEnabled != shuffle;
        IsShuffleEnabled = shuffle;
        RepeatMode = repeat;
        _navigation = null;
        if (shuffleChanged) ResetShuffleState();
    }

    public (bool Previous, bool Next) Navigation =>
        _navigation ??= (CanNavigate(PlaybackNavigationDirection.Previous), CanNavigate(PlaybackNavigationDirection.Next));

    private const int MaximumShuffleHistoryLength = 512;
    private readonly HashSet<int> _shuffleVisitedIndices = [];
    private readonly List<int> _shufflePreviousHistory = [];
    private readonly List<int> _shuffleForwardHistory = [];

    public PlaybackQueueEntry? Navigate(
        PlaybackNavigationDirection direction)
    {
        if (_entries.Count == 0)
        {
            return null;
        }

        var adjacent = VersionPlaybackQueue.Adjacent(_entries, CurrentIndex, direction == PlaybackNavigationDirection.Next ? 1 : -1);
        var targetIndex = adjacent >= 0 ? adjacent : IsShuffleEnabled
            ? SelectShuffleTargetIndex(direction)
            : SelectLinearTargetIndex(direction);
        if (targetIndex < 0 || targetIndex >= _entries.Count)
        {
            return null;
        }

        SelectIndex(targetIndex, resetShuffle: false);
        _shuffleVisitedIndices.Add(targetIndex);
        return _entries[targetIndex];
    }

    private int SelectLinearTargetIndex(PlaybackNavigationDirection direction)
    {
        if (CurrentIndex < 0 || CurrentIndex >= _entries.Count)
        {
            return direction == PlaybackNavigationDirection.Next ? 0 : -1;
        }
        if (direction == PlaybackNavigationDirection.Previous)
        {
            if (CurrentIndex > 0)
            {
                return CurrentIndex - 1;
            }
            return RepeatMode == AudioRepeatMode.All ? _entries.Count - 1 : -1;
        }
        if (CurrentIndex + 1 < _entries.Count)
        {
            return CurrentIndex + 1;
        }
        return RepeatMode == AudioRepeatMode.All ? 0 : -1;
    }

    private int SelectShuffleTargetIndex(PlaybackNavigationDirection direction)
    {
        if (direction == PlaybackNavigationDirection.Previous)
        {
            if (!TryPopHistoryIndex(_shufflePreviousHistory, out var previousIndex))
            {
                return RepeatMode == AudioRepeatMode.All && VersionPlaybackQueue.UnitCount(_entries) == 1 ? _entries.Count - 1 : -1;
            }
            PushHistoryIndex(_shuffleForwardHistory, CurrentIndex);
            _shuffleVisitedIndices.Add(previousIndex);
            return previousIndex;
        }

        if (TryPopHistoryIndex(_shuffleForwardHistory, out var forwardIndex))
        {
            PushHistoryIndex(_shufflePreviousHistory, CurrentIndex);
            _shuffleVisitedIndices.Add(forwardIndex);
            return forwardIndex;
        }

        var targetIndex = ChooseUnvisitedShuffleIndex();
        if (targetIndex < 0 && RepeatMode == AudioRepeatMode.All)
        {
            _shuffleVisitedIndices.Clear();
            targetIndex = ChooseUnvisitedShuffleIndex();
            if (targetIndex < 0 && _entries.Count > 0)
            {
                targetIndex = VersionPlaybackQueue.First(_entries, Math.Max(0, CurrentIndex));
            }
        }
        if (targetIndex < 0)
        {
            return -1;
        }

        _shuffleForwardHistory.Clear();
        if (targetIndex != CurrentIndex)
        {
            PushHistoryIndex(_shufflePreviousHistory, CurrentIndex);
        }
        _shuffleVisitedIndices.Add(targetIndex);
        return targetIndex;
    }

    private int ChooseUnvisitedShuffleIndex()
    {
        var selectedIndex = -1;
        var candidateCount = 0;
        for (var index = 0; index < _entries.Count; index++)
        {
            if (!VersionPlaybackQueue.IsShuffleCandidate(_entries, CurrentIndex, index, _shuffleVisitedIndices))
            {
                continue;
            }
            candidateCount++;
            if (Random.Shared.Next(candidateCount) == 0)
            {
                selectedIndex = index;
            }
        }
        return selectedIndex;
    }

    private bool CanNavigate(PlaybackNavigationDirection direction)
    {
        if (_entries.Count == 0)
        {
            return false;
        }
        if (VersionPlaybackQueue.Adjacent(_entries, CurrentIndex, direction == PlaybackNavigationDirection.Next ? 1 : -1) >= 0) return true;
        if (!IsShuffleEnabled)
        {
            if (CurrentIndex < 0 || CurrentIndex >= _entries.Count)
            {
                return direction == PlaybackNavigationDirection.Next;
            }
            if (direction == PlaybackNavigationDirection.Previous)
            {
                return CurrentIndex > 0 || RepeatMode == AudioRepeatMode.All;
            }
            return CurrentIndex + 1 < _entries.Count || RepeatMode == AudioRepeatMode.All;
        }
        if (direction == PlaybackNavigationDirection.Previous)
        {
            return _shufflePreviousHistory.Count > 0 ||
                (RepeatMode == AudioRepeatMode.All && VersionPlaybackQueue.UnitCount(_entries) == 1);
        }
        if (_shuffleForwardHistory.Count > 0)
        {
            return true;
        }
        for (var index = 0; index < _entries.Count; index++)
        {
            if (VersionPlaybackQueue.IsShuffleCandidate(_entries, CurrentIndex, index, _shuffleVisitedIndices))
            {
                return true;
            }
        }
        return RepeatMode == AudioRepeatMode.All;
    }

    private void ResetShuffleState()
    {
        _shuffleVisitedIndices.Clear();
        _shufflePreviousHistory.Clear();
        _shuffleForwardHistory.Clear();
        if (CurrentIndex >= 0 && CurrentIndex < _entries.Count)
        {
            _shuffleVisitedIndices.Add(CurrentIndex);
        }
    }

    private static bool TryPopHistoryIndex(List<int> history, out int index)
    {
        if (history.Count == 0)
        {
            index = -1;
            return false;
        }
        var lastIndex = history.Count - 1;
        index = history[lastIndex];
        history.RemoveAt(lastIndex);
        return true;
    }

    private static void PushHistoryIndex(List<int> history, int index)
    {
        if (index < 0)
        {
            return;
        }
        if (history.Count == MaximumShuffleHistoryLength)
        {
            history.RemoveAt(0);
        }
        history.Add(index);
    }
}

internal enum PlaybackNavigationDirection
{
    Previous,
    Next
}
