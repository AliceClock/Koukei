using Koukei.Application;
using Koukei.Application.Workspaces;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Koukei.Application.Models;
using Xunit;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class LibraryContextTests
{
    [Fact]
    public async Task RuntimeInitializationAndShutdownAreIdempotent()
    {
        using var temp = new TempDirectory("runtime");
        await using var services = MediaPreviewLibraryTests.CreateServices(temp.Path);
        var runtime = services.GetRequiredService<ILibraryRuntime>();
        await Task.WhenAll(runtime.InitializeAsync(TestContext.Current.CancellationToken), runtime.InitializeAsync(TestContext.Current.CancellationToken));
        await Task.WhenAll(runtime.StopAsync(TestContext.Current.CancellationToken), runtime.StopAsync(TestContext.Current.CancellationToken));
        Assert.Throws<ObjectDisposedException>(() => { _ = runtime.InitializeAsync(); });
    }
    [Fact]
    public async Task Preview_database_assets_and_cache_use_their_own_context()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("library-context-isolation");
        var formalOptions = ApplicationOptions.ForDirectory(Path.Combine(temp.Path, "library"));
        var previewOptions = ApplicationOptions.ForDirectory(Path.Combine(temp.Path, "preview"));
        await using var formalServices = new ServiceCollection().AddKoukeiApplication(formalOptions).BuildServiceProvider();
        await using var previewServices = new ServiceCollection().AddKoukeiApplication(previewOptions).BuildServiceProvider();
        var formal = formalServices.GetRequiredService<LibraryContext>();
        var preview = previewServices.GetRequiredService<LibraryContext>();
        Assert.NotEqual(formal.Id, preview.Id);
        Assert.NotEqual(formal.DatabasePath, preview.DatabasePath);
        Assert.NotEqual(formal.AssetsDirectory, preview.AssetsDirectory);
        Assert.NotEqual(formal.CacheDirectory, preview.CacheDirectory);
        var previewRoot = Path.GetFullPath(Path.Combine(temp.Path, "preview")) + Path.DirectorySeparatorChar;
        Assert.StartsWith(previewRoot, preview.DatabasePath);
        Assert.StartsWith(previewRoot, preview.AssetsDirectory);
        Assert.StartsWith(previewRoot, preview.CacheDirectory);
        var origins = new HashSet<Guid>();
        foreach (var (services, context, bytes) in new[] {
            (formalServices, formal, new byte[] { 1, 2 }), (previewServices, preview, new byte[] { 3, 4 }) })
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
            var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
            origins.Add((await db.DatabaseIdentities.SingleAsync(token)).OriginId);
            Assert.Equal(context.AssetsDirectory, db.AssetsDirectory);
            var assets = new ArtworkAssetStore(db);
            var assetPath = assets.ResolvePath("Images/cover.png");
            Assert.StartsWith(context.AssetsDirectory + Path.DirectorySeparatorChar, assetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(assetPath)!);
            await File.WriteAllBytesAsync(assetPath, bytes, token);
            using var prepared = await assets.PrepareAsync(assetPath, "image/png", null, null, token);
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await assets.ResolveAsync(prepared, token);
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            Assert.Single(await db.ArtworkAssets.ToArrayAsync(token));
            var cachePath = Path.Combine(context.CacheDirectory, "MediaThumbnails", "same.png");
            await services.GetRequiredService<IDerivedCacheMaintenanceBus>().PublishAsync(cachePath, bytes, token);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(cachePath, token));
        }
        Assert.Equal(2, origins.Count);
        Assert.Equal(1, (await previewServices.GetRequiredService<IDerivedCacheMaintenanceBus>().ClearAsync(token)).FileCount);
        Assert.False(File.Exists(Path.Combine(preview.CacheDirectory, "MediaThumbnails", "same.png")));
        Assert.Equal(new byte[] { 1, 2 }, await File.ReadAllBytesAsync(Path.Combine(formal.CacheDirectory, "MediaThumbnails", "same.png"), token));
        Assert.Equal(new byte[] { 1, 2 }, await File.ReadAllBytesAsync(Path.Combine(formal.AssetsDirectory, "Images", "cover.png"), token));
        Assert.Equal(new byte[] { 3, 4 }, await File.ReadAllBytesAsync(Path.Combine(preview.AssetsDirectory, "Images", "cover.png"), token));
    }
}
