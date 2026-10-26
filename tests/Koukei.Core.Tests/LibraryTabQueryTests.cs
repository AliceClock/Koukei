using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Core.Tests;

/// <summary>Queries behind the category tabs: content forms, "Other", whole works, and the eighth category.</summary>
public sealed class LibraryTabQueryTests
{
    private static GenericMediaEntry Entry(string name, string? category, string? form, bool playable = true)
    {
        var item = new GenericMediaEntry
        {
            Name = name, PrimaryCategory = category, ContentForm = form,
            PrimaryCategoryOrigin = category is null ? null : PrimaryCategoryOrigin.User
        };
        if (playable) item.Versions.Add(Version());
        return item;
    }

    private static MediaVersion Version()
    {
        var file = new MediaFile { Path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mkv"), FileName = "part", Availability = MediaFileAvailability.Unmanaged };
        return new() { MediaClass = MediaType.Video, IsDefault = true, Parts = [new() { File = file, FileId = file.Id }] };
    }

    private static T Playable<T>(T item, MediaItem? parent = null) where T : MediaItem
    {
        item.Versions.Add(Version());
        item.Membership = MediaMembership.ForParent(parent);
        return item;
    }

    [Fact]
    public async Task Learning_is_a_primary_category()
    {
        await using var db = await TestDatabase.CreateFromTemplateAsync();
        var item = Entry("Lecture", null, null);
        db.Context.Add(item); await db.Context.SaveChangesAsync();
        await new MediaLibraryService(db.Context).AssignPrimaryCategoriesAsync(
            [new(item.Id, PrimaryMediaCategories.Learning, "lecture", ChangeContentForm: true)],
            new Dictionary<Guid, long> { [item.Id] = item.Revision });
        var page = await new MediaLibraryService(db.Context).SearchAsync(new() { PrimaryCategory = "learning", ContentForms = ["lecture"] });
        Assert.Equal(item.Id, Assert.Single(page.Items).Id);
    }

    [Fact]
    public async Task Other_tab_holds_items_without_a_listed_form_including_legacy_forms()
    {
        await using var db = await TestDatabase.CreateFromTemplateAsync();
        var theatre = Entry("Play", "performances", "theatre");
        var legacy = Entry("Old stage", "performances", "stage_performance");
        var none = Entry("Untyped", "performances", null);
        db.Context.AddRange(theatre, legacy, none); await db.Context.SaveChangesAsync();
        var library = new MediaLibraryService(db.Context);
        var tab = await library.SearchAsync(new() { PrimaryCategory = "performances", ContentForms = ["theatre"] });
        Assert.Equal(theatre.Id, Assert.Single(tab.Items).Id);
        var other = await library.SearchAsync(new() { PrimaryCategory = "performances", ExcludedContentForms = ["theatre", "dance", "gala"] });
        Assert.Equal(new[] { legacy.Id, none.Id }.Order(), other.Items.Select(i => i.Id).Order());
        await Assert.ThrowsAsync<ArgumentException>(() => library.SearchAsync(new() { ContentForms = ["not_a_form"] }));
    }

    [Fact]
    public async Task Works_only_lists_a_series_once_and_skips_empty_collections()
    {
        await using var db = await TestDatabase.CreateFromTemplateAsync();
        var series = new MovieSeries { Name = "Trilogy" };
        var first = Playable(new Movie { Name = "Part one" }, series);
        var second = Playable(new Movie { Name = "Part two" }, series);
        var single = Playable(new Movie { Name = "Standalone" });
        var empty = new MovieSeries { Name = "Nothing yet" };
        var show = new TvSeries { Name = "Show" };
        var season = new TvSeason { Name = "Season 1", Membership = MediaMembership.ForParent(show) };
        var episode = Playable(new TvEpisode { Name = "Pilot" }, season);
        db.Context.AddRange(first, second, single, empty, episode); await db.Context.SaveChangesAsync();
        var library = new MediaLibraryService(db.Context);
        var movies = await library.SearchAsync(new() { PrimaryCategory = "film_tv", ContentForms = ["movie"], WorksOnly = true });
        Assert.Equal(new[] { series.Id, single.Id }.Order(), movies.Items.Select(i => i.Id).Order());
        var shows = await library.SearchAsync(new() { PrimaryCategory = "film_tv", ContentForms = ["episode"], WorksOnly = true });
        Assert.Equal(show.Id, Assert.Single(shows.Items).Id);
    }

    [Fact]
    public async Task Cursor_is_bound_to_the_tab_and_pages_by_rating()
    {
        await using var db = await TestDatabase.CreateFromTemplateAsync();
        var source = new Rating { Source = "test" };
        var items = Enumerable.Range(0, 5).Select(index => Entry($"Talk {index}", "learning", "lecture")).ToArray();
        for (var index = 0; index < items.Length; index++)
            items[index].Ratings.Add(new ItemRating { Rating = source, Value = index == 4 ? null : index });
        db.Context.AddRange(items); await db.Context.SaveChangesAsync();
        var library = new MediaLibraryService(db.Context);
        var query = new MediaLibraryQuery
        {
            PrimaryCategory = "learning", ContentForms = ["lecture"], SortField = MediaLibrarySortField.CommunityRating,
            SortDirection = SortDirection.Descending, Take = 2
        };
        var seen = new List<Guid>();
        string? cursor = null;
        do
        {
            query.Cursor = cursor;
            var page = await library.SearchAsync(query);
            seen.AddRange(page.Items.Select(i => i.Id));
            cursor = page.NextCursor;
        } while (cursor is not null);
        Assert.Equal(new[] { items[3].Id, items[2].Id, items[1].Id, items[0].Id, items[4].Id }, seen);
        var first = await library.SearchAsync(new() { PrimaryCategory = "learning", ContentForms = ["lecture"], Take = 1 });
        await Assert.ThrowsAsync<ArgumentException>(() => library.SearchAsync(new()
        {
            PrimaryCategory = "learning", ExcludedContentForms = ["lecture"], Take = 1, Cursor = first.NextCursor
        }));
    }

    [Fact]
    public async Task Reclassifying_a_series_moves_its_seasons_and_episodes()
    {
        await using var db = await TestDatabase.CreateFromTemplateAsync();
        var show = new TvSeries { Name = "Match of the season" };
        var season = new TvSeason { Name = "2024", Membership = MediaMembership.ForParent(show) };
        var episode = Playable(new TvEpisode { Name = "Round 1" }, season);
        var unrelated = Playable(new TvEpisode { Name = "Elsewhere" });
        db.Context.AddRange(episode, unrelated); await db.Context.SaveChangesAsync();
        await new MediaLibraryService(db.Context).AssignPrimaryCategoriesAsync(
            [new(show.Id, PrimaryMediaCategories.Sports, "sports_event", ChangeContentForm: true, IncludeDescendants: true)],
            new Dictionary<Guid, long> { [show.Id] = show.Revision });
        var saved = await db.Context.MediaItems.AsNoTracking().ToDictionaryAsync(i => i.Id);
        foreach (var id in new[] { show.Id, season.Id, episode.Id })
        {
            Assert.Equal("sports", saved[id].PrimaryCategory);
            Assert.Equal("sports_event", saved[id].ContentForm);
            Assert.Equal(PrimaryCategoryOrigin.User, saved[id].PrimaryCategoryOrigin);
        }
        Assert.Equal("film_tv", saved[unrelated.Id].PrimaryCategory);
    }

    [Fact]
    public async Task Upgrade_accepts_learning_and_classifies_existing_collections_like_their_members()
    {
        using var directory = new TempDirectory();
        var path = directory.GetPath("upgrade.db");
        await using var db = SqliteTestDatabase.CreateContext(path);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261016010000_SpecialEpisodeNumbering");
        Guid series = Guid.NewGuid(), season = Guid.NewGuid(), episode = Guid.NewGuid(), album = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO MediaItems (Id,Name,ItemKind,Revision,DateCreated,IsLocked,IdentificationStatus,MetadataStatus,OrganizationStatus)
            VALUES ({series},'Series',106,1,0,0,0,0,0), ({season},'Season',105,1,0,0,0,0,0), ({album},'Album',13,1,0,0,0,0,0);
            INSERT INTO MediaItems (Id,Name,ItemKind,Revision,DateCreated,IsLocked,IdentificationStatus,MetadataStatus,OrganizationStatus,PrimaryCategory,PrimaryCategoryOrigin,ContentForm)
            VALUES ({episode},'Episode',104,1,0,0,0,0,0,'sports',0,'sports_event');
            INSERT INTO MediaMembership (ChildId,ParentId,SortOrder) VALUES ({season},{series},0), ({episode},{season},0);
            """);
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE MediaItems SET PrimaryCategory = 'learning', PrimaryCategoryOrigin = 0 WHERE Id = {album}"));
        await db.Database.MigrateAsync();
        var saved = await db.MediaItems.AsNoTracking().ToDictionaryAsync(i => i.Id);
        Assert.Equal(("sports", "sports_event"), (saved[series].PrimaryCategory, saved[series].ContentForm));
        Assert.Equal(("sports", "sports_event"), (saved[season].PrimaryCategory, saved[season].ContentForm));
        Assert.Equal(("music", "music_track"), (saved[album].PrimaryCategory, saved[album].ContentForm));
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE MediaItems SET PrimaryCategory = 'learning', PrimaryCategoryOrigin = 0 WHERE Id = {album}");
        Assert.True((await SqliteTestDatabase.VerifySchemaAsync(path)).IsValid);
        await migrator.MigrateAsync("20261016010000_SpecialEpisodeNumbering");
        Assert.Null(await db.MediaItems.AsNoTracking().Where(i => i.Id == album).Select(i => i.PrimaryCategory).SingleAsync());
    }
}
