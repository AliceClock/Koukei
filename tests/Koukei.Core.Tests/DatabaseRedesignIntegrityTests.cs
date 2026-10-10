using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Core.Tests;

public sealed class DatabaseRedesignIntegrityTests
{
    [Fact]
    public async Task Single_library_schema_is_rejected_without_creating_empty_inclusions_or_changing_ownership()
    {
        using var directory = new TempDirectory();
        var path = directory.GetPath("single-library.db");
        await using var db = SqliteTestDatabase.CreateContext(path);
        await LegacyDatabaseFixture.CreateAsync(db, "20260927125515_VersionPartAssociation", "CREATE TABLE MediaItems (Id TEXT PRIMARY KEY, Name TEXT, ItemKind INTEGER, Revision INTEGER, IdentificationStatus INTEGER, MetadataStatus INTEGER, OrganizationStatus INTEGER, DateCreated INTEGER, IsLocked INTEGER, MediaLibraryId TEXT);");
        var library = new MediaLibrary { Name = "Original library" };

        var movie = new Movie { Name = "Original movie" };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO MediaItems (Id, Name, ItemKind, Revision, IdentificationStatus,
                MetadataStatus, OrganizationStatus, DateCreated, IsLocked, MediaLibraryId)
            VALUES ({movie.Id}, {movie.Name}, {(int)movie.Kind}, 1, 0, 0, 0, 0, 0, {library.Id})
            """);
        var history = await db.Database.GetAppliedMigrationsAsync();
        await Assert.ThrowsAsync<DatabaseRebuildRequiredException>(() => SqliteTestDatabase.EnsureReadyAsync(path));
        Assert.Equal(history, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(library.Id, await db.Database.SqlQuery<Guid>($"SELECT MediaLibraryId AS Value FROM MediaItems WHERE Id = {movie.Id}").SingleAsync());
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE name = 'LibraryMembership'").SingleAsync());
    }

    [Fact]
    public async Task Editing_and_swapping_roles_preserves_credit_identity_and_group_order()
    {
        using var directory = new TempDirectory(); var path = directory.GetPath("edit-credits.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Film" };
        var first = new Person { Name = "Same" }; var second = new Person { Name = "Same" };
        db.AddRange(movie, first, second); await db.SaveChangesAsync();
        var store = new MediaCreditAssociationStore(db);
        await store.SaveAsync(movie.Id, movie.Revision,
            [new(first.Id, null, RoleKind.Actor, "A"), new(first.Id, null, RoleKind.Actor, "B"), new(second.Id, null, RoleKind.Director, null)], default);
        var before = await store.ReadAsync(movie.Id, default);
        var a = before.Credits[0].CreditId; var b = before.Credits[1].CreditId; var c = before.Credits[2].CreditId;
        await store.SaveAsync(movie.Id, before.Revision,
            [new(second.Id, null, RoleKind.Writer, null, CreditId: c), new(first.Id, null, RoleKind.Actor, "B", CreditId: a), new(first.Id, null, RoleKind.Actor, "A", CreditId: b)], default);
        var after = await store.ReadAsync(movie.Id, default);
        Assert.Equal(new[] { c, a, b }, after.Credits.Select(x => x.CreditId));
        Assert.Equal(new[] { 0, 1, 1 }, after.Credits.Select(x => x.GroupOrder));
        Assert.Equal(new[] { 0, 0, 1 }, after.Credits.Select(x => x.SortOrder));
        Assert.Equal(before.Revision + 1, after.Revision);
        await Assert.ThrowsAsync<Koukei.Data.Dtos.CreditAssociationException>(() => store.SaveAsync(movie.Id, after.Revision,
            [new(first.Id, null, RoleKind.Writer, null, CreditId: c)], default));
        Assert.Equal(after.Revision, (await store.ReadAsync(movie.Id, default)).Revision);
    }

    [Fact]
    public async Task An_existing_database_without_migration_history_requires_explicit_rebuild()
    {
        using var directory = new TempDirectory(); var path = directory.GetPath("unrecognized.db");
        await using var db = SqliteTestDatabase.CreateContext(path);
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE OriginalData (Value TEXT); INSERT INTO OriginalData VALUES ('Keep')");
        await Assert.ThrowsAsync<DatabaseRebuildRequiredException>(() => SqliteTestDatabase.EnsureReadyAsync(path));
        Assert.Equal("Keep", await db.Database.SqlQueryRaw<string>("SELECT Value FROM OriginalData").SingleAsync());
    }

    [Fact]
    public async Task Unique_file_identity_schema_requires_explicit_rebuild()
    {
        using var directory = new TempDirectory();
        var path = directory.GetPath("unique-file-identity.db");
        await using var db = SqliteTestDatabase.CreateContext(path);
        await LegacyDatabaseFixture.CreateAsync(db, "20260927105139_RestoreQueriesAfterCreditCleanup", "CREATE TABLE MediaFiles (Id TEXT PRIMARY KEY, FileIdentity TEXT UNIQUE);");
        var history = await db.Database.GetAppliedMigrationsAsync();
        await Assert.ThrowsAsync<DatabaseRebuildRequiredException>(() => SqliteTestDatabase.EnsureReadyAsync(path));
        Assert.Equal(history, await db.Database.GetAppliedMigrationsAsync());
    }

    [Theory]
    [InlineData("20260927033356_MediaContainmentGraph", "SeriesId")]
    [InlineData("20260927035541_RestoreContainmentSearch", "SeriesId")]
    [InlineData("20260927041029_RestoreEpisodeSearch", "TopParentId")]
    [InlineData("20260927042428_RecursiveMediaRoots", "ParentId")]
    [InlineData("20260927044439_RestoreMembershipQueries", "LinkedBookId")]
    public async Task A_database_with_obsolete_parent_keys_is_not_destructively_upgraded_at_startup(string previousSchema, string column)
    {
        using var directory = new TempDirectory();
        var path = directory.GetPath("typed-parents.db");
        await using var db = SqliteTestDatabase.CreateContext(path);
        if (column is not ("SeriesId" or "TopParentId" or "ParentId" or "LinkedBookId")) throw new ArgumentException(nameof(column));
        await LegacyDatabaseFixture.CreateAsync(db, previousSchema, $"CREATE TABLE MediaItems (Id TEXT PRIMARY KEY, Name TEXT, ItemKind INTEGER, Revision INTEGER, IdentificationStatus INTEGER, MetadataStatus INTEGER, OrganizationStatus INTEGER, DateCreated INTEGER, IsLocked INTEGER, PeopleResolutionState INTEGER, {column} TEXT);");
        var parent = new TvSeries { Name = "Original collection" };
        var movie = new TvEpisode { Name = "Original episode" };
        // Seed the historical schema explicitly; the current EF model no longer
        // contains its required legacy people-state column.
        foreach (var item in new MediaItem[] { parent, movie })
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO MediaItems (Id, IdentificationStatus, MetadataStatus, OrganizationStatus,
                    Name, DateCreated, IsLocked, ItemKind, Revision, PeopleResolutionState)
                VALUES ({item.Id}, 0, 0, 0, {item.Name}, 0, 0, {(int)item.Kind}, 1, 0)
                """);
        await db.Database.ExecuteSqlRawAsync($"UPDATE MediaItems SET {column} = {{0}} WHERE Id = {{1}}", parent.Id, movie.Id);
        var history = await db.Database.GetAppliedMigrationsAsync();
        await Assert.ThrowsAsync<DatabaseRebuildRequiredException>(() => SqliteTestDatabase.EnsureReadyAsync(path));
        Assert.Equal(history, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(parent.Id, await db.Database.SqlQueryRaw<Guid>($"SELECT {column} AS Value FROM MediaItems WHERE Id = {{0}}", movie.Id).SingleAsync());
        Assert.Equal(2, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM MediaItems").SingleAsync());
    }

    [Fact]
    public async Task Schema_check_rejects_an_index_with_the_right_name_and_wrong_columns()
    {
        using var directory = new TempDirectory(); var path = directory.GetPath("schema.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        await db.Database.ExecuteSqlRawAsync("DROP INDEX IX_ItemPeople_PersonId_ItemId; CREATE INDEX IX_ItemPeople_PersonId_ItemId ON ItemPeople(ItemId, PersonId)");
        var result = await SqliteTestDatabase.VerifySchemaAsync(path);
        Assert.False(result.IsValid);
        Assert.Contains(result.InvalidDefinitions, x => x.Contains("IX_ItemPeople_PersonId_ItemId"));
    }

    [Fact]
    public async Task Reordering_preserves_credit_ids_and_database_rejects_duplicate_participation()
    {
        using var directory = new TempDirectory();
        var path = directory.GetPath("credits.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Film" };
        var person = new Person { Name = "Namesake" };
        db.AddRange(movie, person); await db.SaveChangesAsync();
        var store = new MediaCreditAssociationStore(db);
        await store.SaveAsync(movie.Id, movie.Revision,
            [new(person.Id, null, RoleKind.Actor, "Lead"), new(person.Id, null, RoleKind.Director, null)], default);
        var original = await db.ItemPeople.AsNoTracking().ToDictionaryAsync(x => x.Role, x => x.CreditId);
        await store.SaveAsync(movie.Id, (await store.ReadAsync(movie.Id, default)).Revision,
            [new(person.Id, null, RoleKind.Director, null), new(person.Id, null, RoleKind.Actor, "Lead")], default);
        var reordered = await db.ItemPeople.AsNoTracking().OrderBy(x => x.SortOrder).ToArrayAsync();
        Assert.Equal(RoleKind.Director, reordered[0].Role);
        Assert.All(reordered, x => Assert.Equal(original[x.Role], x.CreditId));
        db.ItemPeople.Add(new() { ItemId = movie.Id, PersonId = person.Id, Role = RoleKind.Actor, RoleName = " lead ", SortOrder = 99, CreditedAs = "Another signature" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Independent_contexts_cannot_silently_overwrite_a_newer_revision()
    {
        using var directory = new TempDirectory(); var path = directory.GetPath("concurrency.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var first = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Original" }; first.Add(movie); await first.SaveChangesAsync();
        await using var second = SqliteTestDatabase.CreateContext(path);
        var stale = await second.Movies.SingleAsync();
        movie.Name = "First editor"; await first.SaveChangesAsync();
        stale.Name = "Stale editor";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        second.ChangeTracker.Clear();
        Assert.Equal("First editor", (await second.Movies.SingleAsync()).Name);
    }

    [Fact]
    public async Task Same_name_companies_are_independent_but_an_external_identity_cannot_be_bound_twice()
    {
        using var directory = new TempDirectory(); var path = directory.GetPath("identities.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var first = new Studio { Name = "Studio", Disambiguation = "First company" };
        var second = new Studio { Name = "Studio", Disambiguation = "Second company" };
        db.AddRange(first, second); await db.SaveChangesAsync();
        foreach (var studio in new[] { first, second })
        {
            var profile = new CreditMetadataProfile { StudioId = studio.Id };
            profile.Identities.Add(new() { ProviderKey = "tmdb", ResourceType = "company", ExternalId = "123" });
            db.Add(profile);
        }
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        Assert.Equal(2, await db.Studios.CountAsync());
        Assert.Empty(await db.Set<CreditMetadataProfile>().ToListAsync());
    }
}
