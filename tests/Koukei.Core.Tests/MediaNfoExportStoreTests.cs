using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MediaNfoExportStoreTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Export_request_and_metadata_commit_or_roll_back_together(bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Original" }; db.Add(movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var store = new MetadataStore(db); var exports = new MediaNfoExportStore(db);
        var update = new MetadataItemUpdate { ItemId = movie.Id, ExpectedRevision = movie.Revision,
            Name = MetadataValue<string?>.From("Changed"), RequestNfoExport = true };
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior work" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectNfoRequest BEFORE INSERT ON MediaNfoExports BEGIN SELECT RAISE(ABORT, 'failure'); END");
        await Assert.ThrowsAsync<DbUpdateException>(() => store.ApplyItemMetadataAsync(update));
        Assert.Equal("Original", await db.Movies.Select(x => x.Name).SingleAsync());
        Assert.Empty(await db.MediaNfoExports.ToArrayAsync()); Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectNfoRequest");
        await store.ApplyItemMetadataAsync(update); Assert.Single(await db.MediaNfoExports.ToArrayAsync());
        if (outer is not null)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => exports.ReadAsync(null, default));
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.Equal("Original", await db.Movies.Select(x => x.Name).SingleAsync());
            Assert.Empty(await db.MediaNfoExports.ToArrayAsync());
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        }
        else Assert.Equal(movie.Id, Assert.Single(await exports.ReadAsync(null, default)).ItemId);
    }

    [Fact]
    public async Task Completing_original_request_preserves_later_request_and_entity_deletion_cascades()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Movie" }; db.Add(movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var original = new MediaNfoExport { ItemId = movie.Id }; db.Add(original); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var exports = new MediaNfoExportStore(db); var pending = await exports.ReadAsync(null, default);
        var later = new MediaNfoExport { ItemId = movie.Id }; db.Add(later); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await exports.CompleteAsync(pending.Select(x => x.Id).ToArray(), default);
        Assert.Equal(later.Id, Assert.Single(await db.MediaNfoExports.ToArrayAsync()).Id);
        await exports.MarkAttemptAsync(later.Id, default);
        Assert.Equal(1, (await db.MediaNfoExports.AsNoTracking().SingleAsync()).Attempts); db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM MediaItems WHERE Id = {movie.Id}");
        Assert.Empty(await db.MediaNfoExports.ToArrayAsync());
        db.Add(new MediaNfoExport { ItemId = Guid.NewGuid() });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync()); db.ChangeTracker.Clear();
        var another = new Movie { Name = "Another" }; db.Add(another); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        db.Add(new MediaNfoExport { ItemId = another.Id, Attempts = -1 });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync()); db.ChangeTracker.Clear();
        db.Add(new MediaNfoExport { ItemId = another.Id, RequestedAt = -1 });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }
}
