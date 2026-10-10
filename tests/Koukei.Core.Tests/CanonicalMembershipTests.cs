using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video.TV;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class CanonicalMembershipTests
{
    [Fact]
    public async Task Competing_parent_changes_preserve_the_winning_edge_and_owner_revisions()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("membership.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var first = SqliteTestDatabase.CreateContext(path);
        var album = new MusicAlbum { Name = "Same" };
        var target = new MusicAlbum { Name = "Same" };
        var track = new Music { Name = "Track", Membership = MediaMembership.ForParent(album) };
        first.AddRange(track, target);
        await first.SaveChangesAsync();
        var originalAlbumRevision = album.Revision;
        var targetRevision = target.Revision;
        await using var second = SqliteTestDatabase.CreateContext(path);
        var stale = await second.MusicTracks.SingleAsync(x => x.Id == track.Id);
        track.SetParentId(target.Id);
        await first.SaveChangesAsync();
        Assert.True(album.Revision > originalAlbumRevision);
        Assert.True(target.Revision > targetRevision);
        stale.SetParentId(null);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        await using var verify = SqliteTestDatabase.CreateContext(path);
        var edge = await verify.MediaMemberships.SingleAsync(x => x.ChildId == track.Id);
        Assert.Equal(target.Id, edge.ParentId);
        Assert.Equal(track.Revision, (await verify.MusicTracks.SingleAsync(x => x.Id == track.Id)).Revision);
    }

    [Fact]
    public async Task Season_number_uniqueness_covers_both_edge_moves_and_number_edits()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("seasons.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var series = new TvSeries { Name = "Series" };
        var first = new TvSeason { Name = "First", IndexNumber = 1, Membership = MediaMembership.ForParent(series) };
        var second = new TvSeason { Name = "Second", IndexNumber = 2, Membership = MediaMembership.ForParent(series) };
        db.AddRange(first, second);
        await db.SaveChangesAsync();
        second.IndexNumber = 1;
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        var detached = new TvSeason { Name = "Detached", IndexNumber = 1 };
        db.Add(detached);
        await db.SaveChangesAsync();
        detached.SetParentId(series.Id);
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.False(await db.MediaMemberships.AnyAsync(x => x.ChildId == detached.Id));
    }
}
