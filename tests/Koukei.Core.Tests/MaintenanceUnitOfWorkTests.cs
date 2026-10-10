using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MaintenanceUnitOfWorkTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task Maintenance_refuses_drafts_and_outer_transactions_before_deleting_assets_or_records(bool assets, bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory(); var path = temp.GetPath("maintenance.sqlite");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var store = new ArtworkAssetStore(db);
        var relative = "Images/" + new string('a', 64) + ".png";
        var assetPath = store.ResolvePath(relative); Directory.CreateDirectory(Path.GetDirectoryName(assetPath)!);
        await File.WriteAllBytesAsync(assetPath, [42], token);
        db.Add(new ArtworkAsset { ContentHash = new string('a', 64), RelativePath = relative,
            ContentType = "image/png", FileSize = 1, UnreferencedSince = DateTimeOffset.UtcNow.AddDays(-8) });
        db.Add(new MetadataProviderCache { ProviderKey = "test", RequestKey = "expired", Culture = "en",
            PayloadJson = "{}", ExpiresAt = DateTimeOffset.UtcNow.AddDays(-1) });
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Preserved" }; db.Add(sentinel);
        if (borrow) { await db.SaveChangesAsync(token); db.ChangeTracker.Clear(); }
        Task Collect() => assets ? new ArtworkMaintenanceService(db).CollectAsync(token)
            : new DataRetentionService(db).CollectAsync(DateTimeOffset.UtcNow, token);
        await Assert.ThrowsAsync<InvalidOperationException>(Collect);
        Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.Equal(new byte[] { 42 }, await File.ReadAllBytesAsync(assetPath, token));
        Assert.Single(await db.ArtworkAssets.AsNoTracking().ToArrayAsync(token));
        Assert.Single(await db.MetadataProviderCaches.AsNoTracking().ToArrayAsync(token));
        if (borrow)
        {
            Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
            await outer!.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
        else
        {
            Assert.Equal(EntityState.Added, db.Entry(sentinel).State);
            Assert.False(await db.MediaLibraries.AsNoTracking().AnyAsync(x => x.Id == sentinel.Id, token));
        }
    }
}
