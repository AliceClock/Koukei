using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class RefreshJobWriteBoundaryTests
{
    public static IEnumerable<object[]> Actions() => new[] { "create", "start", "update", "review", "complete", "cancel", "interrupt" }
        .SelectMany(action => new[] { new object[] { action, false }, new object[] { action, true } });

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Every_job_write_retries_fault_and_preserves_outer_work_and_media_revision(string action, bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context; var store = new MetadataStore(db);
        var movie = new Movie { Name = "Movie" }; db.Add(movie); await db.SaveChangesAsync(); var mediaRevision = movie.Revision;
        var create = new MetadataRefreshJobCreate(null, MetadataRefreshTrigger.Manual, MetadataRefreshMode.FillMissing, [movie.Id]);
        var id = Guid.Empty;
        if (action != "create")
        {
            id = (await store.CreateRefreshJobAsync(create)).Id;
            if (action != "start") await store.StartRefreshJobAsync(id);
            if (action == "review")
            {
                await store.UpdateRefreshJobItemAsync(id, new(movie.Id, MetadataRefreshItemStatus.AwaitingConfirmation));
                await store.CompleteRefreshJobAsync(id, MetadataRefreshJobStatus.CompletedWithErrors);
            }
        }
        var before = id == Guid.Empty ? null : await store.GetRefreshJobAsync(id);
        var beforeStatus = await db.Movies.AsNoTracking().Select(x => x.MetadataStatus).SingleAsync();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync();
        Task Write() => action switch
        {
            "create" => store.CreateRefreshJobAsync(create), "start" => store.StartRefreshJobAsync(id),
            "update" => store.UpdateRefreshJobItemAsync(id, new(movie.Id, MetadataRefreshItemStatus.Completed)),
            "review" => store.CompleteAwaitingRefreshJobItemAsync(id, movie.Id),
            "complete" => store.CompleteRefreshJobAsync(id, MetadataRefreshJobStatus.Completed),
            "cancel" => store.CancelRefreshJobAsync(id), "interrupt" => store.InterruptActiveRefreshJobsAsync(),
            _ => throw new InvalidOperationException()
        };
        var operation = action == "create" ? "INSERT" : "UPDATE";
        await db.Database.ExecuteSqlRawAsync($"CREATE TRIGGER RejectJobBoundary BEFORE {operation} ON MetadataRefreshJobs BEGIN SELECT RAISE(ABORT, 'failure'); END");
        var failure = await Assert.ThrowsAsync<DbUpdateException>(Write); Assert.Contains("failure", failure.InnerException!.Message);
        Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.Equal(EntityState.Unchanged, db.Entry(sentinel).State); Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        Assert.Empty(db.ChangeTracker.Entries<MetadataRefreshJob>()); Assert.Empty(db.ChangeTracker.Entries<MetadataRefreshJobItem>());
        Assert.Equal(beforeStatus, await db.Movies.AsNoTracking().Select(x => x.MetadataStatus).SingleAsync());
        Assert.Equal(mediaRevision, await db.Movies.AsNoTracking().Select(x => x.Revision).SingleAsync());
        if (before is null) Assert.Empty(await db.MetadataRefreshJobs.ToArrayAsync());
        else
        {
            var after = (await store.GetRefreshJobAsync(id))!;
            Assert.Equal(before.Status, after.Status); Assert.Equal(before.CompletedItems, after.CompletedItems);
            Assert.Equal(Assert.Single(before.Items).Status, Assert.Single(after.Items).Status);
        }
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectJobBoundary"); await Write();
        Assert.Equal(mediaRevision, await db.Movies.AsNoTracking().Select(x => x.Revision).SingleAsync());
        Assert.False(db.HasPendingChanges);
        if (outer is not null)
        {
            await outer.RollbackAsync();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
            Assert.Equal(beforeStatus, await db.Movies.AsNoTracking().Select(x => x.MetadataStatus).SingleAsync());
            if (before is null) Assert.Empty(await db.MetadataRefreshJobs.ToArrayAsync());
            else Assert.Equal(before.Status, (await store.GetRefreshJobAsync(id))!.Status);
        }
    }

    [Fact]
    public async Task Unsaved_draft_is_not_saved_or_cleared_by_any_job_entry()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context; var store = new MetadataStore(db);
        var library = new MediaLibrary { Name = "Original" }; db.Add(library); await db.SaveChangesAsync(); library.Name = "Unsaved";
        foreach (var action in new[] { "create", "start", "update", "review", "complete", "cancel", "interrupt" })
        {
            Task Write() => action switch
            {
                "create" => store.CreateRefreshJobAsync(new(null, MetadataRefreshTrigger.Manual, MetadataRefreshMode.FillMissing, [])),
                "start" => store.StartRefreshJobAsync(Guid.NewGuid()), "update" => store.UpdateRefreshJobItemAsync(Guid.NewGuid(), new(Guid.NewGuid(), MetadataRefreshItemStatus.Completed)),
                "review" => store.CompleteAwaitingRefreshJobItemAsync(Guid.NewGuid(), Guid.NewGuid()),
                "complete" => store.CompleteRefreshJobAsync(Guid.NewGuid(), MetadataRefreshJobStatus.Completed),
                "cancel" => store.CancelRefreshJobAsync(Guid.NewGuid()), "interrupt" => store.InterruptActiveRefreshJobsAsync(),
                _ => throw new InvalidOperationException()
            };
            var error = await Assert.ThrowsAsync<InvalidOperationException>(Write); Assert.Contains("pending edits", error.Message);
            Assert.True(db.HasPendingChanges); Assert.Equal("Unsaved", library.Name); Assert.Null(db.Database.CurrentTransaction);
            Assert.Equal("Original", await db.MediaLibraries.AsNoTracking().Select(x => x.Name).SingleAsync());
            Assert.Empty(await db.MetadataRefreshJobs.ToArrayAsync());
        }
    }
}
