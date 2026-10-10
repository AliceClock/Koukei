using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MediaCreditsServiceTests
{
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    public async Task Directory_cursor_preserves_sort_ties_unlinked_entities_and_query_scope(bool people, bool workSort, bool descending)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        var persons = Enumerable.Range(0, 7).Select(i => new Person { Name = "Shared " + i, SortName = i < 4 ? "Same" : null }).ToArray();
        var studios = Enumerable.Range(0, 7).Select(i => new Studio { Name = "Shared " + i, SortName = i < 4 ? "Same" : null }).ToArray();
        db.AddRange(persons);
        db.AddRange(studios);
        for (var i = 0; i < 6; i++)
            for (var j = 0; j < i % 3 + 1; j++)
            {
                var movie = new Movie { Name = $"Movie {i}/{j}" };
                movie.RelatedPeople.Add(new() { Person = persons[i], Role = RoleKind.Actor });
                movie.Studios.Add(new() { Studio = studios[i] });
                db.Add(movie);
            }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = new MediaCreditsService(db);
        CreditDirectoryQuery Query(string? cursor = null, int take = 2) => new()
        { Cursor = cursor, Take = take, IncludeUnlinked = true, SearchText = "SHARED", SortByWorkCount = workSort, Descending = descending };
        var expected = await service.SearchAsync(people, Query(take: 60));
        var first = await service.SearchAsync(people, Query());
        var ids = first.Items.Select(x => x.Id).ToList();
        var next = first.NextCursor;
        var pages = 1;
        while (next is not null)
        {
            Assert.True(++pages <= 4);
            var page = await service.SearchAsync(people, Query(next));
            Assert.Equal(ids.Count, page.Skip);
            Assert.Equal(7, page.TotalCount);
            ids.AddRange(page.Items.Select(x => x.Id));
            next = page.NextCursor;
        }
        Assert.Equal(expected.Items.Select(x => x.Id), ids);
        Assert.Equal(7, ids.Distinct().Count());
        Assert.Contains(expected.Items, x => x.WorkCount == 0);
        Assert.Empty(db.ChangeTracker.Entries());
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync(!people, Query(first.NextCursor)));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync(people, new()
        { Cursor = first.NextCursor, IncludeUnlinked = false, SearchText = "SHARED", SortByWorkCount = workSort, Descending = descending }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync(people, new()
        { Cursor = first.NextCursor, IncludeUnlinked = true, SearchText = "different", SortByWorkCount = workSort, Descending = descending }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync(people, new()
        { Cursor = first.NextCursor, IncludeUnlinked = true, SearchText = "SHARED", SortByWorkCount = !workSort, Descending = descending }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync(people, new()
        { Cursor = first.NextCursor, IncludeUnlinked = true, SearchText = "SHARED", SortByWorkCount = workSort, Descending = !descending }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync(people, new() { Cursor = "invalid" }));
    }

    [Fact]
    public async Task Directory_cursor_finishes_when_remaining_entities_are_deleted()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        db.AddRange(new Studio { Name = "A" }, new Studio { Name = "B" }, new Studio { Name = "C" });
        await db.SaveChangesAsync();
        var service = new MediaCreditsService(db);
        var first = await service.SearchAsync(false, new() { IncludeUnlinked = true, Take = 1 });
        await db.Studios.Where(x => x.Name != "A").ExecuteDeleteAsync();
        var last = await service.SearchAsync(false, new() { IncludeUnlinked = true, Take = 1, Cursor = first.NextCursor });
        Assert.Empty(last.Items);
        Assert.Equal(3, last.TotalCount);
        Assert.Null(last.NextCursor);
    }

    [Fact]
    public async Task Identity_artwork_uses_persisted_portrait_and_company_logo_paths()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        var person = new Person { Name = "Portrait" };
        var studio = new Studio { Name = "Logo" };
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        person.Images.Add(Infrastructure.MediaArtworkTestData.Person(Path.Combine(root, "portrait.png"), LinkedImageType.Primary));
        studio.Images.Add(Infrastructure.MediaArtworkTestData.Studio(Path.Combine(root, "primary.png"), LinkedImageType.Primary));
        studio.Images.Add(Infrastructure.MediaArtworkTestData.Studio(Path.Combine(root, "logo.png"), LinkedImageType.Logo));
        db.AddRange(person, studio);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = new MediaCreditsService(db);
        Assert.Equal(new ArtworkAssetStore(db).ResolvePath("Images/portrait.png"), (await service.GetAsync(true, person.Id))!.ImagePath);
        Assert.Equal(new ArtworkAssetStore(db).ResolvePath("Images/logo.png"), (await service.GetAsync(false, studio.Id))!.ImagePath);
        Assert.Empty((await service.SearchAsync(true, new())).Items);
        db.PersonArtwork.RemoveRange(await db.PersonArtwork.Where(image => image.PersonId == person.Id).ToListAsync());
        db.Remove(await db.People.SingleAsync(item => item.Id == person.Id));
        await db.SaveChangesAsync();
        Assert.Null(await service.GetAsync(true, person.Id));
    }

    [Fact]
    public async Task Directory_and_works_count_distinct_items_and_preserve_all_roles()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        var person = new Person { Name = "Shared artist" };
        var studio = new Studio { Name = "Studio" };
        var movie = new Movie { Name = "Older film", ProductionYear = 2000 };
        var audio = new Koukei.Data.Entities.Audio.Audio { Name = "New audio", ProductionYear = 2025 };
        movie.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Director, SortOrder = 0 });
        movie.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Actor, RoleName = "Lead", SortOrder = 1 });
        audio.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Artist });
        movie.Studios.Add(new() { Studio = studio, SortOrder = 0 });

        db.AddRange(person, studio, movie, audio, new Person { Name = "Orphan" }, new Studio { Name = "Unused" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = new MediaCreditsService(db);
        var people = await service.SearchAsync(true, new() { SearchText = " ARTIST " });
        var identity = Assert.Single(people.Items);
        Assert.Equal(2, identity.WorkCount);
        Assert.Equal(3, identity.Roles.Count);
        Assert.Null(identity.ImagePath);
        Assert.Equal(1, (await service.SearchAsync(true, new())).TotalCount);
        Assert.Equal(1, Assert.Single((await service.SearchAsync(false, new())).Items).WorkCount);
        var works = await service.GetWorksAsync(true, person.Id, new() { Take = 1 });
        Assert.Equal(2, works.TotalCount);
        Assert.Equal(audio.Id, Assert.Single(works.Items).Item.Id);
        var second = await service.GetWorksAsync(true, person.Id, new() { Cursor = works.NextCursor, Take = 1 });
        Assert.Equal(2, Assert.Single(second.Items).Credits.Count);
        Assert.Equal("Lead", second.Items[0].Credits[1].RoleName);
        Assert.Single((await service.GetWorksAsync(false, studio.Id, new())).Items);
        Assert.Equal(audio.Id, Assert.Single((await service.GetWorksAsync(true, person.Id, new() { Family = 0 })).Items).Item.Id);
        Assert.Equal(movie.Id, Assert.Single((await service.GetWorksAsync(true, person.Id, new() { Family = 1, SearchText = "FILM" })).Items).Item.Id);
        Assert.Empty((await service.GetWorksAsync(true, person.Id, new() { Family = 2 })).Items);
        db.Remove(await db.MediaItems.SingleAsync(item => item.Id == movie.Id));
        await db.SaveChangesAsync();
        Assert.Empty((await service.SearchAsync(false, new())).Items);
        Assert.Equal(1, (await service.GetAsync(true, person.Id))!.WorkCount);
        Assert.Null(await service.GetAsync(true, Guid.NewGuid()));
    }

    [Fact]
    public async Task Directory_paging_is_stable_and_work_sort_is_applied_before_paging()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        var a = new Person { Name = "A", SortName = "Same" };
        var b = new Person { Name = "B", SortName = "Same" };
        var movie = new Movie { Name = "Movie" };
        movie.RelatedPeople.Add(new() { Person = a, Role = RoleKind.Actor });
        movie.RelatedPeople.Add(new() { Person = b, Role = RoleKind.Actor });
        var other = new Movie { Name = "Other" };
        other.RelatedPeople.Add(new() { Person = b, Role = RoleKind.Actor });
        db.AddRange(movie, other);
        await db.SaveChangesAsync();
        var service = new MediaCreditsService(db);
        var first = await service.SearchAsync(true, new() { Take = 1 });
        var second = await service.SearchAsync(true, new() { Take = 1, Cursor = first.NextCursor });
        Assert.NotEqual(first.Items[0].Id, second.Items[0].Id);
        Assert.Equal(first.Items[0].Id, (await service.SearchAsync(true, new() { Take = 1 })).Items[0].Id);
        Assert.Equal(b.Id, (await service.SearchAsync(true, new() { SortByWorkCount = true, Descending = true, Take = 1 })).Items[0].Id);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SearchAsync(true, new(), cts.Token));
    }
}


