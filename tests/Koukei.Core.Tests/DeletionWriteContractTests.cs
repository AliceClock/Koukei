using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class DeletionWriteContractTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Preview_rejects_changes_to_parent_related_video_or_referencing_playlist(int changed)
    {
        await using var database = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken); var db = database.Context;
        var parent = new MovieSeries { Name = "Parent" }; var movie = new Movie { Name = "Movie", Membership = MediaMembership.ForParent(parent) };
        var clip = new VideoRecording { Name = "Clip" }; var list = new Playlist { Name = "List" };
        db.AddRange(parent, movie, clip, list); await db.SaveChangesAsync();
        db.AddRange(new MediaRelatedVideo { OwnerItemId = movie.Id, VideoItemId = clip.Id }, new PlaylistItem { PlaylistId = list.Id, ItemId = movie.Id });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaDeletionService(db);
        var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = [movie.Id] };
        var preview = await service.PreviewAsync(request);
        var originalMovieRevision = await db.MediaItems.Where(item => item.Id == movie.Id).Select(item => item.Revision).SingleAsync();
        if (changed == 0) (await db.MovieSeries.SingleAsync()).Name = "Edited parent";
        else if (changed == 1) (await db.VideoRecordings.SingleAsync()).Name = "Edited clip";
        else (await db.Playlists.SingleAsync()).Name = "Edited list";
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Equal(originalMovieRevision, await db.MediaItems.Where(item => item.Id == movie.Id).Select(item => item.Revision).SingleAsync());
        await Assert.ThrowsAsync<MediaDeletionChangedException>(() => service.DeleteAsync(request, preview.Token));
        Assert.True(await db.Movies.AnyAsync()); Assert.Single(await db.MediaMemberships.ToArrayAsync());
        Assert.Single(await db.MediaRelatedVideos.ToArrayAsync()); Assert.Single(await db.PlaylistItems.ToArrayAsync());
        var fresh = await service.PreviewAsync(request); Assert.NotEqual(preview.Token, fresh.Token);
        await service.DeleteAsync(request, fresh.Token);
        Assert.False(await db.Movies.AnyAsync()); Assert.True(await db.VideoRecordings.AnyAsync()); Assert.True(await db.Playlists.AnyAsync());
    }

    [Fact]
    public async Task Core_collection_mutators_require_a_deletion_transaction()
    {
        await using var database = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken); var service = new MediaCollectionService(database.Context);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteStructureCoreAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RemoveMembershipsCoreAsync(Guid.NewGuid(), [Guid.NewGuid()]));
        Assert.Null(typeof(MediaCollectionService).GetMethod("DeleteAsync"));
        Assert.Null(typeof(MediaCollectionService).GetMethod("RemoveItemsAsync"));
        Assert.Null(typeof(MediaLibraryService).GetMethod("DeleteAsync"));
    }

    [Fact]
    public async Task Outer_transaction_failure_preserves_prior_work_and_retry_uses_the_original_preview()
    {
        await using var database = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken); var db = database.Context;
        var first = new MovieSeries { Id = Guid.Parse("00000000-0000-0000-0000-000000000001"), Name = "First" };
        var last = new MovieSeries { Id = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"), Name = "Reject" };
        var movie = new Movie { Name = "Member", Membership = MediaMembership.ForParent(first) };
        db.AddRange(first, last, movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var revisions = await db.MediaItems.AsNoTracking().ToDictionaryAsync(item => item.Id, item => item.Revision);
        var service = new MediaDeletionService(db);
        var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.CollectionStructure, Ids = [first.Id, last.Id] };
        var preview = await service.PreviewAsync(request);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectDelete BEFORE DELETE ON MediaItems WHEN OLD.Name = 'Reject' BEGIN SELECT RAISE(ABORT, 'Injected failure'); END;");
        await using var transaction = await db.Database.BeginTransactionAsync();
        var sentinel = new Movie { Name = "Prior work" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<DbUpdateException>(() => service.DeleteAsync(request, preview.Token));
        Assert.True(await db.Movies.AnyAsync(item => item.Id == sentinel.Id));
        Assert.Equal(first.Id, (await db.MediaMemberships.AsNoTracking().SingleAsync()).ParentId);
        foreach (var pair in revisions) Assert.Equal(pair.Value, await db.MediaItems.Where(item => item.Id == pair.Key).Select(item => item.Revision).SingleAsync());
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectDelete;");
        await service.DeleteAsync(request, preview.Token); Assert.Empty(await db.MovieSeries.ToArrayAsync()); Assert.Empty(await db.MediaMemberships.ToArrayAsync());
        await transaction.RollbackAsync();
        Assert.Equal(2, await db.MovieSeries.CountAsync()); Assert.Equal(first.Id, (await db.MediaMemberships.AsNoTracking().SingleAsync()).ParentId);
        Assert.False(await db.Movies.AnyAsync(item => item.Id == sentinel.Id));
    }
}
