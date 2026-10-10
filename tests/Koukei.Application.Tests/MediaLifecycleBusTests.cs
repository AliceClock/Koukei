using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Application.Workspaces;
using Koukei.Application.Playback;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class MediaLifecycleBusTests
{
    [Fact]
    public async Task Batch_import_failure_rolls_back_media_album_and_file_inventory_then_allows_retry()
    {
        using var directory = new TempDirectory("lifecycle-batch");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
        var context = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>();
        var albumId = Guid.NewGuid();
        MediaImportRequest Track(string title, Guid? draftId) => new()
        {
            NewAlbumDraftId = draftId, NewAlbumName = "Album",
            Media = new MediaItemDraft { Name = title, Kind = MediaLibraryItemKind.Audio, Category = MediaLibraryCategory.Music },
            File = new MediaFileProbeResult { Path = Path.Combine(directory.Path, title + ".flac") }
        };
        var first = Track("First", albumId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => lifecycle.ImportFilesFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaFileBus>(), [first, Track("Invalid", null)]));
        Assert.Equal(0, changes.Revision);
        Assert.Empty(await context.MediaItems.ToListAsync());
        Assert.Empty(await context.MediaFiles.ToListAsync());
        Assert.False(context.ChangeTracker.HasChanges());

        var result = await lifecycle.ImportFilesFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaFileBus>(), [first, Track("Second", albumId), first]);
        Assert.Equal(2, result.AddedItems.Count);
        Assert.Equal(1, result.SkippedDuplicateCount);
        Assert.Equal(1, changes.Revision);
        Assert.Equal(albumId, (await context.MusicAlbums.SingleAsync()).Id);
        Assert.Equal(2, await context.MusicTracks.CountAsync());
    }

    [Fact]
    public async Task Creation_keeps_album_identity_and_only_publishes_committed_changes()
    {
        using var directory = new TempDirectory("lifecycle-create");
        await using var services = new ServiceCollection()
            .AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db"))
            .AddSingleton<MediaContentChangeNotifier>().BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>();
        var viewChanges = services.GetRequiredService<MediaContentChangeNotifier>();
        var notifications = 0;
        changes.Changed += (_, _) => throw new InvalidOperationException("Closed view");
        viewChanges.Changed += (_, _) => notifications++;

        MediaImportCommitRequest Track(string title, Guid? draft) => new()
        {
            DetectedKind = MediaLibraryItemKind.Audio, Category = MediaLibraryCategory.Music,
            Title = title, NewAlbumDraftId = draft, NewAlbumName = draft is null ? null : "Same album name",
            File = new MediaFileProbeResult { Path = Path.Combine(directory.Path, title + ".flac") }
        };
        var shared = Guid.NewGuid();
        Assert.Equal(MediaImportCommitStatus.Failed, (await lifecycle.CreatePreparedMediaAsync(scope.ServiceProvider.GetRequiredService<IMediaImportBus>(), Track("Missing album", null))).Status);
        Assert.Equal(0, changes.Revision);
        foreach (var request in new[] { Track("First", shared), Track("Second", shared), Track("Third", Guid.NewGuid()) })
            Assert.Equal(MediaImportCommitStatus.Imported, (await lifecycle.CreatePreparedMediaAsync(scope.ServiceProvider.GetRequiredService<IMediaImportBus>(), request)).Status);
        Assert.Equal(3, notifications);
        Assert.Equal(3, changes.Revision);
        Assert.Equal(changes.Revision, viewChanges.Revision);

        var context = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        Assert.Equal(2, await context.MusicAlbums.CountAsync());
        Assert.Equal(2, await context.MusicTracks.CountAsync(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == shared));
        Assert.False(await context.MusicTracks.AnyAsync(item => (item.Membership == null ? (Guid?)null : item.Membership.ParentId) == null));
        await Assert.ThrowsAsync<ArgumentException>(() => lifecycle.CreatePlaylistAsync(" "));
        await Assert.ThrowsAnyAsync<Exception>(() => lifecycle.CreateCollectionAsync(MediaCollectionKind.TvSeason, "Orphan season"));
        Assert.Equal(3, notifications);
        Assert.Empty(await context.TvSeasons.ToListAsync());
        var playlist = await lifecycle.CreatePlaylistAsync(" Playlist ");
        Assert.Equal("Playlist", playlist.Name);
        var series = await lifecycle.CreateCollectionAsync(MediaCollectionKind.TvSeries, "Series");
        var season = await lifecycle.CreateCollectionAsync(MediaCollectionKind.TvSeason, "Season", parentCollectionId: series.Id, expectedParentRevision: series.Revision, indexNumber: 1);
        Assert.Equal(series.Id, season.ParentCollectionId);
        Assert.Equal(6, notifications);
    }

    [Fact]
    public async Task Deletion_exposes_stale_scope_in_bus_terms_and_publishes_once_after_success()
    {
        using var directory = new TempDirectory("lifecycle-delete");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>();
        var album = await lifecycle.CreateCollectionAsync(MediaCollectionKind.MusicAlbum, "Album");
        var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = [album.Id] };
        var preview = await lifecycle.PreviewDeleteAsync(request);
        var path = Path.Combine(directory.Path, "track.flac");
        await File.WriteAllTextAsync(path, "original file preserved");
        var track = await lifecycle.CreatePreparedMediaAsync(scope.ServiceProvider.GetRequiredService<IMediaImportBus>(), new MediaImportCommitRequest
        {
            Title = "Track", Category = MediaLibraryCategory.Music, DetectedKind = MediaLibraryItemKind.Audio,
            ExistingAlbumId = album.Id, File = new MediaFileProbeResult { Path = path }
        });
        Assert.Equal(MediaImportCommitStatus.Imported, track.Status);
        var revision = changes.Revision;
        await Assert.ThrowsAsync<MediaDeletionChangedException>(() => lifecycle.DeleteAsync(request, preview.Token));
        Assert.Equal(revision, changes.Revision);
        preview = await lifecycle.PreviewDeleteAsync(request);
        Assert.Equal(1, preview.MediaCount);
        Assert.Equal(1, preview.CollectionCount);
        Assert.Equal(1, preview.FileCount);
        var result = await lifecycle.DeleteAsync(request, preview.Token);
        Assert.Contains(track.MediaItemId!.Value, result.DeletedMediaIds);
        Assert.Equal(revision + 1, changes.Revision);
        var context = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        Assert.Empty(await context.MediaItems.ToListAsync());

        Assert.Equal("original file preserved", await File.ReadAllTextAsync(path));
    }
}
