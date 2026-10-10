using System.Data.Common;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class MetadataRatingBatchTests
{
    [Fact]
    public async Task Many_rating_sources_use_one_lookup_and_replacement_preserves_shared_identities()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var observer = new RatingLookupObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection).EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var first = new Movie { Name = "First" };
        var second = new Movie { Name = "Second" };
        var known = new Rating { Source = "Source 0" };
        db.AddRange(first, second, known);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var store = new MetadataStore(db);
        var values = Enumerable.Range(0, 100).Select(i => new MetadataRatingValue("Source " + i, i)).ToArray();
        observer.Lookups = 0;
        await store.ApplyItemMetadataAsync(new()
        {
            ItemId = first.Id, ExpectedRevision = (await store.GetItemSnapshotAsync(first.Id))!.Revision,
            Ratings = MetadataValue<IReadOnlyList<MetadataRatingValue>>.From(values)
        });
        Assert.Equal(1, observer.Lookups);
        Assert.Equal(100, await db.Ratings.CountAsync());
        Assert.Equal(known.Id, (await db.ItemRatings.SingleAsync(x => x.ItemId == first.Id && x.Rating.Source == "Source 0")).RatingId);

        db.ChangeTracker.Clear();
        observer.Lookups = 0;
        await store.ApplyItemMetadataAsync(new()
        {
            ItemId = second.Id, ExpectedRevision = (await store.GetItemSnapshotAsync(second.Id))!.Revision,
            Ratings = MetadataValue<IReadOnlyList<MetadataRatingValue>>.From(values)
        });
        Assert.Equal(1, observer.Lookups);
        Assert.Equal(100, await db.Ratings.CountAsync());
        await store.ApplyItemMetadataAsync(new()
        {
            ItemId = first.Id, ExpectedRevision = (await store.GetItemSnapshotAsync(first.Id))!.Revision,
            Ratings = MetadataValue<IReadOnlyList<MetadataRatingValue>>.From([
                new(" Source 0 ", null), new("SOURCE 0", 99), new("Added", 5)])
        });
        db.ChangeTracker.Clear();
        var remaining = await db.ItemRatings.Where(x => x.ItemId == first.Id).ToListAsync();
        Assert.Equal(2, remaining.Count);
        Assert.Null(remaining.Single(x => x.RatingId == known.Id).Value);
        Assert.Equal(100, await db.ItemRatings.CountAsync(x => x.ItemId == second.Id));
        observer.Lookups = 0;
        await store.ApplyItemMetadataAsync(new()
        {
            ItemId = first.Id, ExpectedRevision = (await store.GetItemSnapshotAsync(first.Id))!.Revision,
            Ratings = MetadataValue<IReadOnlyList<MetadataRatingValue>>.From([])
        });
        Assert.Equal(0, observer.Lookups);
        db.ChangeTracker.Clear();
        Assert.Equal(0, await db.ItemRatings.CountAsync(x => x.ItemId == first.Id));
        Assert.Equal(101, await db.Ratings.CountAsync());
    }

    private sealed class RatingLookupObserver : DbCommandInterceptor
    {
        public int Lookups;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"Ratings\" AS", StringComparison.Ordinal) &&
                !command.CommandText.Contains("COUNT(", StringComparison.OrdinalIgnoreCase)) Lookups++;
            return ValueTask.FromResult(result);
        }
    }
}
