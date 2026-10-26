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
    public async Task Old_source_schema_is_rejected_without_rewriting_its_payload(bool credit)
    {
        await LegacyLibraryCompatibility.AssertRejectedAsync("20260930200000_QualifiedMediaSourceIdentity", credit.ToString());
    }
}
