using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class ArtworkMaintenanceTests
{
    [Fact]
    public async Task Orphan_sweep_resumes_past_live_files_and_protects_preparation_and_recent_publications()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("assets.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var store = new ArtworkAssetStore(db);
        var images = Path.Combine(store.Root, "Images"); Directory.CreateDirectory(images);
        for (var i = 0; i < 70; i++) await File.WriteAllBytesAsync(Path.Combine(images, $"unknown-{i}.png"), [1]);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(new byte[] { 2 })).ToLowerInvariant();
        var orphan = Path.Combine(images, hash + ".png"); await File.WriteAllBytesAsync(orphan, [2]);
        var old = DateTime.UtcNow.AddDays(-8);
        File.SetCreationTimeUtc(orphan, old); File.SetLastWriteTimeUtc(orphan, old);
        var fresh = Path.Combine(images, new string('f', 64) + ".png"); await File.WriteAllBytesAsync(fresh, [3]);
        var deferred = 0;
        using (var prepared = await store.PrepareAsync(orphan, "image/png", null, null))
        {
            for (var i = 0; i < 3; i++) deferred += (await new ArtworkMaintenanceService(db).CollectAsync()).Deferred;
            Assert.True(deferred > 0);
            Assert.True(File.Exists(orphan));
        }
        var removed = 0;
        for (var i = 0; i < 3; i++) removed += (await new ArtworkMaintenanceService(db).CollectAsync()).OrphanFiles;
        Assert.Equal(1, removed);
        Assert.False(File.Exists(orphan)); Assert.True(File.Exists(fresh));
        Assert.Equal(70, Directory.EnumerateFiles(images, "unknown-*.png").Count());
    }

    [Fact]
    public async Task Collection_rechecks_references_and_defers_prepared_files_until_their_save_finishes()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("assets.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var store = new ArtworkAssetStore(db);
        var old = await CreateAsync(db, store, 'a');
        var held = await CreateAsync(db, store, 'b');
        var referenced = await CreateAsync(db, store, 'c');
        var fresh = await CreateAsync(db, store, 'd');
        db.Add(new PersonArtwork { Person = new Person { Name = "Keep" }, AssetId = referenced.Id });
        await db.SaveChangesAsync();
        var cutoff = DateTimeOffset.UtcNow.AddDays(-8);
        // Even a stale/incorrect marker must not allow deletion of a live shared asset.
        await db.ArtworkAssets.Where(x => x.Id != fresh.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.UnreferencedSince, cutoff));
        using (var prepared = await store.PrepareAsync(store.ResolvePath(held.RelativePath), "image/png", null, null))
        {
            await using var maintenanceContext = SqliteTestDatabase.CreateContext(path);
            var result = await new ArtworkMaintenanceService(maintenanceContext).CollectAsync();
            Assert.Equal(1, result.Removed);
            Assert.Equal(1, result.Deferred);
            Assert.False(File.Exists(store.ResolvePath(old.RelativePath)));
            Assert.True(File.Exists(store.ResolvePath(held.RelativePath)));
            Assert.True(File.Exists(store.ResolvePath(referenced.RelativePath)));
            Assert.True(File.Exists(store.ResolvePath(fresh.RelativePath)));
            db.Add(new PersonArtwork { Person = new Person { Name = "Saved after preparation" }, AssetId = held.Id });
            await db.SaveChangesAsync();
        }
        Assert.Equal(0, (await new ArtworkMaintenanceService(db).CollectAsync()).Removed);
        Assert.Equal(3, await db.ArtworkAssets.CountAsync());
    }

    [Fact]
    public async Task Failed_database_removal_restores_the_quarantined_file()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("assets.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var store = new ArtworkAssetStore(db); var asset = await CreateAsync(db, store, 'a');
        var cutoff = DateTimeOffset.UtcNow.AddDays(-8);
        await db.ArtworkAssets.ExecuteUpdateAsync(set => set.SetProperty(x => x.UnreferencedSince, cutoff));
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailCollection BEFORE DELETE ON ArtworkAssets BEGIN SELECT RAISE(ABORT, 'injected failure'); END");
        await Assert.ThrowsAsync<SqliteException>(() => new ArtworkMaintenanceService(db).CollectAsync());
        Assert.True(File.Exists(store.ResolvePath(asset.RelativePath)));
        Assert.Single(await db.ArtworkAssets.AsNoTracking().ToArrayAsync());
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(store.Root, ".gc")));
    }

    [Fact]
    public async Task Restart_recovers_an_interrupted_move_and_finishes_a_committed_removal()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("assets.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var store = new ArtworkAssetStore(db); var asset = await CreateAsync(db, store, 'a');
        db.Add(new PersonArtwork { Person = new Person { Name = "Referenced" }, AssetId = asset.Id });
        await db.SaveChangesAsync();
        var quarantine = Path.Combine(store.Root, ".gc"); Directory.CreateDirectory(quarantine);
        var staged = Path.Combine(quarantine, $"{asset.Id:N}.{Guid.NewGuid():N}.bin");
        File.Move(store.ResolvePath(asset.RelativePath), staged);
        var removed = Path.Combine(quarantine, $"{Guid.NewGuid():N}.{Guid.NewGuid():N}.bin");
        await File.WriteAllBytesAsync(removed, [9]);
        var result = await new ArtworkMaintenanceService(db).CollectAsync();
        Assert.Equal(2, result.Recovered);
        Assert.Equal(0, result.Removed);
        Assert.True(File.Exists(store.ResolvePath(asset.RelativePath)));
        Assert.Empty(Directory.EnumerateFiles(quarantine, "*.bin"));
    }

    [Fact]
    public async Task Collection_is_bounded_and_never_touches_external_media_or_unregistered_files()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("assets.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var store = new ArtworkAssetStore(db);
        for (var i = 0; i < 66; i++) db.Add(new ArtworkAsset
        {
            ContentHash = i.ToString("x64"), RelativePath = $"Images/{i}.png", ContentType = "image/png", FileSize = 1,
            UnreferencedSince = DateTimeOffset.UtcNow.AddDays(-8)
        });
        await db.SaveChangesAsync();
        var external = temp.GetPath("movie.mkv"); await File.WriteAllBytesAsync(external, [1]);
        Directory.CreateDirectory(store.Root);
        var unknown = Path.Combine(store.Root, "keep.txt"); await File.WriteAllTextAsync(unknown, "unregistered");
        Assert.Equal(64, (await new ArtworkMaintenanceService(db).CollectAsync()).Removed);
        Assert.Equal(2, await db.ArtworkAssets.CountAsync());
        Assert.True(File.Exists(external)); Assert.True(File.Exists(unknown));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ArtworkMaintenanceService(db).CollectAsync(cancelled.Token));
        Assert.Equal(2, await db.ArtworkAssets.CountAsync());
    }

    private static async Task<ArtworkAsset> CreateAsync(Koukei.Data.KoukeiDbContext db, ArtworkAssetStore store, char key)
    {
        var file = store.ResolvePath($"Images/{key}.png"); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllBytesAsync(file, [(byte)key]);
        using var prepared = await store.PrepareAsync(file, "image/png", null, null);
        var asset = await store.ResolveAsync(prepared); await db.SaveChangesAsync();
        return asset;
    }
}
