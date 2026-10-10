using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities.Video;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MediaRelatedVideoServiceTests
{
    [Fact]
    public async Task Related_video_has_one_owner_and_can_be_explicitly_reassigned_or_unlinked()
    {
        await using var database = await TestDatabase.CreateAsync();
        var firstMovie = new Movie { Name = "First" };
        var secondMovie = new Movie { Name = "Second" };
        var trailer = new VideoRecording { Name = "Trailer" };
        var firstLibrary = new MediaLibrary { Name = "Films" };
        var secondLibrary = new MediaLibrary { Name = "Extras" };
        firstMovie.LibraryMemberships.Add(new() { Library = firstLibrary });
        trailer.LibraryMemberships.Add(new() { Library = secondLibrary });
        database.Context.AddRange(firstMovie, secondMovie, trailer);
        await database.Context.SaveChangesAsync();
        var service = new MediaRelatedVideoService(database.Context);

        await service.SetOwnerAsync(trailer.Id, firstMovie.Id, MediaRelatedVideoKind.Trailer, new Dictionary<Guid, long> { [trailer.Id] = 1, [firstMovie.Id] = 1 }, 2, false);
        var relation = await service.GetOwnerAsync(trailer.Id);
        Assert.Equal(firstMovie.Id, relation!.OwnerItemId);
        Assert.Equal(MediaRelatedVideoKind.Trailer, relation.Kind);

        var conflict = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SetOwnerAsync(trailer.Id, secondMovie.Id, MediaRelatedVideoKind.Featurette, new Dictionary<Guid, long> { [trailer.Id] = 2, [firstMovie.Id] = 2, [secondMovie.Id] = 1 }, 0, false));
        Assert.Equal("related-video.owner-conflict", conflict.Message);

        await service.SetOwnerAsync(trailer.Id, secondMovie.Id, MediaRelatedVideoKind.Featurette, new Dictionary<Guid, long> { [trailer.Id] = 2, [firstMovie.Id] = 2, [secondMovie.Id] = 1 }, 0, true);
        relation = await service.GetOwnerAsync(trailer.Id);
        Assert.Equal(secondMovie.Id, relation!.OwnerItemId);
        Assert.Equal(0, relation.SortOrder);
        Assert.True(await service.RemoveAsync(trailer.Id, new Dictionary<Guid, long> { [trailer.Id] = 3, [secondMovie.Id] = 2 }));
        Assert.False(await service.RemoveAsync(trailer.Id, new Dictionary<Guid, long> { [trailer.Id] = 4 }));
        Assert.Equal(firstLibrary.Id, await database.Context.LibraryMemberships
            .Where(link => link.ItemId == firstMovie.Id).Select(link => link.LibraryId).SingleAsync());
        Assert.Equal(secondLibrary.Id, await database.Context.LibraryMemberships
            .Where(link => link.ItemId == trailer.Id).Select(link => link.LibraryId).SingleAsync());
        Assert.False(await database.Context.LibraryMemberships.AnyAsync(link => link.ItemId == secondMovie.Id));
    }

    [Fact]
    public async Task Related_video_rejects_semantic_media_as_the_video_side()
    {
        await using var database = await TestDatabase.CreateAsync();
        var owner = new Movie { Name = "Owner" };
        var invalidVideo = new Movie { Name = "Not a related clip" };
        database.Context.AddRange(owner, invalidVideo);
        await database.Context.SaveChangesAsync();
        var service = new MediaRelatedVideoService(database.Context);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SetOwnerAsync(invalidVideo.Id, owner.Id, MediaRelatedVideoKind.Other, new Dictionary<Guid, long> { [invalidVideo.Id] = 1, [owner.Id] = 1 }, 0, false));
    }
    [Fact]
    public async Task Stale_or_incomplete_endpoint_versions_cannot_reassign_or_remove_the_winner()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var first = new Movie { Name = "Same" }; var second = new Movie { Name = "Same" }; var video = new VideoRecording { Name = "Clip" };
        db.AddRange(first, second, video); await db.SaveChangesAsync();
        var service = new MediaRelatedVideoService(db);
        var original = await db.MediaItems.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Revision);
        await service.SetOwnerAsync(video.Id, first.Id, MediaRelatedVideoKind.Trailer, original);
        var current = await db.MediaItems.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Revision);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.SetOwnerAsync(video.Id, second.Id,
            MediaRelatedVideoKind.Other, original, allowReassign: true));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.SetOwnerAsync(video.Id, second.Id,
            MediaRelatedVideoKind.Other, new Dictionary<Guid, long> { [video.Id] = current[video.Id], [second.Id] = current[second.Id] }, allowReassign: true));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.RemoveAsync(video.Id, original));
        Assert.Equal(first.Id, (await service.GetOwnerAsync(video.Id))!.OwnerItemId);
        Assert.Equal(current.OrderBy(x => x.Key), (await db.MediaItems.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Revision)).OrderBy(x => x.Key));
        Assert.False(await service.SetOwnerAsync(video.Id, first.Id, MediaRelatedVideoKind.Trailer, current));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SetOwnerAsync(video.Id, first.Id, MediaRelatedVideoKind.Trailer, current, -1));
        db.ChangeTracker.Clear(); db.Remove(await db.MediaItems.SingleAsync(x => x.Id == second.Id)); await db.SaveChangesAsync();
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.SetOwnerAsync(video.Id, second.Id, MediaRelatedVideoKind.Other, current, allowReassign: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_reassignment_rolls_back_relations_revisions_and_only_its_outer_savepoint(bool outer)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var first = new Movie { Name = "First" }; var second = new Movie { Name = "Second" }; var video = new VideoRecording { Name = "Clip" };
        db.AddRange(first, second, video); await db.SaveChangesAsync();
        var service = new MediaRelatedVideoService(db);
        await service.SetOwnerAsync(video.Id, first.Id, MediaRelatedVideoKind.Trailer,
            await db.MediaItems.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Revision));
        var expected = await db.MediaItems.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Revision);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_related_video BEFORE UPDATE ON MediaItems WHEN NEW.Id = '" + second.Id.ToString().ToUpperInvariant() + "' BEGIN SELECT RAISE(ABORT, 'Injected related video failure'); END;");
        await using var transaction = outer ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new Movie { Name = "Outer work" };
        if (outer) { db.Add(sentinel); await db.SaveChangesAsync(); }
        await Assert.ThrowsAsync<DbUpdateException>(() => service.SetOwnerAsync(video.Id, second.Id,
            MediaRelatedVideoKind.Featurette, expected, allowReassign: true));
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(first.Id, (await service.GetOwnerAsync(video.Id))!.OwnerItemId);
        var actual = await db.MediaItems.AsNoTracking().Where(x => x.Id != sentinel.Id).ToDictionaryAsync(x => x.Id, x => x.Revision);
        Assert.Equal(expected.OrderBy(x => x.Key), actual.OrderBy(x => x.Key));
        if (outer) { Assert.True(await db.MediaItems.AnyAsync(x => x.Id == sentinel.Id)); await transaction!.CommitAsync(); }
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_related_video");
        Assert.True(await service.SetOwnerAsync(video.Id, second.Id, MediaRelatedVideoKind.Featurette, expected, allowReassign: true));
        Assert.Equal(second.Id, (await service.GetOwnerAsync(video.Id))!.OwnerItemId);
    }

    [Fact]
    public async Task Pending_unrelated_edits_are_preserved_and_not_committed_by_relationship_save()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var owner = new Movie { Name = "Owner" }; var video = new VideoRecording { Name = "Clip" };
        db.AddRange(owner, video); await db.SaveChangesAsync(); owner.Name = "Unsaved";
        await Assert.ThrowsAsync<InvalidOperationException>(() => new MediaRelatedVideoService(db).SetOwnerAsync(video.Id, owner.Id,
            MediaRelatedVideoKind.Trailer, new Dictionary<Guid, long> { [video.Id] = 1, [owner.Id] = 1 }));
        Assert.Equal("Unsaved", owner.Name); Assert.True(db.ChangeTracker.HasChanges());
        Assert.Empty(await db.MediaRelatedVideos.AsNoTracking().ToListAsync());
    }

}
