using System.Data.Common;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class CreditIdentityBatchTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Exact_batches_preserve_identity_and_roll_back_a_later_lookup_failure(bool person)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var observer = new IdentityObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection).EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var movie = new Movie { Name = "Original" };
        db.Add(movie);
        var resource = person ? "person" : "company";
        var ids = new List<Guid>();
        void AddBinding(string provider, string type, string externalId, bool target)
        {
            var profile = new CreditMetadataProfile();
            if (target)
            {
                var entity = new Person { Name = "Namesake" };
                profile.PersonId = entity.Id; db.Add(entity); ids.Add(entity.Id);
            }
            else
            {
                var entity = new Studio { Name = "Namesake" };
                profile.StudioId = entity.Id; db.Add(entity); ids.Add(entity.Id);
            }
            profile.Identities.Add(new() { ProfileId = profile.Id, ProviderKey = provider, ResourceType = type, ExternalId = externalId });
            db.Add(profile);
        }
        for (var i = 0; i < 501; i++) AddBinding("tmdb", resource, i.ToString(), person);
        AddBinding("other", resource, "last", person);
        var wantedIds = ids.ToArray();
        // These are inside the old provider/ID cross product, but were never requested.
        AddBinding("tmdb", resource, "last", person);
        AddBinding("other", resource, "0", person);
        AddBinding("tmdb", "unrequested-type", "0", person);
        AddBinding("tmdb", resource, "opposite", !person);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear(); observer.Batches = 0; observer.Entities = 0;
        var keys = Enumerable.Range(0, 501).Select(i => (Provider: "tmdb", Type: resource, Id: i.ToString()))
            .Append(("other", resource, "last")).Append(("tmdb", resource, "opposite")).ToArray();
        var bindings = await CreditIdentityLookup.LoadAsync(db, person, keys.Concat(keys), default);
        Assert.Equal(3, observer.Batches);
        Assert.Equal(0, observer.Entities);
        Assert.Equal(wantedIds.Order(), bindings.Select(x => x.EntityId).Order());
        Assert.Empty(db.ChangeTracker.Entries());
        observer.Batches = 0;
        Assert.Empty(await CreditIdentityLookup.LoadAsync(db, person, [], default));
        Assert.Equal(0, observer.Batches);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreditIdentityLookup.LoadAsync(db, person, keys, canceled.Token));

        var people = Enumerable.Range(0, 501).Select(i => new MetadataPersonValue("Namesake", RoleKind.Actor,
            i, ProviderIds: new Dictionary<string, string> { ["tmdb"] = i.ToString() })).ToArray();
        var companies = Enumerable.Range(0, 501).Select(i => new MetadataStudioValue("Namesake",
            ProviderKey: "tmdb", ResourceType: resource, ExternalId: i.ToString())).ToArray();
        var request = new MetadataItemUpdate
        {
            ItemId = movie.Id, ExpectedRevision = movie.Revision,
            Name = MetadataValue<string?>.From("Updated"),
            Tags = MetadataValue<IReadOnlyList<string>>.From(["New tag"]),
            People = person ? MetadataValue<IReadOnlyList<MetadataPersonValue>>.From(people) : default,
            Studios = person ? default : MetadataValue<IReadOnlyList<MetadataStudioValue>>.From(companies)
        };
        observer.Batches = 0; observer.FailBatch = 2;
        var store = new MetadataStore(db);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ApplyItemMetadataAsync(request));
        db.ChangeTracker.Clear();
        Assert.Equal("Original", await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Name).SingleAsync());
        Assert.Empty(await db.Tags.ToListAsync());
        Assert.Empty(await db.ItemPeople.ToListAsync());
        Assert.Empty(await db.ItemStudios.ToListAsync());
        Assert.Equal(movie.Revision, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync());
        observer.Batches = 0; observer.FailBatch = null;
        await store.ApplyItemMetadataAsync(request);
        Assert.Equal(2, observer.Batches);
        db.ChangeTracker.Clear();
        var actualIds = person
            ? await db.ItemPeople.Where(x => x.ItemId == movie.Id).Select(x => x.PersonId).ToArrayAsync()
            : await db.ItemStudios.Where(x => x.ItemId == movie.Id).Select(x => x.StudioId).ToArrayAsync();
        Assert.Equal(wantedIds.Take(501).Order(), actualIds.Order());
        Assert.Equal("Updated", await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Name).SingleAsync());
        Assert.Single(await db.Tags.ToListAsync());
    }

    private sealed class IdentityObserver : DbCommandInterceptor, IMaterializationInterceptor
    {
        internal int Batches, Entities;
        internal int? FailBatch;
        public object InitializedInstance(MaterializationInterceptionData data, object entity) { Entities++; return entity; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken token = default)
        {
            if (command.CommandText.Contains("Koukei credits: exact identity batch", StringComparison.Ordinal) &&
                ++Batches == FailBatch) throw new InvalidOperationException("Injected identity lookup failure");
            return ValueTask.FromResult(result);
        }
    }
}
