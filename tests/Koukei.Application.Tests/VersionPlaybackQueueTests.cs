using Koukei.Application.Models;
using Koukei.Application.Workspaces;
using Koukei.Application.Playback;

namespace Koukei.Application.Tests;

public sealed class VersionPlaybackQueueTests
{
    [Fact]
    public void Completion_and_shuffle_treat_parts_as_one_ordered_unit()
    {
        var parts = Parts(); var result = VersionPlaybackQueue.Expand([parts[0], Other()], 0, parts);
        Assert.Equal(1, VersionPlaybackQueue.CompletionTarget(result.Items, 0, true));
        Assert.Equal(2, VersionPlaybackQueue.CompletionTarget(result.Items, 1, false));
        Assert.Equal(0, VersionPlaybackQueue.CompletionTarget(result.Items, 2, true));
        Assert.Equal(-1, VersionPlaybackQueue.CompletionTarget(result.Items, 2, false));
        Assert.Equal(2, VersionPlaybackQueue.UnitCount(result.Items));
        Assert.False(VersionPlaybackQueue.IsShuffleCandidate(result.Items, 2, 1, new HashSet<int>()));
        Assert.False(VersionPlaybackQueue.IsShuffleCandidate(result.Items, 2, 0, new HashSet<int>()));
        Assert.True(VersionPlaybackQueue.IsShuffleCandidate(result.Items, 2, 3, new HashSet<int>()));
        Assert.False(VersionPlaybackQueue.IsShuffleCandidate(result.Items, 2, 3, new HashSet<int> { 3 }));
        Assert.True(PlaybackQueueIdentity.SameSelection(parts[0], parts[0] with { FilePath = "relocated.mkv" }));
    }

    [Fact]
    public void Expanding_a_resumed_middle_part_preserves_start_position_and_remaps_other_queue_entries()
    {
        var parts = Parts(); var before = Other(); var after = Other();
        var selected = parts[1] with { PlaybackPosition = TimeSpan.FromMinutes(8), PreferredAudioFfIndex = 4 };
        var result = VersionPlaybackQueue.Expand([before, selected, after], 1, parts);
        Assert.Equal(5, result.Items.Count);
        Assert.Equal(2, result.CurrentIndex);
        Assert.Equal(new[] { 0, 2, 4 }, result.IndexMap);
        Assert.Equal(TimeSpan.FromMinutes(8), result.Items[2].PlaybackPosition);
        Assert.Equal(4, result.Items[2].PreferredAudioFfIndex);
        Assert.Equal(parts.Select(part => part.VersionPartId), result.Items.Skip(1).Take(3).Select(part => part.VersionPartId));
        Assert.Single(result.Items.Skip(1).Take(3).Select(part => part.VersionSequenceId).Distinct());
        Assert.Equal(3, VersionPlaybackQueue.Adjacent(result.Items, 2, 1));
        Assert.Equal(1, VersionPlaybackQueue.First(result.Items, 3));
        Assert.Equal(-1, VersionPlaybackQueue.Adjacent(result.Items, 3, 1));
        Assert.False(VersionPlaybackQueue.IsStart(result.Items, 2));
    }

    [Fact]
    public void Existing_explicit_parts_are_not_duplicated_and_repeated_occurrences_stay_distinct()
    {
        var parts = Parts();
        var result = VersionPlaybackQueue.Expand([.. parts, Other(), .. parts], 1, parts);
        Assert.Equal(7, result.Items.Count);
        Assert.Equal(Enumerable.Range(0, 7), result.IndexMap);
        Assert.All(result.Items.Skip(4), item => Assert.Null(item.VersionSequenceId));
        var second = VersionPlaybackQueue.Expand(result.Items, 4, parts);
        Assert.NotEqual(second.Items[0].VersionSequenceId, second.Items[4].VersionSequenceId);
        var unchanged = VersionPlaybackQueue.Expand(second.Items, 5, parts);
        Assert.Same(second.Items, unchanged.Items);
        var clickedAgain = PlaybackQueueIdentity.ReuseSelection(second.Items[5], parts[1] with { VersionId = null });
        Assert.Equal(second.Items[5].VersionSequenceId, clickedAgain.VersionSequenceId);
        Assert.Equal(parts[1].VersionId, clickedAgain.VersionId);
    }

    [Fact]
    public void Shared_paths_and_missing_files_are_not_deduplicated_or_silently_dropped()
    {
        var parts = Parts();
        parts[1] = parts[1] with { FilePath = parts[0].FilePath, MediaFileId = parts[0].MediaFileId };
        parts[2] = parts[2] with { FilePath = "missing.mkv" };
        var result = VersionPlaybackQueue.Expand([parts[0]], 0, parts);
        Assert.Equal(3, result.Items.Count);
        Assert.Equal("missing.mkv", result.Items[2].FilePath);
        Assert.Throws<InvalidOperationException>(() => VersionPlaybackQueue.Expand([parts[0]], 0, [parts[0], parts[0]]));
        Assert.Throws<InvalidOperationException>(() => VersionPlaybackQueue.Expand([parts[0]], 0, [parts[0], parts[1] with { VersionId = Guid.NewGuid() }]));
    }

    private static PlaybackQueueEntry[] Parts()
    {
        var item = Guid.NewGuid(); var version = Guid.NewGuid();
        return Enumerable.Range(0, 3).Select(index => new PlaybackQueueEntry(item, "Movie", $"part{index}.mkv", MediaLibraryItemKind.Video,
            MediaFileId: Guid.NewGuid(), VersionPartId: Guid.NewGuid(), VersionId: version)).ToArray();
    }
    private static PlaybackQueueEntry Other() => new(Guid.NewGuid(), "Other", "other.mkv", MediaLibraryItemKind.Video);
}
