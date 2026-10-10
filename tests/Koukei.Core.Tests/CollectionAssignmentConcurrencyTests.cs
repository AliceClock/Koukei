using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class CollectionAssignmentConcurrencyTests
{
    [Fact]
    public async Task Every_source_and_old_and_new_parent_requires_the_original_revision()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var old = new MovieSeries { Name = "Same" }; var target = new MovieSeries { Name = "Same" };
        var first = new Movie { Name = "First", Membership = MediaMembership.ForParent(old) };
        var second = new Movie { Name = "Second", Membership = MediaMembership.ForParent(old) };
        db.AddRange(old, target, first, second); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaCollectionService(db);
        var snapshot = await service.ReadAssignmentRevisionsAsync([first.Id, second.Id, target.Id]);
        Assert.Equal(4, snapshot.Count);
        foreach (var id in snapshot.Keys)
        {
            var stale = snapshot.ToDictionary(x => x.Key, x => x.Value); stale[id]--;
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ApplyAssignmentAsync(Request(stale)));
            var incomplete = snapshot.Where(x => x.Key != id).ToDictionary(x => x.Key, x => x.Value);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ApplyAssignmentAsync(Request(incomplete)));
            Assert.All(await db.MediaMemberships.AsNoTracking().ToArrayAsync(), edge => Assert.Equal(old.Id, edge.ParentId));
        }
        var selected = await db.Movies.SingleAsync(x => x.Id == second.Id); selected.Name = "Changed";
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ApplyAssignmentAsync(Request(snapshot)));
        Assert.All(await db.MediaMemberships.AsNoTracking().ToArrayAsync(), edge => Assert.Equal(old.Id, edge.ParentId));
        var current = await service.ReadAssignmentRevisionsAsync([first.Id, second.Id, target.Id]);
        Assert.Equal(2, (await service.ApplyAssignmentAsync(Request(current))).AffectedCount);
        Assert.All(await db.MediaMemberships.AsNoTracking().ToArrayAsync(), edge => Assert.Equal(target.Id, edge.ParentId));
        var summaries = await service.SearchAsync(new() { Kind = MediaItemKind.MovieSeries });
        foreach (var summary in summaries.Items)
            Assert.Equal(await db.MediaItems.Where(x => x.Id == summary.Id).Select(x => x.Revision).SingleAsync(), summary.Revision);
        MediaCollectionAssignment Request(IReadOnlyDictionary<Guid, long> revisions) => new()
        { CollectionKind = MediaItemKind.MovieSeries, MemberKind = MediaItemKind.Movie,
          ItemIds = [first.Id, second.Id], ExistingCollectionId = target.Id, ExpectedRevisions = revisions };
    }

    [Fact]
    public async Task Moving_a_season_requires_its_episodes_and_both_series()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var old = new TvSeries { Name = "Old" }; var target = new TvSeries { Name = "New" };
        var season = new TvSeason { Name = "Season", Membership = MediaMembership.ForParent(old) };
        var episode = new TvEpisode { Name = "Episode", Membership = MediaMembership.ForParent(season) };
        db.AddRange(old, target, season, episode); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaCollectionService(db);
        var revisions = await service.ReadAssignmentRevisionsAsync([season.Id, target.Id]);
        Assert.Equal(4, revisions.Count); Assert.Contains(episode.Id, revisions.Keys);
        var changed = await db.TvEpisodes.SingleAsync(); changed.Name = "Edited"; await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ApplyAssignmentAsync(new()
        { CollectionKind = MediaItemKind.TvSeries, MemberKind = MediaItemKind.TvSeason, ItemIds = [season.Id],
          ExistingCollectionId = target.Id, ExpectedRevisions = revisions }));
        Assert.Equal(old.Id, await db.MediaMemberships.Where(x => x.ChildId == season.Id).Select(x => x.ParentId).SingleAsync());
        Assert.Equal(season.Id, await db.MediaMemberships.Where(x => x.ChildId == episode.Id).Select(x => x.ParentId).SingleAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failure_after_creating_a_draft_rolls_back_the_assignment_and_preserves_outer_work(bool outer)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Movie" }; db.Add(movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaCollectionService(db);
        var revisions = await service.ReadAssignmentRevisionsAsync([movie.Id]);
        await using var transaction = outer ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MovieSeries { Name = "Outer" };
        if (outer) { db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); }
        var saves = 0; EventHandler<SavingChangesEventArgs> fail = (_, _) =>
        { if (++saves == 2) throw new InvalidOperationException("Injected failure"); };
        var request = new MediaCollectionAssignment { CollectionKind = MediaItemKind.MovieSeries,
          MemberKind = MediaItemKind.Movie, ItemIds = [movie.Id], NewCollectionName = "Draft", ExpectedRevisions = revisions };
        db.SavingChanges += fail;
        try { await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyAssignmentAsync(request)); }
        finally { db.SavingChanges -= fail; }
        Assert.False(await db.MovieSeries.AnyAsync(x => x.Name == "Draft"));
        Assert.Empty(await db.MediaMemberships.ToArrayAsync());
        Assert.Equal(revisions[movie.Id], await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync());
        if (outer) Assert.True(await db.MovieSeries.AnyAsync(x => x.Id == sentinel.Id));
        Assert.Equal(1, (await service.ApplyAssignmentAsync(request)).AffectedCount);
        if (outer) await transaction!.RollbackAsync();
        Assert.Equal(outer ? 0 : 1, await db.MovieSeries.CountAsync(x => x.Name == "Draft"));
    }
}
