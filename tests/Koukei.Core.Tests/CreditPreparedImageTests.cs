using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class CreditPreparedImageTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task Frozen_images_save_in_owned_or_outer_transaction_and_fault_retries_same_preparation(bool person, bool borrow)
    {
        using var directory = new TempDirectory(); await using var db = SqliteTestDatabase.CreateContext(directory.GetPath("prepared.db"));
        await db.Database.MigrateAsync();
        var entityId = Guid.NewGuid();
        if (person) db.Add(new Person { Id = entityId, Name = "Person" }); else db.Add(new Studio { Id = entityId, Name = "Company" });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var assets = new ArtworkAssetStore(db); var path = assets.ResolvePath("Images/shared.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllBytesAsync(path, [137, 80, 78, 71, 13, 10, 26, 10]);
        var fields = new HashSet<int> { 0, 1, 2, 3 }; var locks = new Dictionary<int, bool> { [2] = true };
        var links = new List<CreditLinkValue> { new("Original link", "https://example.com") };
        var image = new CreditImageValue(path, "image/png", 32, 32);
        var store = new CreditMetadataStore(db);
        using var prepared = await store.PrepareAsync(person, entityId, new(0, fields, "Original biography", links, image, image, locks));
        Assert.Null(db.Database.CurrentTransaction); Assert.Empty(await db.ArtworkAssets.ToArrayAsync());
        fields.Clear(); locks.Clear(); links.Clear(); // Caller edits cannot mutate the already prepared request.
        if (OperatingSystem.IsWindows()) Assert.Throws<IOException>(() => File.WriteAllBytes(path, [1, 2, 3]));
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior work" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectPreparedImage BEFORE INSERT ON CreditFieldStates BEGIN SELECT RAISE(ABORT, 'failure'); END");
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => store.SavePreparedAsync(prepared));
        Assert.Contains("failure", error.InnerException!.Message);
        Assert.Empty(await db.ArtworkAssets.ToArrayAsync()); Assert.Empty(await db.PersonArtwork.ToArrayAsync()); Assert.Empty(await db.StudioArtwork.ToArrayAsync());
        Assert.Empty(await db.Set<CreditMetadataProfile>().ToArrayAsync());
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id)); Assert.Same(outer, db.Database.CurrentTransaction);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectPreparedImage");
        await store.SavePreparedAsync(prepared);
        Assert.Single(await db.ArtworkAssets.ToArrayAsync());
        Assert.Equal(2, person ? await db.PersonArtwork.CountAsync() : await db.StudioArtwork.CountAsync());
        var profile = await store.ReadAsync(person, entityId); Assert.NotNull(profile);
        Assert.Equal("Original biography", profile.Overview); Assert.Equal("Original link", Assert.Single(profile.Links).Label);
        Assert.True(Assert.Single(profile.Fields, x => x.Field == 2).IsLocked);
        Assert.NotNull(profile.PortraitPath); Assert.NotNull(profile.BackgroundPath);
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.Empty(await db.ArtworkAssets.ToArrayAsync()); Assert.Empty(await db.Set<CreditMetadataProfile>().ToArrayAsync());
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        }
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Disposed_or_stale_or_foreign_preparation_never_commits_and_cancel_releases_image_lease()
    {
        using var directory = new TempDirectory(); await using var first = SqliteTestDatabase.CreateContext(directory.GetPath("first.db"));
        await using var second = SqliteTestDatabase.CreateContext(directory.GetPath("second.db"));
        await first.Database.MigrateAsync(); await second.Database.MigrateAsync();
        var id = Guid.NewGuid(); first.Add(new Person { Id = id, Name = "First" }); second.Add(new Person { Id = id, Name = "Second" });
        await first.SaveChangesAsync(); await second.SaveChangesAsync(); first.ChangeTracker.Clear(); second.ChangeTracker.Clear();
        var assets = new ArtworkAssetStore(first); var path = assets.ResolvePath("Images/cancel.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllBytesAsync(path, [137, 80, 78, 71, 13, 10, 26, 10]);
        var store = new CreditMetadataStore(first);
        var prepared = await store.PrepareAsync(true, id, new(0, new HashSet<int> { 2 }, null, [], new(path, "image/png", 32, 32), null, new Dictionary<int, bool>()));
        prepared.Dispose(); prepared.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.SavePreparedAsync(prepared));
        await File.WriteAllBytesAsync(path, [137, 80, 78, 71, 13, 10, 26, 10, 0]);
        using var another = await store.PrepareAsync(true, id, new(0, new HashSet<int> { 0, 2 }, "Prepared", [], new(path, "image/png", 32, 32), null, new Dictionary<int, bool>()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new CreditMetadataStore(second).SavePreparedAsync(another));
        Assert.Empty(await second.Set<CreditMetadataProfile>().ToArrayAsync());
        await store.SaveAsync(true, id, new(0, new HashSet<int> { 0 }, "Competing change", [], null, null, new Dictionary<int, bool>()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SavePreparedAsync(another));
        Assert.Equal("Competing change", (await store.ReadAsync(true, id))!.Overview);
        Assert.Empty(await first.ArtworkAssets.ToArrayAsync()); Assert.Empty(await first.PersonArtwork.ToArrayAsync());
    }
}
