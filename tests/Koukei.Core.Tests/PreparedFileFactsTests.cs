using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class PreparedFileFactsTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Whole_batch_confirms_before_writing_and_retries_after_second_part_failure(bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var files = new MediaFileService(db);
        var first = await files.UpsertAsync(new() { Path = temp.GetPath("a.flac"), FileSize = 100 }, token);
        var second = await files.UpsertAsync(new() { Path = temp.GetPath("b.flac"), FileSize = 200 }, token);
        var album = new MusicAlbum { Name = "Album" };
        var version = new MediaVersion { IsDefault = true, Parts = [new() { FileId = first.Id, SortOrder = 0 }, new() { FileId = second.Id, SortOrder = 1 }] };
        var song = new Music { Name = "Song", Versions = [version] }; song.SetParentId(album.Id);
        db.AddRange(album, song); await db.SaveChangesAsync(token);
        var revision = song.Revision; var initialAlbumTitle = song.AlbumTitle; db.ChangeTracker.Clear();
        using var a = await files.PrepareConfirmedProbeAsync(await files.ReadProbeConfirmationAsync(new(first.Id, song.Id), token),
            new MediaProbeRequest { MediaItemId = song.Id, File = new() { Path = first.Path, FileSize = 101 } }, token: token);
        using var b = await files.PrepareConfirmedProbeAsync(await files.ReadProbeConfirmationAsync(new(second.Id, song.Id), token),
            new MediaProbeRequest { MediaItemId = song.Id, File = new() { Path = second.Path, FileSize = 201 } }, token: token);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectPreparedSecondFact BEFORE UPDATE ON MediaFiles WHEN OLD.FileSize = 200 BEGIN SELECT RAISE(ABORT, 'second fact failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => files.CompletePreparedFileFactsAsync([a, b], token));
        Assert.Equal(100, await db.MediaFiles.Where(x => x.Id == first.Id).Select(x => x.FileSize).SingleAsync(token));
        Assert.Equal(200, await db.MediaFiles.Where(x => x.Id == second.Id).Select(x => x.FileSize).SingleAsync(token));
        Assert.Equal(initialAlbumTitle, await db.MusicTracks.Where(x => x.Id == song.Id).Select(x => x.AlbumTitle).SingleAsync(token));
        Assert.Equal(revision, await db.MediaItems.Where(x => x.Id == song.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectPreparedSecondFact", token);
        await files.CompletePreparedFileFactsAsync([a, b], token);
        Assert.Equal(101, await db.MediaFiles.Where(x => x.Id == first.Id).Select(x => x.FileSize).SingleAsync(token));
        Assert.Equal(201, await db.MediaFiles.Where(x => x.Id == second.Id).Select(x => x.FileSize).SingleAsync(token));
        Assert.Equal(album.Name, await db.MusicTracks.Where(x => x.Id == song.Id).Select(x => x.AlbumTitle).SingleAsync(token));
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Equal(initialAlbumTitle, await db.MusicTracks.Where(x => x.Id == song.Id).Select(x => x.AlbumTitle).SingleAsync(token));
            Assert.Equal(revision, await db.MediaItems.Where(x => x.Id == song.Id).Select(x => x.Revision).SingleAsync(token));
            Assert.Equal(100, await db.MediaFiles.Where(x => x.Id == first.Id).Select(x => x.FileSize).SingleAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
    }
}
