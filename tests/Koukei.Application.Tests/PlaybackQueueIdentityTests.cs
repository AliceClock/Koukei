using Koukei.Application.Models;
using Koukei.Application.Playback;

namespace Koukei.Application.Tests;

public sealed class PlaybackQueueIdentityTests
{
    [Fact]
    public async Task DisplayedWorksSharingAFileKeepTheirSelectionAndDistinctQueueIdentities()
    {
        using var temp = new TempDirectory("shared-file-selection");
        var path = Path.Combine(temp.Path, "shared.wav"); File.WriteAllBytes(path, [0]);
        var first = new PlaybackQueueSelection(Guid.NewGuid(), "First", path, MediaLibraryItemKind.Audio, null, null, null, null, null);
        var second = first with { Id = Guid.NewGuid(), Title = "Second" };
        var result = await new PlaybackQueueBuilder().BuildDisplayedQueueAsync([first, second, first], second.Id, TestContext.Current.CancellationToken);
        Assert.Equal(2, result.Items.Count);
        Assert.Equal(1, result.StartIndex);
        Assert.Equal(second.Id, result.Items[result.StartIndex].MediaId);
        Assert.NotEqual(result.Items[0].QueueEntryId, result.Items[1].QueueEntryId);
    }

    [Fact]
    public void Shared_paths_do_not_rebind_an_explicit_part_or_guess_an_unbound_identity()
    {
        var first = new PlaybackQueueEntry(Guid.NewGuid(), "Same", "shared.mkv", MediaLibraryItemKind.Video, VersionPartId: Guid.NewGuid());
        var alternate = first with { VersionPartId = Guid.NewGuid() };
        var differentWork = first with { MediaId = Guid.NewGuid(), VersionPartId = Guid.NewGuid() };
        PlaybackQueueEntry[] candidates = [first, alternate, differentWork];
        Assert.Same(first, PlaybackQueueIdentity.Match(candidates, first.MediaId, first.VersionPartId, "SHARED.MKV", first.Kind));
        Assert.Null(PlaybackQueueIdentity.Match(candidates, null, null, first.FilePath, first.Kind));
        Assert.Null(PlaybackQueueIdentity.Match(candidates, first.MediaId, null, first.FilePath, first.Kind));
        Assert.Null(PlaybackQueueIdentity.Match([alternate], first.MediaId, first.VersionPartId, first.FilePath, first.Kind));
        Assert.Null(PlaybackQueueIdentity.Match([differentWork], first.MediaId, null, first.FilePath, first.Kind));
    }
}
