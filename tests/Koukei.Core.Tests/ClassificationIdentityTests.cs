using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class ClassificationIdentityTests
{
    [Fact]
    public async Task Classification_writes_share_normalized_identities_and_preserve_existing_links()
    {
        await using var database = await TestDatabase.CreateAsync();
        var first = new Movie { Name = "Namesake" };
        var second = new Movie { Name = "Namesake" };
        database.Context.AddRange(first, second);
        await database.Context.SaveChangesAsync();
        var metadata = new MetadataStore(database.Context);
        await metadata.ApplyItemMetadataAsync(new()
        {
            ItemId = first.Id, ExpectedRevision = (await metadata.GetItemSnapshotAsync(first.Id))!.Revision,
            Tags = MetadataValue<IReadOnlyList<string>>.From([" Café ", "Ｃａｆé"]),
            Genres = MetadataValue<IReadOnlyList<string>>.From(["Drama", "ＤＲＡＭＡ"])
        });
        await metadata.ApplyItemMetadataAsync(new()
        {
            ItemId = second.Id, ExpectedRevision = (await metadata.GetItemSnapshotAsync(second.Id))!.Revision,
            Tags = MetadataValue<IReadOnlyList<string>>.From(["CAFÉ"]),
            Genres = MetadataValue<IReadOnlyList<string>>.From(["drama"])
        });
        Assert.Single(await database.Context.Tags.ToListAsync());
        Assert.Single(await database.Context.Genres.ToListAsync());
        Assert.Equal(2, await database.Context.ItemGenres.CountAsync());
        var current = (await metadata.GetItemSnapshotAsync(first.Id))!;
        await metadata.ApplyItemMetadataAsync(new()
        {
            ItemId = first.Id, ExpectedRevision = current.Revision,
            Tags = MetadataValue<IReadOnlyList<string>>.From(["café", "ＣＡＦÉ"])
        });
        Assert.Equal(2, await database.Context.ItemTags.CountAsync());
        Assert.Single(await database.Context.Tags.ToListAsync());
    }

    [Fact]
    public async Task Database_rejects_normalized_duplicates_even_when_the_resolver_is_bypassed()
    {
        await using var database = await TestDatabase.CreateAsync();
        database.Context.Add(new Tag { Name = "Shared" });
        await database.Context.SaveChangesAsync();
        database.Context.Add(new Tag { Name = "ＳＨＡＲＥＤ" });
        await Assert.ThrowsAsync<DbUpdateException>(() => database.Context.SaveChangesAsync());
        database.Context.ChangeTracker.Clear();
        Assert.Single(await database.Context.Tags.ToListAsync());
    }
}
