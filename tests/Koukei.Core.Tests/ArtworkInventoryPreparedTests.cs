using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class ArtworkInventoryPreparedTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Frozen_artwork_inventory_retries_fault_and_preserves_outer_work(bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("prepared.db"));
        await db.Database.MigrateAsync(token);
        var files = new MediaFileService(db);
        var path = temp.GetPath("derived.png");
        await File.WriteAllBytesAsync(path, [1, 2, 3], token);
        File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch.AddDays(10));
        var prepared = await files.PrepareArtworkAsync(path, token);
        // A derived file may disappear when its cache is cleared. Commit uses the frozen
        // observation and retains a readable inventory reference for placeholder/rebuild handling.
        File.Delete(path);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" };
        db.Add(sentinel); await db.SaveChangesAsync(token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectPreparedArtwork BEFORE INSERT ON MediaFiles BEGIN SELECT RAISE(ABORT, 'artwork failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => files.SavePreparedArtworkAsync(prepared, token));
        Assert.Empty(await db.MediaFiles.ToArrayAsync(token));
        Assert.False(db.HasPendingChanges);
        Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectPreparedArtwork", token);
        var saved = await files.SavePreparedArtworkAsync(prepared, token);
        Assert.Equal(3, saved.FileSize);
        Assert.Equal(prepared.Observation.ModifiedAt, saved.FileModifiedAt);
        Assert.Single(await db.MediaFiles.ToArrayAsync(token));
        Assert.False(db.HasPendingChanges);
        if (outer is not null)
        {
            await outer.RollbackAsync(token);
            Assert.Empty(await db.MediaFiles.ToArrayAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
    }

    [Theory]
    [InlineData("appeared")] [InlineData("deleted")] [InlineData("changed")]
    public async Task Prepared_artwork_rejects_changed_inventory_instead_of_refreshing_its_confirmation(string change)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("conflict.db"));
        await db.Database.MigrateAsync(token);
        var files = new MediaFileService(db);
        var path = temp.GetPath("image.png");
        MediaFile? existing = change == "appeared" ? null : await files.UpsertArtworkAsync(path, token);
        var prepared = await files.PrepareArtworkAsync(path, token);
        if (change == "appeared") existing = await files.UpsertAsync(new() { Path = path, FileSize = 99 }, token);
        else if (change == "deleted") await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM MediaFiles WHERE Id = {existing!.Id}", token);
        else existing = await files.UpsertAsync(new() { Id = existing!.Id, Path = path, FileSize = 99 }, token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => files.SavePreparedArtworkAsync(prepared, token));
        Assert.False(db.HasPendingChanges);
        Assert.Null(db.Database.CurrentTransaction);
        if (change == "deleted") Assert.Empty(await db.MediaFiles.ToArrayAsync(token));
        else
        {
            var retained = await db.MediaFiles.AsNoTracking().SingleAsync(token);
            Assert.Equal(existing!.Id, retained.Id);
            Assert.Equal(99, retained.FileSize);
            Assert.Equal(existing.ContentRevision, retained.ContentRevision);
        }
    }

    [Fact]
    public async Task Prepared_artwork_is_bound_to_database_and_preparation_preserves_drafts_and_outer_transactions()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var first = SqliteTestDatabase.CreateContext(temp.GetPath("first.db"));
        await using var second = SqliteTestDatabase.CreateContext(temp.GetPath("second.db"));
        await first.Database.MigrateAsync(token); await second.Database.MigrateAsync(token);
        var files = new MediaFileService(first);
        var prepared = await files.PrepareArtworkAsync(temp.GetPath("image.png"), token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new MediaFileService(second).SavePreparedArtworkAsync(prepared, token));
        Assert.Empty(await second.MediaFiles.ToArrayAsync(token));
        var library = new MediaLibrary { Name = "Original" };
        first.Add(library); await first.SaveChangesAsync(token);
        library.Name = "Draft";
        await Assert.ThrowsAsync<InvalidOperationException>(() => files.PrepareArtworkAsync(prepared.Observation.Path, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => files.SavePreparedArtworkAsync(prepared, token));
        Assert.True(first.HasPendingChanges);
        Assert.Equal("Draft", library.Name);
        Assert.Equal("Original", await first.MediaLibraries.AsNoTracking().Select(x => x.Name).SingleAsync(token));
        first.ChangeTracker.Clear();
        await using var outer = await first.Database.BeginTransactionAsync(token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => files.UpsertArtworkAsync(prepared.Observation.Path, token));
        Assert.Same(outer, first.Database.CurrentTransaction);
        Assert.Empty(await first.MediaFiles.ToArrayAsync(token));
        await outer.RollbackAsync(token);
    }
}
