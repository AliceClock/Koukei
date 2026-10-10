using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities.Video.TV;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MediaRootTests
{
    [Fact]
    public async Task Ancestors_follow_moves_detachment_and_renames_without_rewriting_descendants()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("roots.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var first = new TvSeries { Name = "Same name" };
        var second = new TvSeries { Name = "Same name" };
        var season = new TvSeason { Name = "Season", Membership =Koukei.Data.Entities.MediaMembership.Create(first.Id) };
        var episode = new TvEpisode { Name = "Episode", Membership =Koukei.Data.Entities.MediaMembership.Create(season.Id) };
        db.AddRange(first, second, season, episode);
        await db.SaveChangesAsync();
        var revision = episode.Revision;
        db.ChangeTracker.Clear();
        var saved = await db.TvEpisodes.Where(x => x.Id == episode.Id)
            .Select(x => x.DateLastSaved).SingleAsync();

        async Task AssertRoot(Guid expected, string name)
        {
            var stored = await db.TvEpisodes.AsNoTracking().SingleAsync(x => x.Id == episode.Id);
            Assert.Equal(expected, stored.Ancestry?.RootId);
            Assert.Equal(name, stored.Ancestry?.Name);
            Assert.Equal(season.Id, (stored.Membership == null ? (Guid?)null : stored.Membership.ParentId));
            Assert.Equal(revision, stored.Revision);
            Assert.Equal(saved, stored.DateLastSaved);
        }

        await AssertRoot(first.Id, first.Name);
        var trackedSeason = await db.TvSeasons.SingleAsync(x => x.Id == season.Id);
        trackedSeason.SetParentId(second.Id);
        await db.SaveChangesAsync();
        await AssertRoot(second.Id, second.Name);
        var trackedSeries = await db.TvSeries.SingleAsync(x => x.Id == second.Id);
        trackedSeries.Name = "Renamed series";
        await db.SaveChangesAsync();
        await AssertRoot(second.Id, trackedSeries.Name);
        trackedSeason.SetParentId(null);
        await db.SaveChangesAsync();
        await AssertRoot(season.Id, season.Name);
        Assert.True((await SqliteTestDatabase.VerifySchemaAsync(path)).IsValid);
    }

    [Fact]
    public async Task Schema_verification_rejects_same_named_view_with_wrong_definition()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("tampered-roots.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        await db.Database.ExecuteSqlRawAsync("DROP VIEW MediaRoots");
        await db.Database.ExecuteSqlRawAsync("""
            CREATE VIEW MediaRoots AS
            SELECT Id AS ItemId, ParentId AS RootId, ItemKind AS Kind, Name
            FROM MediaItems WHERE ParentId IS NOT NULL
            """);
        Assert.False((await SqliteTestDatabase.VerifySchemaAsync(path)).IsValid);
    }
}
