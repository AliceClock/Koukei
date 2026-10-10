using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class ProviderCacheWriteBoundaryTests
{
    private static MetadataProviderCacheValue Value(string payload) => new("tmdb", "movie:42", "neutral", payload, DateTimeOffset.UtcNow.AddHours(1));

    [Theory]
    [InlineData(false, "INSERT")] [InlineData(true, "INSERT")]
    [InlineData(false, "UPDATE")] [InlineData(true, "UPDATE")]
    [InlineData(false, "DELETE")] [InlineData(true, "DELETE")]
    public async Task Fault_rolls_back_cache_only_and_original_request_retries_without_committing_outer_work(bool borrow, string operation)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context; var store = new MetadataStore(db);
        if (operation != "INSERT") await store.PutProviderCacheAsync(Value("original"));
        var original = await db.MetadataProviderCaches.AsNoTracking().SingleOrDefaultAsync();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new Movie { Name = "Prior work" }; db.Add(sentinel); await db.SaveChangesAsync();
        // Keep unrelated clean tracking; cache failure must not detach it.
        await db.Database.ExecuteSqlRawAsync($"CREATE TRIGGER RejectCache BEFORE {operation} ON MetadataProviderCaches BEGIN SELECT RAISE(ABORT, 'failure'); END");
        Task Write() => operation == "DELETE" ? store.RemoveProviderCacheAsync("tmdb", "movie:42", "neutral") : store.PutProviderCacheAsync(Value("replacement"));
        var failure = await Assert.ThrowsAsync<DbUpdateException>(Write); Assert.Contains("failure", failure.InnerException!.Message);
        Assert.False(db.HasPendingChanges); Assert.Equal(EntityState.Unchanged, db.Entry(sentinel).State);
        Assert.Same(outer, db.Database.CurrentTransaction); Assert.True(await db.Movies.AnyAsync(x => x.Id == sentinel.Id));
        var afterFailure = await db.MetadataProviderCaches.AsNoTracking().SingleOrDefaultAsync();
        Assert.Equal(original?.Id, afterFailure?.Id); Assert.Equal(original?.PayloadJson, afterFailure?.PayloadJson);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectCache"); await Write();
        var saved = await store.GetProviderCacheAsync("tmdb", "movie:42", "neutral");
        if (operation == "DELETE") Assert.Null(saved); else Assert.Equal("replacement", saved!.PayloadJson);
        Assert.Empty(db.ChangeTracker.Entries<MetadataProviderCache>()); Assert.Equal(EntityState.Unchanged, db.Entry(sentinel).State);
        if (outer is not null)
        {
            await outer.RollbackAsync();
            var restored = await db.MetadataProviderCaches.AsNoTracking().SingleOrDefaultAsync();
            Assert.Equal(original?.Id, restored?.Id); Assert.Equal(original?.PayloadJson, restored?.PayloadJson);
            Assert.False(await db.Movies.AnyAsync(x => x.Id == sentinel.Id));
        }
        else Assert.Null(db.Database.CurrentTransaction);
    }

    [Fact]
    public async Task Pending_draft_is_neither_saved_nor_discarded_by_cache_put_or_remove()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context; var store = new MetadataStore(db);
        await store.PutProviderCacheAsync(Value("original"));
        var library = new MediaLibrary { Name = "Original" }; db.Add(library); await db.SaveChangesAsync();
        library.Name = "Unsaved";
        foreach (var remove in new[] { false, true })
        {
            Task Write() => remove ? store.RemoveProviderCacheAsync("tmdb", "movie:42", "neutral") : store.PutProviderCacheAsync(Value("replacement"));
            await Assert.ThrowsAsync<InvalidOperationException>(Write);
            Assert.True(db.HasPendingChanges); Assert.Equal("Unsaved", library.Name);
            Assert.Equal("Original", await db.MediaLibraries.AsNoTracking().Select(x => x.Name).SingleAsync());
            Assert.Equal("original", (await store.GetProviderCacheAsync("tmdb", "movie:42", "neutral"))!.PayloadJson);
            Assert.Null(db.Database.CurrentTransaction);
        }
    }
}
