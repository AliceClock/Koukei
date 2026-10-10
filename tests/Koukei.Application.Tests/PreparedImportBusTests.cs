using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class PreparedImportBusTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Frozen_import_batch_retries_without_early_notifications(bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("prepared-import-bus");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var changes = provider.GetRequiredService<MediaContentChangeNotifier>();
        var a = Path.Combine(temp.Path, "a.mkv"); var b = Path.Combine(temp.Path, "b.mkv");
        await File.WriteAllBytesAsync(a, [1, 2, 3], token);
        await File.WriteAllBytesAsync(b, [4, 5, 6], token);
        var originalA = await bus.ReadFileImportConfirmationAsync(a, cancellationToken: token);
        var originalB = await bus.ReadFileImportConfirmationAsync(b, cancellationToken: token);
        Assert.Null(originalA.FileId); Assert.Empty(await db.MediaFiles.ToListAsync(token));
        var streams = new List<MediaStreamProbeResult> { new() { Kind = MediaLibraryStreamKind.Video, StreamIndex = 0, Codec = "original" } };
        var input = new List<ConfirmedFileImport>
        {
            new() { Original = originalA, Request = Request(a, "First", streams) },
            new() { Original = originalB, Request = Request(b, "Second") }
        };
        using var prepared = await bus.PrepareFileImportsAsync(input, token); input.Clear(); streams.Clear();
        Assert.Equal(2, prepared.Paths.Count);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var prior = new MediaLibrary { Name = "Prior" }; db.Add(prior); await db.SaveChangesAsync(token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectSecondBusImport BEFORE INSERT ON MediaItems WHEN NEW.Name = 'Second' BEGIN SELECT RAISE(ABORT, 'second import'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => bus.CompletePreparedFileImportsAsync(prepared, token));
        Assert.Empty(await db.MediaFiles.ToListAsync(token)); Assert.Empty(await db.MediaItems.ToListAsync(token));
        Assert.Empty(await db.VersionParts.ToListAsync(token));
        Assert.Equal(0, changes.Revision); Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == prior.Id, token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectSecondBusImport", token);
        var result = await bus.CompletePreparedFileImportsAsync(prepared, token);
        Assert.Equal(new[] { "First", "Second" }, result.AddedItems.Select(x => x.Name));
        Assert.Equal("original", Assert.Single(await db.MediaStreams.ToListAsync(token)).Codec);
        Assert.Equal(borrow ? 0 : 1, changes.Revision);
        Assert.Equal(2, await db.VersionParts.CountAsync(token));
        Assert.Empty(await db.LibraryMemberships.ToListAsync(token));
        Assert.Equal(prior.Revision, await db.MediaLibraries.Where(x => x.Id == prior.Id).Select(x => x.Revision).SingleAsync(token));
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Empty(await db.MediaFiles.ToListAsync(token)); Assert.Empty(await db.MediaItems.ToListAsync(token));
            Assert.Empty(await db.VersionParts.ToListAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == prior.Id, token));
        }
        Assert.True(File.Exists(a)); Assert.True(File.Exists(b));
        prepared.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => bus.CompletePreparedFileImportsAsync(prepared, token));
    }

    [Fact]
    public async Task Original_is_required_before_images_and_skip_duplicate_does_not_read_missing_images()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("prepared-import-original");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var path = Path.Combine(temp.Path, "a.mkv"); var missing = Path.Combine(temp.Path, "missing.png");
        var original = await bus.ReadFileImportConfirmationAsync(path, cancellationToken: token);
        await scope.ServiceProvider.GetRequiredService<Koukei.Data.Services.MediaFileService>().UpsertAsync(new() { Path = path }, token);
        var withImage = new MediaImportRequest { Media = new() { Name = "Movie", Kind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.Movie },
            File = new() { Path = path }, ArtworkFiles = [new() { Path = missing }] };
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => bus.PrepareFileImportsAsync([new() { Original = original, Request = withImage }], token));
        var current = await bus.ReadFileImportConfirmationAsync(path, cancellationToken: token);
        using (var create = await bus.PrepareFileImportsAsync([new() { Original = current, Request = Request(path, "Curated") }], token))
            await bus.CompletePreparedFileImportsAsync(create, token);
        var currentRevision = provider.GetRequiredService<MediaContentChangeNotifier>().Revision;
        var duplicate = await bus.ReadFileImportConfirmationAsync(path, cancellationToken: token);
        using var skip = await bus.PrepareFileImportsAsync([new() { Original = duplicate, Request = withImage, DuplicatePolicy = FileImportDuplicatePolicy.Skip }], token);
        var skipped = await bus.CompletePreparedFileImportsAsync(skip, token);
        Assert.Empty(skipped.AddedItems); Assert.Equal(1, skipped.SkippedDuplicateCount);
        Assert.Equal(currentRevision, provider.GetRequiredService<MediaContentChangeNotifier>().Revision);
        Assert.Equal("Curated", await db.MediaItems.Select(x => x.Name).SingleAsync(token));
        await using var outer = await db.Database.BeginTransactionAsync(token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.PrepareFileImportsAsync([], token));
        var draft = new MediaLibrary { Name = "Draft" }; db.Add(draft);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.CompletePreparedFileImportsAsync(skip, token));
        Assert.Equal(EntityState.Added, db.Entry(draft).State);
    }

    [Fact]
    public async Task Database_binding_and_reuse_or_empty_import_do_not_notify()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("prepared-import-binding");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var other = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "other.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope(); await using var foreign = other.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        await foreign.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var foreignBus = foreign.ServiceProvider.GetRequiredService<IMediaFileBus>(); var path = Path.Combine(temp.Path, "a.mkv");
        var original = await bus.ReadFileImportConfirmationAsync(path, cancellationToken: token);
        using var prepared = await bus.PrepareFileImportsAsync([new() { Original = original, Request = Request(path, "Curated") }], token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => foreignBus.CompletePreparedFileImportsAsync(prepared, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => foreignBus.PrepareFileImportsAsync([new() { Original = original, Request = Request(path, "Wrong") }], token));
        var created = Assert.Single((await bus.CompletePreparedFileImportsAsync(prepared, token)).AddedItems);
        var before = provider.GetRequiredService<MediaContentChangeNotifier>().Revision;
        var current = await bus.ReadFileImportConfirmationAsync(path, cancellationToken: token);
        var request = new ConfirmedFileImport { Original = current, Request = Request(path, "Replacement"), DuplicatePolicy = FileImportDuplicatePolicy.Reuse };
        await Assert.ThrowsAsync<ArgumentException>(() => bus.PrepareFileImportsAsync([request, request], token));
        using var reuse = await bus.PrepareFileImportsAsync([request], token);
        var reused = Assert.Single((await bus.CompletePreparedFileImportsAsync(reuse, token)).AddedItems);
        Assert.Equal(created.Id, reused.Id); Assert.Equal("Curated", reused.Name);
        using var empty = await bus.PrepareFileImportsAsync([], token);
        Assert.Empty((await bus.CompletePreparedFileImportsAsync(empty, token)).AddedItems);
        Assert.Equal(before, provider.GetRequiredService<MediaContentChangeNotifier>().Revision);
        Assert.Single(await db.MediaItems.ToListAsync(token));
        Assert.Empty(await foreign.ServiceProvider.GetRequiredService<KoukeiDbContext>().MediaFiles.ToListAsync(token));
    }

    [Fact]
    public async Task Batch_rejects_conflicting_originals_for_one_path_and_single_requires_original()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("confirmed-import-cutover");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var path = Path.Combine(temp.Path, "a.mkv");
        var original = await bus.ReadFileImportConfirmationAsync(path, cancellationToken: token);
        await scope.ServiceProvider.GetRequiredService<Koukei.Data.Services.MediaFileService>().UpsertAsync(new() { Path = path }, token);
        var current = await bus.ReadFileImportConfirmationAsync(path, cancellationToken: token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => bus.ImportFileAsync(original, Request(path, "Stale"), cancellationToken: token));
        await Assert.ThrowsAsync<ArgumentException>(() => bus.ImportFilesAsync([
            new() { Original = original, Request = Request(path, "Old"), DuplicatePolicy = FileImportDuplicatePolicy.Skip },
            new() { Original = current, Request = Request(path, "New"), DuplicatePolicy = FileImportDuplicatePolicy.Skip }
        ], token));
        Assert.Empty(await db.MediaItems.ToListAsync(token)); Assert.Equal(0, provider.GetRequiredService<MediaContentChangeNotifier>().Revision);
        var methods = typeof(IMediaFileBus).GetMethods().Where(method => method.Name == nameof(IMediaFileBus.ImportFileAsync)).ToArray();
        Assert.Equal(typeof(FileImportConfirmation), Assert.Single(methods).GetParameters()[0].ParameterType);
        Assert.Equal(typeof(IReadOnlyList<ConfirmedFileImport>), typeof(IMediaFileBus).GetMethod(nameof(IMediaFileBus.ImportFilesAsync))!.GetParameters()[0].ParameterType);
        Assert.Equal(typeof(IReadOnlyList<ConfirmedFileImport>), typeof(IMediaLifecycleBus).GetMethod(nameof(IMediaLifecycleBus.ImportFilesAsync))!.GetParameters()[0].ParameterType);
    }

    private static MediaImportRequest Request(string path, string name, IReadOnlyList<MediaStreamProbeResult>? streams = null) => new()
    {
        Media = new() { Name = name, Kind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.Movie },
        File = new() { Path = path, FileSize = 123, Streams = streams ?? [] }
    };
}
