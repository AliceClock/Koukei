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

public sealed class ClassificationBatchTests
{
    [Fact]
    public async Task Metadata_reuses_classifications_across_works_batches_unknown_names_and_rolls_back_read_failure()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var observer = new QueryObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection).EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var tags = Enumerable.Range(0, 501).Select(i => new Tag { Name = "Tag " + i }).ToArray();
        var genres = Enumerable.Range(0, 501).Select(i => new Genre { Name = "Genre " + i }).ToArray();
        var movies = Enumerable.Range(0, 3).Select(_ => new Movie { Name = "Same" }).ToArray();
        db.AddRange(tags); db.AddRange(genres); db.AddRange(movies);
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var store = new MetadataStore(db);
        async Task<MetadataItemUpdate> Update(Guid id) => new()
        {
            ItemId = id, ExpectedRevision = (await store.GetItemSnapshotAsync(id))!.Revision, Name = MetadataValue<string>.From("Applied"),
            Tags = MetadataValue<IReadOnlyList<string>>.From(tags.Select(x => " " + x.Name.ToUpperInvariant() + " ").ToArray()),
            Genres = MetadataValue<IReadOnlyList<string>>.From(genres.Select(x => x.Name.ToLowerInvariant()).ToArray())
        };
        observer.FailAt = 4;
        await Assert.ThrowsAsync<InjectedFailure>(async () => await store.ApplyItemMetadataAsync(await Update(movies[0].Id)));
        Assert.Equal(4, observer.Reads);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal("Same", await db.MediaItems.Where(x => x.Id == movies[0].Id).Select(x => x.Name).SingleAsync());
        Assert.Empty(await db.ItemTags.ToListAsync()); Assert.Empty(await db.ItemGenres.ToListAsync());
        observer.FailAt = null; observer.Reads = 0;
        foreach (var movie in movies) await store.ApplyItemMetadataAsync(await Update(movie.Id));
        Assert.Equal(4, observer.Reads); // Two batches per dictionary, shared by all three works.
        Assert.Equal(501, await db.Tags.CountAsync()); Assert.Equal(501, await db.Genres.CountAsync());
        var expectedTags = tags.Select(x => x.Id).ToHashSet();
        var expectedGenres = genres.Select(x => x.Id).ToHashSet();
        foreach (var movie in movies)
        {
            Assert.True(expectedTags.SetEquals(await db.ItemTags.Where(x => x.ItemId == movie.Id).Select(x => x.TagId).ToListAsync()));
            Assert.True(expectedGenres.SetEquals(await db.ItemGenres.Where(x => x.ItemId == movie.Id).Select(x => x.GenreId).ToListAsync()));
        }
        await store.ApplyItemMetadataAsync(new()
        { ItemId = movies[0].Id, ExpectedRevision = (await store.GetItemSnapshotAsync(movies[0].Id))!.Revision, Tags = MetadataValue<IReadOnlyList<string>>.From([]) });
        Assert.Equal(4, observer.Reads);
        Assert.Equal(1002, await db.ItemTags.CountAsync()); Assert.Equal(1503, await db.ItemGenres.CountAsync());
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ClassificationResolver.ResolveAsync<Tag>(db, [tags[0].Name], cancelled.Token));
        Assert.Equal(4, observer.Reads);
    }

    private sealed class InjectedFailure : Exception;
    private sealed class QueryObserver : DbCommandInterceptor
    {
        public int Reads;
        public int? FailAt;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("Koukei classification: identity batch", StringComparison.Ordinal) && ++Reads == FailAt)
                throw new InjectedFailure();
            return ValueTask.FromResult(result);
        }
    }
}
