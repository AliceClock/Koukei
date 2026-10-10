using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Metadata.Infrastructure;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class PreparedProbeBusTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Public_confirmed_probe_freezes_inputs_keeps_image_lease_and_retries_atomic_commit(bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("confirmed-probe");
        var image = Path.Combine(temp.Path, "poster.png");
        byte[] bytes = [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4];
        await File.WriteAllBytesAsync(image, bytes, token);
        using var http = new HttpClient();
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite"))
            .AddSingleton<IMetadataImageStore>(new MetadataImageStore(http, Path.Combine(temp.Path, "Assets", "Images"))).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>();
        var library = new MediaLibrary { Name = "Videos", ItemKind = Koukei.Data.Enums.MediaItemKind.Video };
        db.Add(library); await db.SaveChangesAsync(token);
        var file = await bus.RegisterDiscoveredFileAsync(new() { Path = Path.Combine(temp.Path, "video.mkv"), LibraryId = library.Id }, token);
        var originalName = (await db.MediaItems.AsNoTracking().SingleAsync(token)).Name;
        var original = await bus.ReadProbeConfirmationAsync(file.Id, cancellationToken: token);
        var images = new List<MediaArtworkFileProbeResult> { new() { Path = image, Kind = MediaArtworkKind.Poster } };
        var streams = new List<MediaStreamProbeResult> { new() { Kind = MediaLibraryStreamKind.Video, StreamIndex = 0, Codec = "original" } };
        var request = new MediaImportRequest
        {
            Media = new() { Name = "Frozen", Kind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.OtherVideo },
            File = new() { Path = file.Path!, Streams = streams }, ArtworkFiles = images
        };
        using var prepared = await bus.PrepareConfirmedProbeAsync(original, request, token);
        Assert.Equal(file.Id, prepared.FileId);
        Assert.Equal(new[] { "FileId" }, typeof(ProbePreparedWrite).GetProperties().Select(x => x.Name).ToArray());
        Assert.Equal(new[] { "FileId", "ItemId" }, typeof(ProbeTargetConfirmation).GetProperties().Select(x => x.Name).Order().ToArray());
        Assert.Equal(typeof(ProbeTargetConfirmation), typeof(IMediaFileBus).GetMethod(nameof(IMediaFileBus.CompleteDiscoveredFileAsync))!.GetParameters()[0].ParameterType);
        images.Clear(); streams.Clear(); File.Delete(image);
        var assetPath = Directory.GetFiles(Path.Combine(temp.Path, "Assets", "Images"), "*", SearchOption.AllDirectories).Single();
        Assert.Throws<IOException>(() => { using var exclusive = new FileStream(assetPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None); });
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        var notifications = changes.Revision;
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectConfirmedProbe BEFORE INSERT ON MediaArtwork BEGIN SELECT RAISE(ABORT, 'late probe fault'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => bus.CompletePreparedProbeAsync(prepared, token));
        Assert.Empty(await db.MediaArtwork.ToArrayAsync(token)); Assert.Empty(await db.ArtworkAssets.ToArrayAsync(token));
        Assert.Equal(originalName, (await db.MediaItems.AsNoTracking().SingleAsync(token)).Name);
        Assert.Equal(notifications, changes.Revision); Assert.False(db.HasPendingChanges);
        Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectConfirmedProbe", token);
        var saved = await bus.CompletePreparedProbeAsync(prepared, token);
        Assert.Equal("Frozen", saved.Name); Assert.NotNull(saved.PosterPath);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(saved.PosterPath!, token));
        Assert.Equal("original", (await db.MediaStreams.SingleAsync(token)).Codec);
        Assert.Equal(notifications + (borrow ? 0 : 1), changes.Revision);
        if (outer is not null)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => bus.PrepareConfirmedProbeAsync(original, request, token));
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Empty(await db.MediaArtwork.ToArrayAsync(token)); Assert.Empty(await db.ArtworkAssets.ToArrayAsync(token));
            Assert.Equal(originalName, (await db.MediaItems.AsNoTracking().SingleAsync(token)).Name);
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
        prepared.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => bus.CompletePreparedProbeAsync(prepared, token));
        using var unlocked = new FileStream(assetPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(bytes.Length, unlocked.Length);
    }

    [Fact]
    public async Task Stale_public_confirmation_is_rejected_before_reading_optional_images()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("stale-confirmed-probe");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var library = new MediaLibrary { Name = "Videos", ItemKind = Koukei.Data.Enums.MediaItemKind.Video };
        db.Add(library); await db.SaveChangesAsync(token);
        var file = await bus.RegisterDiscoveredFileAsync(new() { Path = Path.Combine(temp.Path, "video.mkv"), LibraryId = library.Id }, token);
        var original = await bus.ReadProbeConfirmationAsync(file.Id, cancellationToken: token);
        var owner = await db.MediaItems.SingleAsync(token); owner.Name = "Edited during probe";
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => bus.CompleteDiscoveredFileAsync(original, new()
        {
            Media = new() { Name = "Observed", Kind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.OtherVideo },
            File = new() { Path = file.Path! }, ArtworkFiles = [new() { Path = Path.Combine(temp.Path, "missing.png"), Kind = MediaArtworkKind.Poster }]
        }, token));
        Assert.Equal("Edited during probe", (await db.MediaItems.SingleAsync(token)).Name);
        Assert.Empty(await db.ArtworkAssets.ToArrayAsync(token));
    }
}
