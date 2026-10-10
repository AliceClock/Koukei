using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class ProbeAlbumInclusionTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task New_album_inclusion_updates_library_once_and_rolls_back_with_probe(bool borrow, bool included)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var files = new MediaFileService(db);
        var file = await files.UpsertAsync(new() { Path = temp.GetPath("song.flac") }, token);
        var library = new MediaLibrary { Name = "Music", ItemKind = MediaItemKind.Music };
        var oldAlbum = new MusicAlbum { Name = "Old album" };
        var song = new Music { Name = "Song" };
        if (included) song.LibraryMemberships.Add(new() { Library = library });
        song.SetParentId(oldAlbum.Id); song.SetDefaultFileId(file.Id);
        db.AddRange(library, oldAlbum, song); await db.SaveChangesAsync(token);
        var libraryRevision = library.Revision; var songRevision = song.Revision;
        db.ChangeTracker.Clear();
        var newAlbumId = Guid.NewGuid();
        var original = await files.ReadProbeConfirmationAsync(new(file.Id, song.Id, NewAlbumDraftId: newAlbumId), token);
        using var prepared = await files.PrepareConfirmedProbeAsync(original, new()
        {
            MediaItemId = song.Id, NewAlbumDraftId = newAlbumId, NewAlbumName = "New album",
            File = new() { Path = file.Path, Container = "new facts" }
        }, token: token);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        if (included)
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectProbeLibraryRevision BEFORE UPDATE ON MediaLibraries BEGIN SELECT RAISE(ABORT, 'library revision failure'); END", token);
            await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => files.CompletePreparedProbeAsync(prepared, token));
            Assert.False(await db.MusicAlbums.AnyAsync(x => x.Id == newAlbumId, token));
            Assert.Equal(oldAlbum.Id, (await db.MediaMemberships.SingleAsync(x => x.ChildId == song.Id, token)).ParentId);
            Assert.Equal(songRevision, await db.MediaItems.Where(x => x.Id == song.Id).Select(x => x.Revision).SingleAsync(token));
            Assert.Equal(libraryRevision, await db.MediaLibraries.Where(x => x.Id == library.Id).Select(x => x.Revision).SingleAsync(token));
            Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
            Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectProbeLibraryRevision", token);
        }
        await files.CompletePreparedProbeAsync(prepared, token);
        Assert.Equal(newAlbumId, (await db.MediaMemberships.SingleAsync(x => x.ChildId == song.Id, token)).ParentId);
        Assert.Equal(included, await db.LibraryMemberships.AnyAsync(x => x.ItemId == newAlbumId && x.LibraryId == library.Id, token));
        Assert.Equal(libraryRevision + (included ? 1 : 0), await db.MediaLibraries.Where(x => x.Id == library.Id).Select(x => x.Revision).SingleAsync(token));
        var next = await files.ReadProbeConfirmationAsync(new(file.Id, song.Id, ExistingAlbumId: newAlbumId), token);
        // Preparation must happen outside an outer write transaction; a separate action
        // is verified below after the outer transaction has been resolved.
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.False(await db.MusicAlbums.AnyAsync(x => x.Id == newAlbumId, token));
            Assert.Equal(oldAlbum.Id, (await db.MediaMemberships.SingleAsync(x => x.ChildId == song.Id, token)).ParentId);
            Assert.Equal(libraryRevision, await db.MediaLibraries.Where(x => x.Id == library.Id).Select(x => x.Revision).SingleAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
        else
        {
            using var reprobe = await files.PrepareConfirmedProbeAsync(next, new()
            {
                MediaItemId = song.Id, ExistingAlbumId = newAlbumId, File = new() { Path = file.Path }
            }, token: token);
            await files.CompletePreparedProbeAsync(reprobe, token);
            Assert.Equal(libraryRevision + (included ? 1 : 0), await db.MediaLibraries.Where(x => x.Id == library.Id).Select(x => x.Revision).SingleAsync(token));
            Assert.Equal(included ? 2 : 0, await db.LibraryMemberships.CountAsync(token));
        }
    }
}
