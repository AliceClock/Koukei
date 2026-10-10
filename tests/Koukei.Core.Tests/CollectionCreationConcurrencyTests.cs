using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class CollectionCreationConcurrencyTests
{
    [Fact]
    public async Task Creating_a_season_requires_the_original_series_version()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var service = new MediaCollectionService(db);
        var series = await service.CreateAsync(MediaItemKind.TvSeries, "Series");
        Assert.True(series.Revision > 0);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.CreateAsync(MediaItemKind.TvSeason, "Missing version", parentCollectionId: series.Id));
        var first = await service.CreateAsync(MediaItemKind.TvSeason, "First", parentCollectionId: series.Id, indexNumber: 1, expectedParentRevision: series.Revision);
        Assert.True(first.Revision > 0);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.CreateAsync(MediaItemKind.TvSeason, "Stale", parentCollectionId: series.Id, indexNumber: 2, expectedParentRevision: series.Revision));
        Assert.Equal(first.Id, (await db.TvSeasons.AsNoTracking().SingleAsync()).Id);
        var current = (await service.GetAsync(series.Id))!.Revision; Assert.True(current > series.Revision);
        var second = await service.CreateAsync(MediaItemKind.TvSeason, "Second", parentCollectionId: series.Id, indexNumber: 2, expectedParentRevision: current);
        Assert.NotEqual(first.Id, second.Id); Assert.Equal(2, await db.TvSeasons.CountAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_creation_restores_parent_version_and_preserves_outer_work(bool outer)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var service = new MediaCollectionService(db); var series = await service.CreateAsync(MediaItemKind.TvSeries, "Series");
        await using var transaction = outer ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new Movie { Name = "Outer" };
        if (outer) { db.Add(sentinel); await db.SaveChangesAsync(); }
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectSeason BEFORE INSERT ON MediaMembership BEGIN SELECT RAISE(ABORT, 'Injected failure'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => service.CreateAsync(MediaItemKind.TvSeason, "Draft", parentCollectionId: series.Id, expectedParentRevision: series.Revision));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectSeason;");
        Assert.Empty(await db.TvSeasons.ToArrayAsync()); Assert.Equal(series.Revision, (await service.GetAsync(series.Id))!.Revision);
        if (outer) Assert.True(await db.Movies.AnyAsync(item => item.Id == sentinel.Id));
        await service.CreateAsync(MediaItemKind.TvSeason, "Saved", parentCollectionId: series.Id, expectedParentRevision: series.Revision);
        if (outer) { await transaction!.RollbackAsync(); Assert.Empty(await db.TvSeasons.ToArrayAsync()); Assert.False(await db.Movies.AnyAsync()); }
    }
}
