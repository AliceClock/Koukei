using Koukei.Application;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Metadata.Infrastructure;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class ProviderCacheIsolationTests
{
    [Fact]
    public async Task Singleton_http_cache_uses_independent_scope_and_preserves_business_draft_without_notification()
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("cache-isolation");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var library = new MediaLibrary { Name = "Original" };
        db.Add(library); await db.SaveChangesAsync(token); var revision = library.Revision; library.Name = "Unsaved draft";
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        var cache = services.GetRequiredService<IMetadataHttpCache>(); var now = DateTimeOffset.UtcNow;
        var entry = new MetadataHttpCacheEntry(System.Text.Encoding.UTF8.GetBytes("{\"title\":\"cached\"}"), "application/json", "etag", null, now, now.AddHours(1));
        await cache.SetAsync("tmdb:movie:42", entry, token);
        var restored = await cache.GetAsync("tmdb:movie:42", token);
        Assert.NotNull(restored); Assert.Equal(entry.Content, restored.Content); Assert.Equal(entry.ETag, restored.ETag);
        Assert.True(db.HasPendingChanges); Assert.Equal("Unsaved draft", library.Name);
        Assert.Equal("Original", await db.MediaLibraries.AsNoTracking().Select(x => x.Name).SingleAsync(token));
        Assert.Equal(revision, await db.MediaLibraries.AsNoTracking().Select(x => x.Revision).SingleAsync(token));
        Assert.Equal(baseline, changes.Revision); Assert.Null(db.Database.CurrentTransaction);
    }
}
