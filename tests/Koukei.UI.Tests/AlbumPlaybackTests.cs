using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Services;
using Koukei.UI.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.UI.Tests;

public sealed class AlbumPlaybackTests
{
    [Fact]
    public async Task Album_queue_loads_all_pages_in_disc_order_skips_missing_files_and_keeps_start_track()
    {
        using var directory = new TempDirectory("album-playback");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(TestContext.Current.CancellationToken);
        var imports = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
        var album = Guid.NewGuid(); var expected = new List<Guid>();
        for (var i = 1; i <= 103; i++)
        {
            var path = Path.Combine(directory.Path, $"{i}.flac");
            if (i != 2) await File.WriteAllBytesAsync(path, [0], TestContext.Current.CancellationToken);
            var result = await imports.CommitPreparedAsync(new MediaImportCommitRequest
            {
                DetectedKind = MediaLibraryItemKind.Audio, Category = MediaLibraryCategory.Music, Title = $"Track {i:D3}",
                NewAlbumDraftId = album, NewAlbumName = "Album", ParentIndexNumber = i <= 51 ? 1 : 2, IndexNumber = i <= 51 ? i : i-51,
                File = new MediaFileProbeResult { Path = path, Duration = TimeSpan.FromMinutes(1) }
            }, TestContext.Current.CancellationToken);
            Assert.Equal(MediaImportCommitStatus.Imported, result.Status);
            if (i != 2) expected.Add(result.MediaItemId!.Value);
        }
        var resultQueue = await CollectionPlaybackLoader.LoadAsync(scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>(), album, TestContext.Current.CancellationToken);
        Assert.Equal(1, resultQueue.MissingCount);
        Assert.Equal(expected, resultQueue.Entries.Select(entry => entry.MediaId!.Value));
        Assert.Equal(100, resultQueue.Entries.ToList().FindIndex(entry => entry.MediaId == expected[100]));

        var removedIds = new[] { expected[0], expected[51], expected[^1] };
        var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
        foreach (var id in removedIds)
        {
            var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = [id] };
            var preview = await lifecycle.PreviewDeleteAsync(request, TestContext.Current.CancellationToken);
            Assert.Contains(id, (await lifecycle.DeleteAsync(request, preview.Token, TestContext.Current.CancellationToken)).DeletedMediaIds);
        }
        var refreshedQueue = await CollectionPlaybackLoader.LoadAsync(
            scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>(), album, TestContext.Current.CancellationToken);
        Assert.Equal(1, refreshedQueue.MissingCount);
        Assert.Equal(expected.Except(removedIds), refreshedQueue.Entries.Select(entry => entry.MediaId!.Value));
        Assert.Equal(102, Directory.GetFiles(directory.Path, "*.flac").Length);
    }
}
