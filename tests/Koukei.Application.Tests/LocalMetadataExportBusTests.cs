using Koukei.Application;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Services;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class LocalMetadataExportBusTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Outer_transaction_never_writes_nfo_and_only_committed_requests_can_export(bool commit)
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("nfo-outer-transaction");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var item = await scope.ServiceProvider.GetRequiredService<IMediaFileBus>().ImportFileFixtureAsync(new()
        {
            Media = new() { Name = "Original", Kind = Koukei.Application.Models.MediaLibraryItemKind.Video, Category = Koukei.Application.Models.MediaLibraryCategory.Movie },
            File = new() { Path = Path.Combine(directory.Path, "movie.mkv") }
        }, cancellationToken: token); db.ChangeTracker.Clear();
        var store = scope.ServiceProvider.GetRequiredService<MetadataStore>();
        var exports = scope.ServiceProvider.GetRequiredService<ILocalMetadataExportBus>();
        var nfo = Path.Combine(directory.Path, "movie.nfo");
        const string original = "<movie><!-- keep --><title>Original</title><custom value='retained'/></movie>";
        await File.WriteAllTextAsync(nfo, original, token);
        var revision = (await store.GetItemSnapshotAsync(item.Id, token))!.Revision;
        await using (var outer = await db.Database.BeginTransactionAsync(token))
        {
            await store.ApplyItemMetadataAsync(new() { ItemId = item.Id, ExpectedRevision = revision,
                Name = MetadataValue<string?>.From("Changed"), RequestNfoExport = true }, token);
            Assert.Single(await db.MediaNfoExports.ToArrayAsync(token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => exports.FlushAsync(token));
            Assert.Equal(original, await File.ReadAllTextAsync(nfo, token)); Assert.False(File.Exists(nfo + ".bak"));
            if (commit) await outer.CommitAsync(token); else await outer.RollbackAsync(token);
        }
        db.ChangeTracker.Clear();
        var result = await exports.FlushAsync(token); Assert.Empty(result.Warnings);
        Assert.Equal(commit ? 1 : 0, result.ExportedCount); Assert.Empty(await db.MediaNfoExports.ToArrayAsync(token));
        if (commit)
        {
            var text = await File.ReadAllTextAsync(nfo, token);
            Assert.Contains("Changed", text); Assert.Contains("custom", text); Assert.Contains("keep", text);
            Assert.Equal(original, await File.ReadAllTextAsync(nfo + ".bak", token));
        }
        else Assert.Equal(original, await File.ReadAllTextAsync(nfo, token));
    }

    [Fact]
    public async Task Malformed_nfo_is_preserved_and_committed_request_retries_after_restart()
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("nfo-restart");
        var databasePath = Path.Combine(directory.Path, "koukei.db"); var nfo = Path.Combine(directory.Path, "movie.nfo");
        await using (var services = new ServiceCollection().AddKoukeiApplication(databasePath).BuildServiceProvider())
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
            var item = await scope.ServiceProvider.GetRequiredService<IMediaFileBus>().ImportFileFixtureAsync(new()
            {
                Media = new() { Name = "Original", Kind = Koukei.Application.Models.MediaLibraryItemKind.Video, Category = Koukei.Application.Models.MediaLibraryCategory.Movie },
                File = new() { Path = Path.Combine(directory.Path, "movie.mkv") }
            }, cancellationToken: token);
            var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); db.ChangeTracker.Clear();
            var store = scope.ServiceProvider.GetRequiredService<MetadataStore>();
            var revision = (await store.GetItemSnapshotAsync(item.Id, token))!.Revision;
            await store.ApplyItemMetadataAsync(new() { ItemId = item.Id, ExpectedRevision = revision,
                Name = MetadataValue<string?>.From("Changed"), RequestNfoExport = true }, token);
            await File.WriteAllTextAsync(nfo, "<broken", token);
            var failed = await scope.ServiceProvider.GetRequiredService<ILocalMetadataExportBus>().FlushAsync(token);
            Assert.Single(failed.Warnings); Assert.Equal(0, failed.ExportedCount);
            Assert.Equal("<broken", await File.ReadAllTextAsync(nfo, token)); Assert.False(File.Exists(nfo + ".bak"));
            Assert.Equal(1, (await db.MediaNfoExports.SingleAsync(token)).Attempts); db.ChangeTracker.Clear();
        }
        await File.WriteAllTextAsync(nfo, "<movie><title>Old</title><custom/></movie>", token);
        await using var restarted = new ServiceCollection().AddKoukeiApplication(databasePath).BuildServiceProvider();
        await using var resumed = restarted.CreateAsyncScope();
        await resumed.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var restored = await File.ReadAllTextAsync(nfo, token); Assert.Contains("Changed", restored); Assert.Contains("custom", restored);
        Assert.Empty(await resumed.ServiceProvider.GetRequiredService<KoukeiDbContext>().MediaNfoExports.ToArrayAsync(token));
    }
    [Fact]
    public async Task Published_export_with_failed_acknowledgement_retries_without_replacing_original_backup()
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("nfo-acknowledgement");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var item = await scope.ServiceProvider.GetRequiredService<IMediaFileBus>().ImportFileFixtureAsync(new()
        {
            Media = new() { Name = "Original", Kind = Koukei.Application.Models.MediaLibraryItemKind.Video, Category = Koukei.Application.Models.MediaLibraryCategory.Movie },
            File = new() { Path = Path.Combine(directory.Path, "movie.mkv") }
        }, cancellationToken: token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); db.ChangeTracker.Clear();
        var store = scope.ServiceProvider.GetRequiredService<MetadataStore>();
        var nfo = Path.Combine(directory.Path, "movie.nfo");
        const string original = "<movie><title>Original</title><custom value='keep'/></movie>";
        await File.WriteAllTextAsync(nfo, original, token);
        var revision = (await store.GetItemSnapshotAsync(item.Id, token))!.Revision;
        await store.ApplyItemMetadataAsync(new() { ItemId = item.Id, ExpectedRevision = revision,
            Name = MetadataValue<string?>.From("Changed"), RequestNfoExport = true }, token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectNfoAcknowledgement BEFORE DELETE ON MediaNfoExports BEGIN SELECT RAISE(ABORT, 'failure'); END", token);
        var exports = scope.ServiceProvider.GetRequiredService<ILocalMetadataExportBus>();
        Assert.Single((await exports.FlushAsync(token)).Warnings);
        Assert.Single(await db.MediaNfoExports.AsNoTracking().ToArrayAsync(token));
        var published = await File.ReadAllBytesAsync(nfo, token);
        Assert.Equal(original, await File.ReadAllTextAsync(nfo + ".bak", token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectNfoAcknowledgement", token);
        Assert.Empty((await exports.FlushAsync(token)).Warnings);
        Assert.Empty(await db.MediaNfoExports.AsNoTracking().ToArrayAsync(token));
        Assert.Equal(published, await File.ReadAllBytesAsync(nfo, token));
        Assert.Equal(original, await File.ReadAllTextAsync(nfo + ".bak", token));
    }
}
