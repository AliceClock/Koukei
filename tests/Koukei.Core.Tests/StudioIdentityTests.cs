using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class StudioIdentityTests
{
    [Fact]
    public async Task Names_do_not_merge_companies_but_selected_ids_and_provider_identities_are_reused()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("studios.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var films = Enumerable.Range(0, 4).Select(x => new Movie { Name = "Film" }).ToArray();
        db.AddRange(films); await db.SaveChangesAsync();
        var store = new MetadataStore(db);
        async Task Apply(int index, MetadataStudioValue value) => await store.ApplyItemMetadataAsync(new()
        {
            ItemId = films[index].Id, ExpectedRevision = (await store.GetItemSnapshotAsync(films[index].Id))!.Revision,
            Studios = MetadataValue<IReadOnlyList<MetadataStudioValue>>.From([value])
        });
        await Apply(0, new("Same name", NewDraftId: Guid.NewGuid()));
        await Apply(1, new("Same name", NewDraftId: Guid.NewGuid()));
        var first = (await store.GetItemSnapshotAsync(films[0].Id))!.Studios.Single();
        var second = (await store.GetItemSnapshotAsync(films[1].Id))!.Studios.Single();
        Assert.NotEqual(first.StudioId, second.StudioId);
        await Apply(2, first);
        Assert.Equal(first.StudioId, (await store.GetItemSnapshotAsync(films[2].Id))!.Studios.Single().StudioId);
        var provider = new MetadataStudioValue("Same name", ProviderKey: "tmdb", ResourceType: "company", ExternalId: "42");
        await Apply(2, provider); await Apply(3, provider);
        Assert.Equal((await store.GetItemSnapshotAsync(films[2].Id))!.Studios.Single().StudioId,
            (await store.GetItemSnapshotAsync(films[3].Id))!.Studios.Single().StudioId);
        Assert.Equal(3, await db.Studios.CountAsync());
        Assert.Single(await db.Set<CreditExternalIdentity>().ToListAsync());
    }

    [Fact]
    public async Task Foreign_local_ids_and_bare_names_are_rejected_without_partial_changes()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("studios.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Film" }; var studio = new Studio { Name = "Company" };
        db.AddRange(movie, studio); await db.SaveChangesAsync();
        foreach (var invalid in new[] { new MetadataStudioValue("Company"),
            new MetadataStudioValue("Company", StudioId: studio.Id, LocalDatabaseId: Guid.NewGuid()) })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => new MetadataStore(db).ApplyItemMetadataAsync(new()
            {
                ItemId = movie.Id, ExpectedRevision = movie.Revision, Studios = MetadataValue<IReadOnlyList<MetadataStudioValue>>.From(
                    [new("Draft", NewDraftId: Guid.NewGuid()), invalid])
            }));
            db.ChangeTracker.Clear();
            Assert.Single(await db.Studios.ToListAsync());
            Assert.Empty(await db.ItemStudios.ToListAsync());
        }
    }
}


