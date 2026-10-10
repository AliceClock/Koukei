using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class ArtworkReferenceLifecycleTests
{
    [Fact]
    public async Task Shared_references_cascades_reassignment_and_rollback_preserve_the_grace_period()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("lifecycle.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var first = Asset('a'); var second = Asset('b');
        db.AddRange(first, second); await db.SaveChangesAsync();
        var created = await ReadAsync(first.Id);
        Assert.NotNull(created);
        Assert.InRange(created.Value, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow);
        var movie = new Movie { Name = "Movie" }; var person = new Person { Name = "Person" };
        var studio = new Studio { Name = "Company" };
        db.AddRange(new MediaArtwork { Item = movie, AssetId = first.Id },
            new PersonArtwork { Person = person, AssetId = first.Id },
            new StudioArtwork { Studio = studio, AssetId = first.Id });
        await db.SaveChangesAsync();
        Assert.Null(await ReadAsync(first.Id));

        // Unloaded owner deletion uses real database cascades, not tracked navigation fixup.
        db.ChangeTracker.Clear();
        await db.Movies.IgnoreAutoIncludes().Where(x => x.Id == movie.Id).ExecuteDeleteAsync();
        await db.People.Where(x => x.Id == person.Id).ExecuteDeleteAsync();
        Assert.Null(await ReadAsync(first.Id));
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.StudioArtwork.Where(x => x.StudioId == studio.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.AssetId, second.Id));
            Assert.NotNull(await ReadAsync(first.Id));
            Assert.Null(await ReadAsync(second.Id));
            await transaction.RollbackAsync();
        }
        Assert.Null(await ReadAsync(first.Id));
        Assert.NotNull(await ReadAsync(second.Id));
        await db.Studios.Where(x => x.Id == studio.Id).ExecuteDeleteAsync();
        var released = await ReadAsync(first.Id);
        Assert.NotNull(released);

        // Reuse cancels the old countdown; a later removal starts a fresh seven-day window.
        var old = DateTimeOffset.UtcNow.AddDays(-10);
        await db.ArtworkAssets.Where(x => x.Id == first.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.UnreferencedSince, old));
        var replacement = new Person { Name = "Reused" };
        db.Add(new PersonArtwork { Person = replacement, AssetId = first.Id });
        await db.SaveChangesAsync();
        Assert.Null(await ReadAsync(first.Id));
        await db.People.Where(x => x.Id == replacement.Id).ExecuteDeleteAsync();
        Assert.True(await ReadAsync(first.Id) > old.AddDays(9));

        Task<DateTimeOffset?> ReadAsync(Guid id) => db.ArtworkAssets.AsNoTracking()
            .Where(x => x.Id == id).Select(x => x.UnreferencedSince).SingleAsync();
    }

    [Fact]
    public async Task Schema_verification_rejects_missing_reference_trigger()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("schema.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER PersonArtwork_ReferenceState_Delete");
        Assert.False((await SqliteTestDatabase.VerifySchemaAsync(path)).IsValid);
    }

    private static ArtworkAsset Asset(char key) => new()
    {
        ContentHash = new string(key, 64), RelativePath = $"Images/{key}.png",
        ContentType = "image/png", FileSize = 1
    };
}
