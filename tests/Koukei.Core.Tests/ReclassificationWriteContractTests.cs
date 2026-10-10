using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class ReclassificationWriteContractTests
{
    [Fact]
    public async Task Missing_or_stale_related_versions_reject_conversion_and_no_op_requests()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var album = new MusicAlbum { Name = "Album" }; var song = new Music { Name = "Song", Membership = MediaMembership.ForParent(album) };
        var video = new MusicVideo { Name = "Video" };
        db.AddRange(album, song, video); await db.SaveChangesAsync();
        var relation = new MediaRelation { SourceId = video.Id, TargetId = song.Id, Kind = MediaRelationKind.MusicVideo };
        db.Add(relation); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaLibraryService(db);
        var snapshot = await service.ReadReclassificationRevisionsAsync([video.Id]); Assert.Equal(3, snapshot.Count);
        foreach (var id in snapshot.Keys)
        {
            var stale = snapshot.ToDictionary(x => x.Key, x => x.Value); stale[id]--;
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ReclassifyAsync(Request(MediaItemKind.Movie), stale));
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ReclassifyAsync(Request(MediaItemKind.MusicVideo), stale));
            var incomplete = snapshot.Where(x => x.Key != id).ToDictionary(x => x.Key, x => x.Value);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ReclassifyAsync(Request(MediaItemKind.Movie), incomplete));
        }
        Assert.False(await service.ReclassifyAsync(Request(MediaItemKind.MusicVideo), snapshot));
        Assert.Equal(snapshot[video.Id], await Revision(video.Id));
        var currentSong = await db.MusicTracks.SingleAsync(); currentSong.Name = "Edited"; await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ReclassifyAsync(Request(MediaItemKind.Movie), snapshot));
        Assert.Equal(relation.Id, (await db.MediaRelations.AsNoTracking().SingleAsync()).Id);
        Assert.True(await db.MusicVideos.AnyAsync(x => x.Id == video.Id));
        var current = await service.ReadReclassificationRevisionsAsync([video.Id]);
        Assert.True(await service.ReclassifyAsync(Request(MediaItemKind.Movie), current));
        Assert.True(await db.Movies.AnyAsync(x => x.Id == video.Id)); Assert.Empty(await db.MediaRelations.ToArrayAsync());
        Assert.True(await Revision(video.Id) > current[video.Id]); Assert.True(await Revision(song.Id) > current[song.Id]);
        IReadOnlyList<MediaLibraryKindAssignment> Request(MediaItemKind kind) => [new() { ItemId = video.Id, Kind = kind }];
        Task<long> Revision(Guid id) => db.MediaItems.Where(x => x.Id == id).Select(x => x.Revision).SingleAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Batch_failure_restores_types_membership_related_videos_and_all_versions(bool outer)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var series = new MovieSeries { Name = "Series" };
        var first = new Movie { Name = "First", Membership = MediaMembership.ForParent(series) };
        var second = new Movie { Name = "Fail" }; var clip = new VideoRecording { Name = "Clip" };
        db.AddRange(series, first, second, clip); await db.SaveChangesAsync();
        db.Add(new MediaRelatedVideo { OwnerItemId = first.Id, VideoItemId = clip.Id }); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaLibraryService(db);
        var snapshot = await service.ReadReclassificationRevisionsAsync([first.Id, second.Id]); Assert.Equal(4, snapshot.Count);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectTypeChange BEFORE UPDATE OF ItemKind ON MediaItems WHEN OLD.Name = 'Fail' BEGIN SELECT RAISE(ABORT, 'Injected failure'); END;");
        await using var transaction = outer ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new Movie { Name = "Outer saved work" };
        if (outer) { db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); }
        IReadOnlyList<MediaLibraryKindAssignment> request = [new() { ItemId = first.Id, Kind = MediaItemKind.VideoRecording },
            new() { ItemId = second.Id, Kind = MediaItemKind.VideoRecording }];
        await Assert.ThrowsAsync<SqliteException>(() => service.ReclassifyAsync(request, snapshot));
        Assert.True(await db.Movies.AnyAsync(x => x.Id == first.Id)); Assert.True(await db.Movies.AnyAsync(x => x.Id == second.Id));
        Assert.Equal(series.Id, await db.MediaMemberships.Where(x => x.ChildId == first.Id).Select(x => x.ParentId).SingleAsync());
        Assert.Equal(first.Id, (await db.MediaRelatedVideos.AsNoTracking().SingleAsync()).OwnerItemId);
        Assert.Equal(snapshot.OrderBy(x => x.Key), (await service.ReadReclassificationRevisionsAsync([first.Id, second.Id])).OrderBy(x => x.Key));
        if (outer) Assert.True(await db.Movies.AnyAsync(x => x.Id == sentinel.Id));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectTypeChange;");
        Assert.True(await service.ReclassifyAsync(request, snapshot));
        Assert.Empty(await db.MediaRelatedVideos.ToArrayAsync()); Assert.Empty(await db.MediaMemberships.ToArrayAsync());
        Assert.Equal(3, await db.VideoRecordings.CountAsync());
        if (outer)
        {
            await transaction!.RollbackAsync();
            Assert.Equal(2, await db.Movies.CountAsync()); Assert.Single(await db.MediaRelatedVideos.ToArrayAsync());
            Assert.Single(await db.MediaMemberships.ToArrayAsync());
        }
    }
}
