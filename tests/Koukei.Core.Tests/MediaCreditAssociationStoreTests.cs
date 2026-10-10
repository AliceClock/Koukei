using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MediaCreditAssociationStoreTests
{
    [Fact]
    public async Task Candidate_works_rank_after_deduplication_and_keep_same_named_distinct_works()
    {
        await using var fixture = await Fixture.Create();
        var person = new Person { Name = "Candidate" };
        var works = new[]
        {
            new Movie { Name = "Newest", ProductionYear = 2025 },
            new Movie { Name = "Same", ProductionYear = 2024 },
            new Movie { Name = "Same", ProductionYear = 2024 },
            new Movie { Name = "Old", ProductionYear = 2000 },
            new Movie { Name = "Unknown year" }
        };
        foreach (var work in works)
        {
            work.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Actor });
            work.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Director });
        }
        fixture.Db.AddRange(works);
        await fixture.Db.SaveChangesAsync();
        var candidate = Assert.Single((await new MediaCreditAssociationStore(fixture.Db).SearchAsync("Candidate", null, 60, default)).Items);
        Assert.Equal(5, candidate.WorkCount);
        Assert.Equal(new[] { "Newest", "Same", "Same" }, candidate.Works);
    }

    [Fact]
    public async Task New_namesakes_multiple_roles_and_order_save_atomically_without_parent_inheritance()
    {
        await using var fixture = await Fixture.Create(); var db = fixture.Db; var store = new MediaCreditAssociationStore(db);
        var existing = new Person { Name = "Same name" }; var movie = new Movie { Name = "Work" };
        var album = new MusicAlbum { Name = "Parent" }; var track = new Music { Name = "Child",Membership = Koukei.Data.Entities.MediaMembership.ForParent(album)};
        db.AddRange(existing, movie, track); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var newId = Guid.NewGuid(); var before = await store.ReadAsync(movie.Id, default);
        await store.SaveAsync(movie.Id, before.Revision,
            [new(newId, "Same name", RoleKind.Actor, "First"), new(newId, "Same name", RoleKind.Actor, "Second"),
             new(newId, "Same name", RoleKind.Director, null), new(existing.Id, null, RoleKind.Writer, null)], default);
        var after = await store.ReadAsync(movie.Id, default);
        Assert.Equal(2, await db.People.CountAsync(x => x.Name == "Same name"));
        Assert.Equal(new[] { "First", "Second", null, null }, after.Credits.Select(x => x.RoleName));
        Assert.Equal(new[] { 0, 1, 2, 0 }, after.Credits.Select(x => x.SortOrder));
        Assert.NotEqual(before.Revision, after.Revision);
        Assert.Equal(1, (await new MediaCreditsService(db).GetAsync(true, newId))!.WorkCount);
        Assert.Contains(await db.MediaMetadataFieldLocks.ToListAsync(), x => x.ItemId == movie.Id && x.Field == MetadataField.People);
        await store.SaveAsync(album.Id, album.Revision, [new(newId, null, RoleKind.AlbumArtist, null)], default);
        Assert.Empty((await store.ReadAsync(track.Id, default)).Credits);
        Assert.Equal(2, await db.MediaMetadataFieldLocks.CountAsync(x => x.ItemId == album.Id));
        await store.SaveAsync(movie.Id, after.Revision, [new(existing.Id, null, RoleKind.Writer, null), new(newId, null, RoleKind.Actor, "First")], default);
        Assert.Equal(existing.Id, (await store.ReadAsync(movie.Id, default)).Credits[0].PersonId);
    }

    [Fact]
    public async Task Invalid_draft_stale_version_deleted_person_and_cancelled_requests_keep_existing_data()
    {
        await using var fixture = await Fixture.Create(); var db = fixture.Db; var store = new MediaCreditAssociationStore(db);
        var person = new Person { Name = "Existing" }; var movie = new Movie { Name = "Work" };
        movie.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Actor }); db.Add(movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var before = await store.ReadAsync(movie.Id, default); var draft = Guid.NewGuid();
        await Assert.ThrowsAsync<CreditAssociationException>(() => store.SaveAsync(movie.Id, before.Revision,
            [new(draft, "Unsaved", RoleKind.Author, null), new(Guid.NewGuid(), null, RoleKind.Actor, null)], default));
        Assert.False(await db.People.AnyAsync(x => x.Id == draft)); Assert.Single((await store.ReadAsync(movie.Id, default)).Credits);
        Assert.Equal(before.Revision, (await store.ReadAsync(movie.Id, default)).Revision);
        await Assert.ThrowsAsync<CreditAssociationException>(() => store.SaveAsync(movie.Id, before.Revision,
            [new(draft, "Duplicate", RoleKind.Actor, "Lead"), new(draft, "Duplicate", RoleKind.Actor, " lead ")], default));
        await store.SaveAsync(movie.Id, before.Revision, [], default);
        Assert.Equal("Conflict", (await Assert.ThrowsAsync<CreditAssociationException>(() => store.SaveAsync(movie.Id, before.Revision,
            [new(draft, "Stale", RoleKind.Actor, null)], default))).Code);
        Assert.True(await db.People.AnyAsync(x => x.Id == person.Id));
        var orphan = Assert.Single((await store.SearchAsync("Existing", null, 60, default)).Items); Assert.Equal(0, orphan.WorkCount);
        using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SearchAsync(null, null, 60, cts.Token));
        var current = await store.ReadAsync(movie.Id, default);
        await store.SaveAsync(movie.Id, current.Revision, [new(person.Id, null, RoleKind.Author, null)], default);
        Assert.Single((await store.ReadAsync(movie.Id, default)).Credits);
    }

    [Fact]
    public async Task Candidate_search_includes_orphans_namesakes_counts_and_stable_paging()
    {
        await using var fixture = await Fixture.Create(); var db = fixture.Db; var store = new MediaCreditAssociationStore(db);
        var people = Enumerable.Range(0, 65).Select(_ => new Person { Name = "Name", SortName = "Equal" }).ToArray();
        var movie = new Movie { Name = "Known work", ProductionYear = 2025 };
        movie.RelatedPeople.Add(new() { Person = people[0], Role = RoleKind.Actor }); movie.RelatedPeople.Add(new() { Person = people[0], Role = RoleKind.Director });
        var profile = new CreditMetadataProfile { PersonId = people[0].Id };
        profile.Identities.Add(new() { ProfileId = profile.Id, ProviderKey = "tmdb", ResourceType = "person", ExternalId = "100" });
        db.AddRange(people); db.AddRange(movie, profile); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var first = await store.SearchAsync(" NAME ", null, 60, default); var second = await store.SearchAsync("name", first.NextCursor, 60, default);
        Assert.Equal(65, first.TotalCount); Assert.Equal(60, first.Items.Count); Assert.Equal(5, second.Items.Count);
        Assert.Equal(65, first.Items.Concat(second.Items).Select(x => x.Id).Distinct().Count());
        Assert.Equal(first.Items.Select(x => x.Id), (await store.SearchAsync("name", null, 60, default)).Items.Select(x => x.Id));
        var known = Assert.Single(first.Items.Concat(second.Items), x => x.Id == people[0].Id);
        Assert.Equal(1, known.WorkCount); Assert.Equal("Known work", Assert.Single(known.Works)); Assert.Equal("tmdb: 100", Assert.Single(known.Identities));
        Assert.All(first.Items, x => Assert.Null(x.ImagePath)); Assert.Empty((await store.SearchAsync("missing", null, 60, default)).Items);
        Assert.NotNull(first.NextCursor); Assert.Null(second.NextCursor);
        await Assert.ThrowsAsync<ArgumentException>(() => store.SearchAsync("other", first.NextCursor, 60, default));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SearchAsync("name", "invalid", 60, default));
        var anchorId = first.Items[^1].Id;
        db.Remove(await db.People.SingleAsync(person => person.Id == anchorId));
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var afterDeletion = await store.SearchAsync("name", first.NextCursor, 2, default);
        Assert.Equal(second.Items.Take(2).Select(person => person.Id), afterDeletion.Items.Select(person => person.Id));
        Assert.Equal(65, afterDeletion.TotalCount); // Count belongs to the original query snapshot.
        var last = await store.SearchAsync("name", afterDeletion.NextCursor, 60, default);
        Assert.Equal(second.Items.Skip(2).Select(person => person.Id), last.Items.Select(person => person.Id));
        Assert.Null(last.NextCursor);
    }

    [Fact]
    public async Task Provider_identity_is_persisted_and_reused_without_merging_an_unbound_namesake()
    {
        await using var fixture = await Fixture.Create(); var db = fixture.Db; var store = new MetadataStore(db);
        var old = new Person { Name = "Actor" }; var movie = new Movie { Name = "One" }; var other = new Movie { Name = "Two" };
        db.AddRange(old, movie, other); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        MetadataPersonValue[] credits = [new("Actor", RoleKind.Actor, ProviderIds: new Dictionary<string,string> { ["tmdb"] = "42" }),
            new("Actor", RoleKind.Director, 1, ProviderIds: new Dictionary<string,string> { ["tmdb"] = "42" })];
        Assert.True(await store.CanResolvePeopleAsync(movie.Id, credits, default)); Assert.Equal(1, await db.People.CountAsync());
        await store.ApplyItemMetadataAsync(new() { ItemId = movie.Id, ExpectedRevision = (await store.GetItemSnapshotAsync(movie.Id))!.Revision, People = MetadataValue<IReadOnlyList<MetadataPersonValue>>.From(credits) });
        db.ChangeTracker.Clear();
        await store.ApplyItemMetadataAsync(new() { ItemId = other.Id, ExpectedRevision = (await store.GetItemSnapshotAsync(other.Id))!.Revision, People = MetadataValue<IReadOnlyList<MetadataPersonValue>>.From(credits) });
        var first = (await store.GetItemSnapshotAsync(movie.Id))!; var second = (await store.GetItemSnapshotAsync(other.Id))!;
        Assert.Equal(2, await db.People.CountAsync()); Assert.Equal(2, first.People.Count);
        Assert.NotEqual(old.Id, first.People[0].PersonId); Assert.Equal(first.People[0].PersonId, second.People[0].PersonId);
        Assert.Equal("42", first.People[0].ProviderIds!["tmdb"]);
    }

    [Fact]
    public async Task Ambiguous_identity_keeps_the_entire_credit_set_and_other_fields_unmodified()
    {
        await using var fixture = await Fixture.Create(); var db = fixture.Db; var store = new MetadataStore(db);
        var one = new Person { Name = "Same" }; var two = new Person { Name = "Same" }; var movie = new Movie { Name = "Original" };
        movie.RelatedPeople.Add(new() { Person = one, Role = RoleKind.Actor }); db.AddRange(movie, two); await db.SaveChangesAsync();
        foreach (var person in new[] { one, two })
        {
            var profile = new CreditMetadataProfile { PersonId = person.Id };
            profile.Identities.Add(new() { ProfileId = profile.Id, ProviderKey = person == one ? "tmdb" : "musicbrainz", ResourceType = person == one ? "person" : "artist", ExternalId = "9" }); db.Add(profile);
        }
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        MetadataPersonValue[] incoming = [new("New", RoleKind.Writer), new("Same", RoleKind.Actor, ProviderIds: new Dictionary<string,string> { ["tmdb"] = "9", ["musicbrainz"] = "9" })];
        Assert.False(await store.CanResolvePeopleAsync(movie.Id, incoming, default));
        await Assert.ThrowsAsync<MetadataPersonIdentityException>(async () => await store.ApplyItemMetadataAsync(new()
            { ItemId = movie.Id, ExpectedRevision = (await store.GetItemSnapshotAsync(movie.Id))!.Revision, Name = MetadataValue<string?>.From("Changed"), People = MetadataValue<IReadOnlyList<MetadataPersonValue>>.From(incoming) }));
        db.ChangeTracker.Clear();
        Assert.Equal("Original", (await store.GetItemSnapshotAsync(movie.Id))!.Name); Assert.Equal(2, await db.People.CountAsync());
        Assert.Single(await db.ItemPeople.ToListAsync());
        Assert.True(await store.CanResolvePeopleAsync(movie.Id, [new("Same", RoleKind.Director)], default));
        var other = new Movie { Name = "Other" }; db.Add(other); await db.SaveChangesAsync();
        Assert.False(await store.CanResolvePeopleAsync(other.Id, [new("Same", RoleKind.Author)], default));
    }

    [Fact]
    public async Task Manual_album_artist_locks_both_write_paths_and_explicit_override_can_refresh()
    {
        await using var fixture = await Fixture.Create(); var db = fixture.Db;
        var album = new MusicAlbum { Name = "Album" }; db.Add(album); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var associations = new MediaCreditAssociationStore(db); var personId = Guid.NewGuid();
        await associations.SaveAsync(album.Id, album.Revision, [new(personId, "Manual", RoleKind.AlbumArtist, null)], default);
        db.ChangeTracker.Clear(); var store = new MetadataStore(db);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.ApplyItemMetadataAsync(new() { ItemId = album.Id, ExpectedRevision = (await store.GetItemSnapshotAsync(album.Id))!.Revision, Artist = MetadataValue<string?>.From("Remote") }));
        db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.ApplyItemMetadataAsync(new() { ItemId = album.Id, ExpectedRevision = (await store.GetItemSnapshotAsync(album.Id))!.Revision, People = MetadataValue<IReadOnlyList<MetadataPersonValue>>.From([]) }));
        db.ChangeTracker.Clear();
        Assert.Equal("Manual", (await store.GetItemSnapshotAsync(album.Id))!.Artist);
        await store.ApplyItemMetadataAsync(new() { ItemId = album.Id, ExpectedRevision = (await store.GetItemSnapshotAsync(album.Id))!.Revision, People = MetadataValue<IReadOnlyList<MetadataPersonValue>>.From([new("Remote", RoleKind.AlbumArtist)]), OverwriteLockedFields = true });
        Assert.Equal("Remote", (await store.GetItemSnapshotAsync(album.Id))!.Artist);
        Assert.True(await db.People.AnyAsync(x => x.Id == personId));
    }

    private sealed class Fixture(SqliteConnection connection, KoukeiDbContext db) : IAsyncDisposable
    {
        public KoukeiDbContext Db { get; } = db;
        public static async Task<Fixture> Create()
        {
            var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
            var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection).Options);
            await db.Database.MigrateAsync(); return new(connection, db);
        }
        public async ValueTask DisposeAsync() { await Db.DisposeAsync(); await connection.DisposeAsync(); }
    }
}


