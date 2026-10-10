using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class DirectImportPlaylistRevisionTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Import_checks_playlist_revision_and_rolls_back_version_with_failed_inclusion(bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory();
        var playlist = new Playlist { Name = "List" }; db.Add(playlist); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var initial = playlist.Revision;
        DirectMediaImportRequest Request(long? revision) => new()
        {
            PlaylistId = playlist.Id, ExpectedPlaylistRevision = revision,
            Probe = new() { Media = new() { Kind = MediaItemKind.Movie, Name = "Movie" },
                File = new() { Path = directory.GetPath("movie.mkv"), Extension = ".mkv" } }
        };
        var store = new MediaImportService(db);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Equal("playlist.conflict", (await store.CommitPreparedAsync(Request(null))).ErrorCode);
        await db.Playlists.Where(x => x.Id == playlist.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1));
        Assert.Equal("playlist.conflict", (await store.CommitPreparedAsync(Request(initial))).ErrorCode);
        var fresh = await db.Playlists.Select(x => x.Revision).SingleAsync();
        Assert.Empty(await db.MediaFiles.ToListAsync()); Assert.Empty(await db.MediaItems.ToListAsync());
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectPlaylistInclusion BEFORE INSERT ON PlaylistItems BEGIN SELECT RAISE(ABORT, 'failure'); END");
        await Assert.ThrowsAsync<DbUpdateException>(() => store.CommitPreparedAsync(Request(fresh)));
        Assert.Equal(fresh, await db.Playlists.Select(x => x.Revision).SingleAsync());
        Assert.Empty(await db.MediaFiles.ToListAsync()); Assert.Empty(await db.MediaVersions.ToListAsync());
        Assert.Empty(await db.PlaylistItems.ToListAsync()); Assert.Empty(db.ChangeTracker.Entries());
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id)); Assert.Same(outer, db.Database.CurrentTransaction);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectPlaylistInclusion");
        var saved = await store.CommitPreparedAsync(Request(fresh)); Assert.True(saved.HasChanges);
        Assert.Equal(DirectMediaImportCommitStatus.Imported, saved.Status);
        var next = await db.Playlists.Select(x => x.Revision).SingleAsync(); Assert.Equal(fresh + 1, next);
        var repeated = await store.CommitPreparedAsync(Request(next));
        Assert.Equal(DirectMediaImportCommitStatus.Existing, repeated.Status); Assert.False(repeated.HasChanges);
        Assert.Equal(next, await db.Playlists.Select(x => x.Revision).SingleAsync()); Assert.Single(await db.PlaylistItems.ToListAsync());
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.Equal(initial, await db.Playlists.Select(x => x.Revision).SingleAsync());
            Assert.Empty(await db.MediaFiles.ToListAsync()); Assert.Empty(await db.PlaylistItems.ToListAsync());
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        }
    }

    [Fact]
    public async Task Deleted_playlist_does_not_reuse_same_name_or_leave_import_data()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var id = Guid.NewGuid(); db.Add(new Playlist { Name = "Same" }); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var result = await new MediaImportService(db).CommitPreparedAsync(new()
        {
            PlaylistId = id, ExpectedPlaylistRevision = 1,
            Probe = new() { Media = new() { Name = "Movie", Kind = MediaItemKind.Movie },
                File = new() { Path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mkv") } }
        });
        Assert.Equal("playlist.missing", result.ErrorCode); Assert.False(result.HasChanges);
        Assert.Empty(await db.MediaFiles.ToListAsync()); Assert.Empty(await db.MediaItems.ToListAsync());
        Assert.Single(await db.Playlists.ToListAsync());
    }
}
