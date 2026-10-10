using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Core.Tests;

public sealed class SourceIdentityInvariantTests
{
    [Fact]
    public async Task Credit_identity_normalizes_keys_and_does_not_create_case_variant_bindings()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var person = new Person { Name = "Person" }; db.Add(person); await db.SaveChangesAsync();
        var store = new CreditMetadataStore(db);
        CreditProfileWrite Write(long revision, string provider, string type) => new(revision, new HashSet<int>(), null, [], null, null,
            new Dictionary<int, bool>(), new(provider, type, " AbC ", "https://example.test/person"));
        await store.SaveAsync(true, person.Id, Write(0, " TMDB ", " Person "));
        await store.SaveAsync(true, person.Id, Write(1, "tmdb", "person"));
        var identity = Assert.Single((await store.ReadAsync(true, person.Id))!.Identities);
        Assert.Equal("tmdb", identity.ProviderKey); Assert.Equal("person", identity.ResourceType); Assert.Equal("AbC", identity.ExternalId);
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(true, person.Id, Write(2, " ", "person")));
        Assert.Equal(2, (await store.ReadAsync(true, person.Id))!.Revision);
        foreach (var assignment in new[] { "ProviderKey = 'TMDB'", "ProviderKey = ' tmdb '", "ExternalId = ''", "ResourceType = 'Person'" })
            await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE CreditExternalIdentities SET " + assignment));
        Assert.Single(await db.Set<CreditExternalIdentity>().AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Media_identity_guards_keys_and_duplicate_unspecified_types_keep_known_qualification()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Movie" }; db.Add(movie); await db.SaveChangesAsync();
        var store = new MetadataStore(db);
        await store.SetExternalIdsAsync(movie.Id, (await store.GetItemSnapshotAsync(movie.Id))!.Revision, [new("tmdb", "42", ResourceType: "movie"), new("tmdb", "42")]);
        Assert.Equal("movie", Assert.Single((await store.GetItemSnapshotAsync(movie.Id))!.ExternalIds).ResourceType);
        foreach (var assignment in new[] { "ProviderKey = 'TMDB'", "ProviderKey = ''", "ExternalId = ' 42 '", "ExternalId = ''" })
            await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE MediaMetadataExternalIds SET " + assignment));

    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Malformed_existing_source_aborts_migration_without_rewriting_identity(bool credit)
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("source-invariants.db");
        await using var db = SqliteTestDatabase.CreateContext(path); var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20260930200000_QualifiedMediaSourceIdentity");
        var movie = new Movie { Name = "Movie" }; var person = new Person { Name = "Person" };
        db.AddRange(movie, person); await db.SaveChangesAsync();
        if (credit)
        {
            var profile = new CreditMetadataProfile { PersonId = person.Id };
            profile.Identities.Add(new() { ProviderKey = " TMDB ", ResourceType = "person", ExternalId = "42" });
            db.Add(profile); await db.SaveChangesAsync();
        }
        else
        {
            db.MediaMetadataExternalIds.Add(new() { ItemId = movie.Id, ProviderKey = " TMDB ", ExternalId = "42", ResourceType = "movie" });
            await db.SaveChangesAsync();
        }
        var table = credit ? "CreditExternalIdentities" : "MediaMetadataExternalIds";
        await Assert.ThrowsAsync<SqliteException>(() => migrator.MigrateAsync());
        Assert.DoesNotContain("20260930210000_SourceIdentityInvariants", await db.Database.GetAppliedMigrationsAsync());
        await using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            await db.Database.OpenConnectionAsync(); command.CommandText = "SELECT ProviderKey FROM " + table;
            Assert.Equal(" TMDB ", await command.ExecuteScalarAsync());
        }
        await db.Database.ExecuteSqlRawAsync("UPDATE " + table + " SET ProviderKey = 'tmdb'");
        await migrator.MigrateAsync(); db.ChangeTracker.Clear();
        Assert.True((await SqliteTestDatabase.VerifySchemaAsync(path)).IsValid);
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(movie.Id, await db.MediaItems.Select(x => x.Id).SingleAsync());
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER SourceIdentity_" + table + "_1");
        Assert.Contains("Source identity invariants", (await SqliteTestDatabase.VerifySchemaAsync(path)).InvalidDefinitions);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER SourceIdentity_" + table + "_1 BEFORE UPDATE ON " + table + " BEGIN SELECT 1; END");
        Assert.Contains("Source identity invariants", (await SqliteTestDatabase.VerifySchemaAsync(path)).InvalidDefinitions);
    }
}
