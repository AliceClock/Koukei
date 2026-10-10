using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Metadata.Infrastructure;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class ProbeArtworkBusTests
{
    [Fact]
    public async Task Batch_derived_images_share_inventory_and_late_failure_rolls_back_all_works()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("derived-batch");
        var cache = Path.Combine(temp.Path, "derived.png");
        await File.WriteAllBytesAsync(cache, [1, 2, 3], token);
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>();
        MediaImportRequest Request(string title) => new()
        {
            Media = new() { Name = title, Kind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.Movie },
            File = new() { Path = Path.Combine(temp.Path, title + ".mkv") },
            ArtworkFiles = [new() { Path = cache, Kind = MediaArtworkKind.Thumbnail, IsDerived = true }]
        };
        var requests = new[] { Request("First"), Request("Second") };
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectDerivedBatch BEFORE INSERT ON MediaItems WHEN NEW.Name = 'Second' BEGIN SELECT RAISE(ABORT, 'derived batch failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => lifecycle.ImportFilesFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaFileBus>(), requests, token));
        Assert.Empty(await db.MediaFiles.ToArrayAsync(token)); Assert.Empty(await db.MediaItems.ToArrayAsync(token));
        Assert.Empty(await db.LinkedImages.ToArrayAsync(token)); Assert.Equal(0, changes.Revision);
        Assert.False(db.HasPendingChanges);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectDerivedBatch", token);
        var result = await lifecycle.ImportFilesFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaFileBus>(), requests, token);
        Assert.Equal(2, result.AddedItems.Count);
        var links = await db.LinkedImages.Include(x => x.MediaFile).ToArrayAsync(token);
        Assert.Equal(2, links.Length); Assert.Equal(links[0].MediaFileId, links[1].MediaFileId);
        Assert.Equal(3, links[0].MediaFile!.FileSize);
        Assert.Equal(3, await db.MediaFiles.CountAsync(token));
        Assert.Empty(await db.ArtworkAssets.ToArrayAsync(token));
        Assert.Equal(1, changes.Revision);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(cache, token));
    }

    [Fact]
    public async Task Lifecycle_batch_prepares_images_before_transaction_and_rolls_back_all_items_on_late_failure()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("batch-probe-artwork");
        var source = Path.Combine(temp.Path, "poster.png");
        byte[] bytes = [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4];
        await File.WriteAllBytesAsync(source, bytes, token);
        using var http = new HttpClient();
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite"))
            .AddSingleton<IMetadataImageStore>(new MetadataImageStore(http, Path.Combine(temp.Path, "Assets", "Images")))
            .BuildServiceProvider();
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        MediaImportRequest Request(string name, string image) => new()
        {
            Media = new() { Kind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.Movie, Name = name },
            File = new() { Path = Path.Combine(temp.Path, name + ".mkv"), Extension = ".mkv" },
            ArtworkFiles = [new() { Path = image, Kind = MediaArtworkKind.Poster }]
        };
        var changes = services.GetRequiredService<MediaContentChangeNotifier>();
        var requests = new[] { Request("First", source), Request("Second", source) };
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectSecondBatchItem BEFORE INSERT ON MediaItems WHEN NEW.Name = 'Second' BEGIN SELECT RAISE(ABORT, 'late batch failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => lifecycle.ImportFilesFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaFileBus>(), requests, token));
        Assert.False(db.HasPendingChanges);
        Assert.Equal(0, changes.Revision);
        Assert.Null(db.Database.CurrentTransaction);
        Assert.Empty(await db.MediaItems.ToArrayAsync(token));
        Assert.Empty(await db.MediaFiles.ToArrayAsync(token));
        Assert.Empty(await db.VersionParts.ToArrayAsync(token));
        Assert.Empty(await db.ArtworkAssets.ToArrayAsync(token));
        Assert.Empty(await db.MediaArtwork.ToArrayAsync(token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectSecondBatchItem", token);
        var result = await lifecycle.ImportFilesFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaFileBus>(), requests, token);
        Assert.Equal(2, result.AddedItems.Count);
        Assert.Equal(1, changes.Revision);
        Assert.Equal(0, result.SkippedDuplicateCount);
        Assert.Single(await db.ArtworkAssets.ToArrayAsync(token));
        Assert.Equal(2, await db.MediaArtwork.CountAsync(token));
        Assert.Equal(2, await db.MediaFiles.CountAsync(token));
        Assert.Equal(result.AddedItems[0].PosterPath, result.AddedItems[1].PosterPath);
        using (var exclusive = new FileStream(result.AddedItems[0].PosterPath!, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(bytes.Length, exclusive.Length);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(source, token));
        // Existing paths and later occurrences in one batch do not prepare unused invalid images.
        var missing = Path.Combine(temp.Path, "missing.png");
        var duplicate = await lifecycle.ImportFilesFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaFileBus>(), [Request("First", missing), Request("Third", source), Request("Third", missing)], token);
        Assert.Single(duplicate.AddedItems);
        Assert.Equal(2, duplicate.SkippedDuplicateCount);
        Assert.Equal(3, await db.MediaItems.CountAsync(token));
        Assert.Equal(2, changes.Revision);
        Assert.Single(await db.ArtworkAssets.ToArrayAsync(token));
        var invalid = Path.Combine(temp.Path, "invalid.png");
        await File.WriteAllTextAsync(invalid, "invalid image", token);
        await Assert.ThrowsAsync<InvalidDataException>(() => lifecycle.ImportFilesFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaFileBus>(), [Request("Fourth", source), Request("Fifth", invalid)], token));
        Assert.Equal(3, await db.MediaItems.CountAsync(token));
        Assert.Equal(3, await db.MediaFiles.CountAsync(token));
        Assert.Equal(2, changes.Revision);
        using (var exclusive = new FileStream(result.AddedItems[0].PosterPath!, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(bytes.Length, exclusive.Length);
        await using var outer = await db.Database.BeginTransactionAsync(token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => lifecycle.ImportFilesFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaFileBus>(), [Request("Fourth", source)], token));
        Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.Equal(3, await db.MediaItems.CountAsync(token));
        Assert.Equal(2, changes.Revision);
        await outer.RollbackAsync(token);
    }

    [Fact]
    public async Task Import_copies_formal_images_and_shares_bytes_without_merging_works()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("probe-artwork");
        var source = Path.Combine(temp.Path, "poster.png");
        byte[] bytes = [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4];
        await File.WriteAllBytesAsync(source, bytes, token);
        using var http = new HttpClient();
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite"))
            .AddSingleton<IMetadataImageStore>(new MetadataImageStore(http, Path.Combine(temp.Path, "Assets", "Images")))
            .BuildServiceProvider();
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        MediaImportRequest Request(string name, string image) => new()
        {
            Media = new() { Kind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.Movie, Name = "Same title" },
            File = new() { Path = Path.Combine(temp.Path, name + ".mkv"), Extension = ".mkv" },
            ArtworkFiles = [new() { Path = image, Kind = MediaArtworkKind.Poster }]
        };
        var first = await bus.ImportFileFixtureAsync(Request("first", source), cancellationToken: token);
        var second = await bus.ImportFileFixtureAsync(Request("second", source), cancellationToken: token);
        Assert.NotEqual(first.Id, second.Id);
        Assert.NotNull(first.PosterPath);
        Assert.Equal(first.PosterPath, second.PosterPath);
        Assert.StartsWith(Path.Combine(temp.Path, "Assets", "Images"), first.PosterPath);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(first.PosterPath, token));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(source, token));
        Assert.Single(await db.ArtworkAssets.ToListAsync(token));
        Assert.Equal(2, await db.MediaArtwork.CountAsync(token));
        Assert.Equal(2, await db.MediaFiles.CountAsync(token));
        Assert.Empty(await db.LinkedImages.ToListAsync(token));
        db.ChangeTracker.Clear();
        Assert.Equal(first.PosterPath, (await bus.GetByPathAsync(first.Path!, token))!.PosterPath);
        var invalid = Path.Combine(temp.Path, "invalid.png");
        await File.WriteAllTextAsync(invalid, "invalid image", token);
        await Assert.ThrowsAsync<InvalidDataException>(() => bus.ImportFileFixtureAsync(Request("failed", invalid), cancellationToken: token));
        var partial = new MediaImportRequest
        {
            Media = Request("partial", source).Media,
            File = Request("partial", source).File,
            ArtworkFiles = [new() { Path = source, Kind = MediaArtworkKind.Poster }, new() { Path = invalid, Kind = MediaArtworkKind.Backdrop }]
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => bus.ImportFileFixtureAsync(partial, cancellationToken: token));
        // Both successful imports and partial preparation failures release their file leases.
        using (var exclusive = new FileStream(first.PosterPath!, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(bytes.Length, exclusive.Length);
        var maintenance = scope.ServiceProvider.GetRequiredService<IArtworkMaintenanceBus>();
        var cleanup = await maintenance.CollectAsync(token);
        Assert.Equal(0, cleanup.RemovedAssetCount);
        Assert.Equal(2, await db.MediaItems.CountAsync(token));
        Assert.Equal(2, await db.MediaFiles.CountAsync(token));
    }
}

