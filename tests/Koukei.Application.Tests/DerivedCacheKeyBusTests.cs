using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class DerivedCacheKeyBusTests
{
    [Fact]
    public async Task Preview_registration_preserves_source_identity_and_does_not_skip_direct_or_batch_import()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("cache-key-bus");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite"))
            .AddKoukeiDerivedCache(Path.Combine(temp.Path, "Cache")).BuildServiceProvider();
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var keys = scope.ServiceProvider.GetRequiredService<IDerivedCacheKeyBus>();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var recipe = new DerivedCacheRecipe("ffmpeg-smart", 1, "library-video", 512, 512);
        foreach (var batch in new[] { false, true })
        {
            var path = Path.Combine(temp.Path, batch ? "batch.mkv" : "direct.mkv");
            await File.WriteAllBytesAsync(path, new byte[] { 1, 2 }, token);
            await Assert.ThrowsAsync<ArgumentException>(() => keys.GetFileStemAsync(path, recipe with { Width = -1 }, token));
            Assert.False(await db.MediaFiles.AnyAsync(file => file.Path == path, token));
            var stem = await keys.GetFileStemAsync(path, recipe, token);
            Assert.StartsWith(Path.Combine(temp.Path, "Cache", "MediaThumbnails", "image-"), stem);
            Assert.Equal(stem, await keys.GetFileStemAsync(path, recipe, token));
            Assert.NotEqual(stem, await keys.GetFileStemAsync(path, recipe with { GeneratorVersion = 2 }, token));
            var sourceId = await db.MediaFiles.Where(file => file.Path == path).Select(file => file.Id).SingleAsync(token);
            Assert.Empty(await files.GetImportedPathsAsync([path], token));
            var request = new MediaImportRequest
            {
                Media = new() { Name = "Same name", Kind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.Movie },
                File = new() { Path = path }
            };
            if (batch) Assert.Single((await files.ImportFilesFixtureAsync([request], token)).AddedItems);
            else await files.ImportFileFixtureAsync(request, cancellationToken: token);
            Assert.Equal(sourceId, await db.MediaFiles.Where(file => file.Path == path).Select(file => file.Id).SingleAsync(token));
            Assert.Single(await files.GetImportedPathsAsync([path], token));
        }
        Assert.Equal(2, await db.MediaItems.CountAsync(token));
        Assert.Equal(2, await db.MediaFiles.CountAsync(token));
    }
}
