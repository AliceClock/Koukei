using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Core.Tests;

public sealed class CreditMetadataStoreTests
{
    [Fact]
    public async Task Person_and_company_images_use_shared_assets_and_explicit_clear_does_not_delete_bytes()
    {
        using var temp = new TempDirectory();
        await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("credit-assets.db"));
        await db.Database.MigrateAsync();
        var person = new Person { Name = "Person" }; var studio = new Studio { Name = "Studio" };
        var movie = new Movie { Name = "Film" };
        movie.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Actor });
        db.AddRange(movie, studio); await db.SaveChangesAsync();
        var assets = new ArtworkAssetStore(db);
        var imagePath = assets.ResolvePath("Images/portrait.png");
        Directory.CreateDirectory(Path.GetDirectoryName(imagePath)!);
        await File.WriteAllBytesAsync(imagePath, [137, 80, 78, 71, 13, 10, 26, 10]);
        var image = new CreditImageValue(imagePath, "image/png", 32, 32);
        var store = new CreditMetadataStore(db);
        await store.SaveAsync(true, person.Id, Write(0, "Biography", [0, 2]) with { Portrait = image });
        await store.SaveAsync(false, studio.Id, Write(0, null, [2]) with { Portrait = image });
        db.ChangeTracker.Clear();
        Assert.Single(await db.ArtworkAssets.ToListAsync());
        Assert.Single(await db.PersonArtwork.ToListAsync());
        Assert.Single(await db.StudioArtwork.ToListAsync());
        Assert.Empty(await db.MediaFiles.ToListAsync());
        Assert.Empty(await db.LinkedImages.ToListAsync());
        Assert.Equal(imagePath, (await store.ReadAsync(true, person.Id))!.PortraitPath);
        Assert.Equal(imagePath, (await store.ReadAsync(false, studio.Id))!.PortraitPath);
        Assert.Equal(imagePath, (await new MediaCreditsService(db).GetAsync(true, person.Id))!.ImagePath);
        var candidates = await new MediaCreditAssociationStore(db).SearchAsync("Person", null, 60, default);
        Assert.Equal(imagePath, Assert.Single(candidates.Items).ImagePath);
        var editor = await new MediaCreditAssociationStore(db).ReadAsync(movie.Id, default);
        Assert.Equal(imagePath, Assert.Single(editor.Credits).ImagePath);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(true, person.Id,
            Write(0, "Stale", [0, 2]) with { Portrait = image }));
        await Assert.ThrowsAsync<FileNotFoundException>(() => store.SaveAsync(true, person.Id,
            Write(1, "Partial", [0, 3]) with { Background = image with { Path = assets.ResolvePath("Images/missing.png") } }));
        Assert.Equal("Biography", (await store.ReadAsync(true, person.Id))!.Overview);
        await store.SaveAsync(true, person.Id, Write(1, null, [2]));
        db.ChangeTracker.Clear();
        Assert.Null((await store.ReadAsync(true, person.Id))!.PortraitPath);
        Assert.Empty(await db.PersonArtwork.ToListAsync());
        Assert.Equal(imagePath, (await store.ReadAsync(false, studio.Id))!.PortraitPath);
        Assert.Single(await db.ArtworkAssets.ToListAsync());
        Assert.True(File.Exists(imagePath));
    }

    [Fact]
    public async Task Migration_keeps_old_entities_empty_and_cascades_new_profiles_on_delete()
    {
        using var temp = new TempDirectory();
        await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("credit.db"));
        await db.Database.MigrateAsync();
        var person = new Person { Name = "Original", SortName = "Sort" };
        db.Add(person); await db.SaveChangesAsync();
        await db.Database.MigrateAsync();
        var store = new CreditMetadataStore(db);
        var old = await store.ReadAsync(true, person.Id);
        Assert.NotNull(old); Assert.Equal(0, old.Revision); Assert.Empty(old.Identities); Assert.Null(old.Overview);
        await store.SaveAsync(true, person.Id, Write(0, "Manual", [0, 1]));
        Assert.Equal("Original", person.Name); Assert.Equal("Sort", person.SortName);
        db.Remove(person); await db.SaveChangesAsync();
        Assert.Null(await store.ReadAsync(true, person.Id));
        Assert.Empty(await db.Set<CreditMetadataProfile>().ToListAsync());
        Assert.Empty(await db.Set<CreditExternalLink>().ToListAsync());
        Assert.Empty(await db.Set<CreditFieldState>().ToListAsync());
    }

    [Fact]
    public async Task Manual_fields_and_locks_are_protected_clear_is_explicit_and_stale_writes_fail()
    {
        using var temp = new TempDirectory();
        await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("credit.db"));
        await db.Database.MigrateAsync();
        var studio = new Studio { Name = "Company" }; db.Add(studio); await db.SaveChangesAsync();
        var store = new CreditMetadataStore(db);
        await store.SaveAsync(false, studio.Id, Write(0, "Manual", [0, 1]) with { Locks = new Dictionary<int, bool> { [0] = true } });
        var identity = new CreditProviderIdentity("tmdb", "company", "42", "https://www.themoviedb.org/company/42");
        await store.SaveAsync(false, studio.Id, Write(1, "Remote", [0, 1]) with { Identity = identity });
        var current = (await store.ReadAsync(false, studio.Id))!;
        Assert.Equal("Manual", current.Overview); Assert.Single(current.Identities); Assert.Equal(2, current.Revision);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(false, studio.Id, Write(1, "Stale", [0])));
        await store.SaveAsync(false, studio.Id, Write(2, null, []));
        Assert.Equal("Manual", (await store.ReadAsync(false, studio.Id))!.Overview);
        await store.SaveAsync(false, studio.Id, Write(3, null, [0]));
        Assert.Null((await store.ReadAsync(false, studio.Id))!.Overview);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(false, studio.Id,
            Write(4, "Wrong", [0]) with { Identity = identity with { ExternalId = "99" }, OverwriteProtected = true }));
        Assert.Null((await store.ReadAsync(false, studio.Id))!.Overview);
        Assert.Equal(4, (await store.ReadAsync(false, studio.Id))!.Revision);
    }

    [Fact]
    public async Task Sections_count_direct_distinct_relations_and_page_stably()
    {
        using var temp = new TempDirectory();
        await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("credit.db"));
        await db.Database.MigrateAsync();
        var person = new Person { Name = "Performer" }; var studio = new Studio { Name = "Label" };
        var album = new MusicAlbum { Name = "Collection" };
        album.RelatedPeople.Add(new() { Person = person, Role = RoleKind.AlbumArtist });
        var child = new Music { Name = "Unlinked child", Membership =Koukei.Data.Entities.MediaMembership.Create(album.Id) };
        var films = Enumerable.Range(0, 65).Select(i => new Movie { Name = $"Film {i:000}", ProductionYear = i < 5 ? 2020 : 2025 }).ToArray();
        foreach (var film in films)
        {
            film.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Actor });
            film.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Director, SortOrder = 1 });
            film.Studios.Add(new() { Studio = studio });
        }
        db.AddRange(album, child); db.AddRange(films); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaCreditsService(db);
        var counts = await service.GetSectionsAsync(true, person.Id, new());
        Assert.Equal(2, counts.Count); Assert.Equal(1, counts[0]); Assert.Equal(65, counts[4]); Assert.False(counts.ContainsKey(1));
        Assert.Equal(65, (await service.GetSectionsAsync(false, studio.Id, new()))[4]);
        var first = await service.GetWorksAsync(true, person.Id, new() { Section = 4, Take = 60 });
        var next = await service.GetWorksAsync(true, person.Id, new() { Section = 4, Cursor = first.NextCursor, Take = 60 });
        Assert.Equal(60, first.Items.Count); Assert.Equal(5, next.Items.Count);
        Assert.Equal(65, first.Items.Concat(next.Items).Select(x => x.Item.Id).Distinct().Count());
        Assert.All(first.Items, item => Assert.Equal(2025, item.Item.ProductionYear));
        Assert.All(first.Items, item => Assert.Equal(2, item.Credits.Count));
        var filtered = await service.GetSectionsAsync(true, person.Id, new() { SearchText = "Film 064" });
        Assert.Equal(1, filtered[4]); Assert.Single(filtered);
    }

    private static CreditProfileWrite Write(long revision, string? overview, int[] fields) => new(revision, fields.ToHashSet(), overview,
        [new("Site", "https://example.com/")], null, null, new Dictionary<int, bool>());
}
