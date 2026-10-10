using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class ProbeAlbumInclusionBusTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Album_library_version_failure_does_not_publish_and_frozen_probe_can_retry(bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("probe-album-inclusion");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>();
        var registered = await bus.RegisterDiscoveredFileAsync(new() { Path = Path.Combine(temp.Path, "song.flac") }, token);
        var library = new MediaLibrary { Name = "Music", ItemKind = Koukei.Data.Enums.MediaItemKind.Music };
        var oldAlbum = new MusicAlbum { Name = "Old" };
        var song = new Music { Name = "Song", LibraryMemberships = [new() { Library = library }] };
        song.SetParentId(oldAlbum.Id); song.SetDefaultFileId(registered.Id);
        db.AddRange(library, oldAlbum, song); await db.SaveChangesAsync(token);
        var libraryRevision = library.Revision; db.ChangeTracker.Clear();
        var albumId = Guid.NewGuid();
        var original = await bus.ReadProbeConfirmationAsync(registered.Id, song.Id, newAlbumDraftId: albumId, cancellationToken: token);
        using var prepared = await bus.PrepareConfirmedProbeAsync(original, new()
        {
            Media = new() { Kind = MediaLibraryItemKind.Audio, Category = MediaLibraryCategory.Music, Name = "Observed" },
            File = new() { Path = registered.Path! }, NewAlbumDraftId = albumId, NewAlbumName = "New"
        }, token);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        var notifications = changes.Revision;
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectProbeAlbumLibrary BEFORE UPDATE ON MediaLibraries BEGIN SELECT RAISE(ABORT, 'library version failure'); END", token);
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => bus.CompletePreparedProbeAsync(prepared, token));
        Assert.Equal(notifications, changes.Revision);
        Assert.False(await db.MusicAlbums.AnyAsync(x => x.Id == albumId, token));
        Assert.Equal(oldAlbum.Id, (await db.MediaMemberships.SingleAsync(x => x.ChildId == song.Id, token)).ParentId);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectProbeAlbumLibrary", token);
        await bus.CompletePreparedProbeAsync(prepared, token);
        Assert.Equal(libraryRevision + 1, await db.MediaLibraries.Where(x => x.Id == library.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.True(await db.LibraryMemberships.AnyAsync(x => x.LibraryId == library.Id && x.ItemId == albumId, token));
        Assert.Equal(notifications + (borrow ? 0 : 1), changes.Revision);
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.False(await db.MusicAlbums.AnyAsync(x => x.Id == albumId, token));
            Assert.Equal(oldAlbum.Id, (await db.MediaMemberships.SingleAsync(x => x.ChildId == song.Id, token)).ParentId);
            Assert.Equal(libraryRevision, await db.MediaLibraries.Where(x => x.Id == library.Id).Select(x => x.Revision).SingleAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
    }
}
