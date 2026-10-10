using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Core.Tests;

public sealed class UnifiedPeopleCreditsTests
{
    [Fact]
    public async Task Raw_artist_never_becomes_a_formal_credit_without_a_person_relation()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("raw-credit.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var book = new AudioBook { Name = "Book" }
            .WithMediaFile(temp.GetPath("book.m4b"));
        book.Versions.SelectMany(version => version.Parts).Select(part => part.File).Single().MetadataSnapshot = new MediaFileMetadataSnapshot
        { PayloadJson = "{\"koukeiProbe\":{\"Artist\":\"A & B / feat. C\"}}" };
        db.Add(book); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Null((await new MetadataStore(db).GetItemSnapshotAsync(book.Id))!.Artist);
        Assert.Null(Assert.Single(await new MediaFileService(db).GetPlaybackItemsByPathsAsync([temp.GetPath("book.m4b")])).Artist);
        Assert.Empty(await db.ItemPeople.ToListAsync());
        Assert.Null(MediaCreditProjection.Artist(await db.AudioBooks.SingleAsync()));
    }

    [Fact]
    public async Task File_promotion_respects_legacy_artist_lock_and_playback_uses_managed_credits()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("file-credits.db");
        await SqliteTestDatabase.EnsureReadyAsync(path); await using var db = SqliteTestDatabase.CreateContext(path);
        var book = new AudioBook { Name = "Book" };
        var file = new MediaFile { Path = temp.GetPath("book.m4b"), };
        db.Add(file);
        book.Versions.Add(MediaVersion.ForFile(file.Id));
        book.MetadataFieldLocks.Add(new() { Field = MetadataField.Artist });
        db.Add(book); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var files = new MediaFileService(db);
        await files.PromoteMetadataAsync(file.Id, new() { MediaItemId = book.Id, ExpectedRevision = book.Revision,
            Artist = "Overwritten", FillMissingOnly = false, SourceKind = MetadataSourceKind.EmbeddedTag });
        db.ChangeTracker.Clear();
        Assert.Null(MediaCreditProjection.Artist(await db.AudioBooks.SingleAsync()));
        var associations = new MediaCreditAssociationStore(db);
        var authorId = Guid.NewGuid();
        await associations.SaveAsync(book.Id, (await associations.ReadAsync(book.Id, default)).Revision,
            [new(authorId, "Identity", RoleKind.Author, null, "Pen name")], default);
        db.ChangeTracker.Clear();
        Assert.Equal("Pen name", Assert.Single(await files.GetPlaybackItemsByPathsAsync([file.Path])).Artist);
        await associations.SaveAsync(book.Id, (await associations.ReadAsync(book.Id, default)).Revision, [], default);
        db.ChangeTracker.Clear();
        Assert.Null(Assert.Single(await files.GetPlaybackItemsByPathsAsync([file.Path])).Artist);
    }

    [Fact]
    public async Task Repeated_migration_preserves_origin_records_and_model_without_creating_people()
    {
        using var temp = new TempDirectory();
        await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("upgrade.db"));
        await db.Database.MigrateAsync();
        var legacy = new AudioBook { Name = "Legacy book" }; var managed = new Movie { Name = "Cleared film" };
        db.Add(legacy);
        db.Add(managed); await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO MediaMetadataFieldLocks (Id, ItemId, Field, DateLocked) VALUES ({Guid.NewGuid()}, {managed.Id}, {(int)MetadataField.People}, 0)");
        await db.Database.MigrateAsync();
        Assert.NotNull(await db.MediaItems.FindAsync(legacy.Id));
        Assert.NotNull(await db.MediaItems.FindAsync(managed.Id));
        Assert.Null(MediaCreditProjection.Artist(await db.AudioBooks.SingleAsync()));
        Assert.Empty(await db.People.ToListAsync());
        var origin = (await db.DatabaseIdentities.SingleAsync()).OriginId;
        Assert.NotEqual(Guid.Empty, origin);
        await db.Database.MigrateAsync();
        Assert.Equal(origin, (await db.DatabaseIdentities.SingleAsync()).OriginId);
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task Per_work_names_multiple_roles_and_namesakes_preserve_identity_and_credit_order()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("credits.db");
        await SqliteTestDatabase.EnsureReadyAsync(path); await using var db = SqliteTestDatabase.CreateContext(path);
        var person = new Person { Name = "Identity" }; var namesake = new Person { Name = "Identity" };
        var book = new AudioBook { Name = "Book" }; var movie = new Movie { Name = "Film" };
        db.AddRange(person, namesake, book, movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var bus = new MediaCreditAssociationStore(db);
        await bus.SaveAsync(book.Id, (await bus.ReadAsync(book.Id, default)).Revision, [new(person.Id, null, RoleKind.Author, null, "Pen name"),
            new(namesake.Id, null, RoleKind.Author, null, "Pen name"), new(person.Id, null, RoleKind.Narrator, null, "Voice name")], default);
        await bus.SaveAsync(movie.Id, (await bus.ReadAsync(movie.Id, default)).Revision, [new(person.Id, null, RoleKind.Actor, "Lead", "Screen name")], default);
        var snapshot = (await new MetadataStore(db).GetItemSnapshotAsync(book.Id))!;
        Assert.Equal("Pen name; Pen name", snapshot.Artist);
        Assert.Equal(new[] { "Pen name", "Voice name", "Pen name" }, snapshot.People.Select(x => x.CreditedAs));
        Assert.All(await db.People.ToListAsync(), x => Assert.Equal("Identity", x.Name));
        Assert.Equal("Screen name", Assert.Single((await bus.ReadAsync(movie.Id, default)).Credits).CreditedAs);
        Assert.Equal(2, await db.MediaMetadataFieldLocks.CountAsync(x => x.ItemId == book.Id));
        Assert.Equal(1, await db.MediaMetadataFieldLocks.CountAsync(x => x.ItemId == movie.Id));
        var version = (await bus.ReadAsync(book.Id, default)).Revision;
        await Assert.ThrowsAsync<CreditAssociationException>(() => bus.SaveAsync(book.Id, version,
            [new(person.Id, null, RoleKind.Author, null, "One"), new(person.Id, null, RoleKind.Author, null, "Two")], default));
        Assert.Equal(3, (await bus.ReadAsync(book.Id, default)).Credits.Count);
    }

    [Fact]
    public async Task Explicit_clear_survives_reload_and_scalar_artist_cannot_restore_managed_credits()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("clear.db");
        await SqliteTestDatabase.EnsureReadyAsync(path); await using var db = SqliteTestDatabase.CreateContext(path);
        var book = new AudioBook { Name = "Book" };
        var album = new MusicAlbum { Name = "Album" }; var track = new Music { Name = "Track" ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(album)};
        db.AddRange(book, track); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var store = new MetadataStore(db); var associations = new MediaCreditAssociationStore(db);
        Assert.Null((await store.GetItemSnapshotAsync(book.Id))!.Artist);
        await associations.SaveAsync(book.Id, (await associations.ReadAsync(book.Id, default)).Revision, [], default);
        await associations.SaveAsync(album.Id, (await associations.ReadAsync(album.Id, default)).Revision, [], default);
        db.ChangeTracker.Clear();
        Assert.Null((await store.GetItemSnapshotAsync(book.Id))!.Artist);
        Assert.Null(MediaCreditProjection.Artist(await db.AudioBooks.SingleAsync()));
        Assert.Empty((await new MediaCollectionService(db).GetAsync(album.Id))!.Artists);
        await Assert.ThrowsAsync<MetadataPersonIdentityException>(async () => await store.ApplyItemMetadataAsync(new()
        { ItemId = book.Id, ExpectedRevision = (await store.GetItemSnapshotAsync(book.Id))!.Revision, OverwriteLockedFields = true, Artist = MetadataValue<string?>.From("Replacement") }));
        Assert.Null((await store.GetItemSnapshotAsync(book.Id))!.Artist);
    }

    [Fact]
    public async Task Database_scoped_local_ids_are_reused_only_in_the_original_database()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("identity.db");
        await SqliteTestDatabase.EnsureReadyAsync(path); await using var db = SqliteTestDatabase.CreateContext(path);
        var person = new Person { Name = "Local identity" }; var movie = new Movie { Name = "Film" };
        db.AddRange(person, movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var origin = (await db.DatabaseIdentities.SingleAsync()).OriginId;
        var resolver = new MetadataPersonResolver(db);
        var same = await resolver.ResolveAsync(movie.Id, [new("Original name", RoleKind.Actor, PersonId: person.Id,
            CreditedAs: "Stage name", LocalDatabaseId: origin)], default);
        Assert.Equal(person.Id, Assert.Single(same.Credits).Person.Id);
        var foreign = await resolver.ResolveAsync(movie.Id, [new("Foreign identity", RoleKind.Actor, PersonId: person.Id,
            LocalDatabaseId: Guid.NewGuid())], default);
        Assert.NotEqual(person.Id, Assert.Single(foreign.Credits).Person.Id);
        await Assert.ThrowsAsync<MetadataPersonIdentityException>(() => resolver.ResolveAsync(movie.Id,
            [new("Deleted", RoleKind.Actor, PersonId: Guid.NewGuid(), LocalDatabaseId: origin)], default));
        var remote = Guid.NewGuid(); var firstId = Guid.NewGuid(); var secondId = Guid.NewGuid();
        var namesakes = await resolver.ResolveAsync(movie.Id, [
            new("Foreign namesake", RoleKind.Author, PersonId: firstId, LocalDatabaseId: remote),
            new("Foreign namesake", RoleKind.Narrator, PersonId: firstId, LocalDatabaseId: remote),
            new("Foreign namesake", RoleKind.Author, PersonId: secondId, LocalDatabaseId: remote)], default);
        Assert.Equal(2, namesakes.NewPeople.Count);
        Assert.Equal(namesakes.Credits[0].Person.Id, namesakes.Credits[1].Person.Id);
        Assert.NotEqual(namesakes.Credits[0].Person.Id, namesakes.Credits[2].Person.Id);
        Assert.Single(await db.People.ToListAsync()); // Resolution is a draft, not a write.
    }
}

