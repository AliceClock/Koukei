using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class PreparedProbeWriteTests
{
    [Fact]
    public async Task Formal_probe_requires_current_asset_store_and_an_active_lease()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("primary/db.sqlite"));
        await using var foreign = SqliteTestDatabase.CreateContext(temp.GetPath("foreign/db.sqlite"));
        await db.Database.MigrateAsync(token); await foreign.Database.MigrateAsync(token);
        var files = new MediaFileService(db);
        var source = await files.UpsertAsync(new() { Path = temp.GetPath("movie.mkv") }, token);
        var original = await files.ReadProbeConfirmationAsync(new(source.Id), token);
        MediaProbeRequest Request(PreparedArtworkAsset asset) => new()
        {
            Media = new() { Kind = MediaItemKind.Movie, Name = "Movie" }, File = new() { Path = source.Path },
            ArtworkFiles = [new() { Path = asset.AbsolutePath!, ImageType = LinkedImageType.Primary, PreparedAsset = asset }]
        };
        var foreignStore = new ArtworkAssetStore(foreign);
        Directory.CreateDirectory(foreignStore.Root);
        var foreignImage = Path.Combine(foreignStore.Root, "image.png"); await File.WriteAllBytesAsync(foreignImage, [1, 2, 3], token);
        using var foreignAsset = await foreignStore.PrepareAsync(foreignImage, "image/png", null, null, token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => files.PrepareConfirmedProbeAsync(original, Request(foreignAsset), token: token));
        var store = new ArtworkAssetStore(db); Directory.CreateDirectory(store.Root);
        var image = Path.Combine(store.Root, "image.png"); await File.WriteAllBytesAsync(image, [1, 2, 3], token);
        using var asset = await store.PrepareAsync(image, "image/png", null, null, token);
        asset.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => files.PrepareConfirmedProbeAsync(original, Request(asset), token: token));
        Assert.Empty(await db.MediaItems.ToArrayAsync(token)); Assert.Empty(await db.ArtworkAssets.ToArrayAsync(token));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Frozen_probe_retries_entire_write_and_preserves_outer_work(bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("prepared.db"));
        await db.Database.MigrateAsync(token);
        var files = new MediaFileService(db);
        var source = await files.UpsertAsync(new() { Path = temp.GetPath("movie.mkv") }, token);
        var cache = temp.GetPath("derived.png"); await File.WriteAllBytesAsync(cache, [1, 2, 3], token);
        var streamInputs = new List<MediaStreamProbeResult> { new() { Type = MediaStreamType.Video, StreamIndex = 0, Codec = "original" } };
        var attachmentInputs = new List<MediaAttachmentFileProbeResult> { new() { Path = temp.GetPath("original.srt"), Role = MediaFileRole.Subtitle, FileSize = 12 } };
        var imageInputs = new List<MediaArtworkFileProbeResult> { new() { Path = cache, IsDerived = true, ImageType = LinkedImageType.Thumb } };
        var id = Guid.NewGuid();
        var original = await files.ReadProbeConfirmationAsync(new(source.Id, id), token);
        var request = new MediaProbeRequest
        {
            MediaItemId = id, Media = new() { Kind = MediaItemKind.Movie, Name = "Frozen" },
            File = new() { Path = source.Path, Container = "original", Streams = streamInputs, Attachments = attachmentInputs },
            ArtworkFiles = imageInputs
        };
        using var prepared = await files.PrepareConfirmedProbeAsync(original, request, token: token);
        streamInputs[0] = new() { Type = MediaStreamType.Video, StreamIndex = 0, Codec = "changed" };
        attachmentInputs.Clear(); imageInputs.Clear(); File.Delete(cache);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectPreparedProbe BEFORE INSERT ON LinkedImages BEGIN SELECT RAISE(ABORT, 'late probe fault'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => files.CompletePreparedProbeAsync(prepared, token));
        Assert.Empty(await db.MediaItems.ToArrayAsync(token)); Assert.Empty(await db.MediaStreams.ToArrayAsync(token));
        Assert.Empty(await db.FileAttachments.ToArrayAsync(token)); Assert.Empty(await db.LinkedImages.ToArrayAsync(token));
        Assert.Equal(source.Id, (await db.MediaFiles.SingleAsync(token)).Id);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectPreparedProbe", token);
        var saved = await files.CompletePreparedProbeAsync(prepared, token);
        Assert.Equal(id, saved.Id); Assert.Equal("Frozen", saved.Name);
        Assert.Equal("original", await db.MediaFiles.Where(x => x.Id == source.Id).Select(x => x.Container).SingleAsync(token));
        Assert.Equal(3, await db.MediaFiles.CountAsync(token));
        Assert.Equal("original", (await db.MediaStreams.SingleAsync(token)).Codec);
        Assert.Single(await db.FileAttachments.ToArrayAsync(token));
        Assert.Equal(3, (await db.LinkedImages.Include(x => x.MediaFile).SingleAsync(token)).MediaFile!.FileSize);
        Assert.False(db.HasPendingChanges);
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Empty(await db.MediaItems.ToArrayAsync(token));
            Assert.Empty(await db.FileAttachments.ToArrayAsync(token));
            Assert.Equal(source.Id, (await db.MediaFiles.SingleAsync(token)).Id);
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Stale_original_is_rejected_before_prepare_and_stale_new_inventory_before_commit(bool changeSource)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var files = new MediaFileService(db);
        var source = await files.UpsertAsync(new() { Path = temp.GetPath("movie.mkv") }, token);
        var attachment = temp.GetPath("new.srt");
        var request = new MediaProbeRequest { Media = new() { Kind = MediaItemKind.Movie, Name = "Movie" },
            File = new() { Path = source.Path, Attachments = [new() { Path = attachment, Role = MediaFileRole.Subtitle }] } };
        var original = await files.ReadProbeConfirmationAsync(new(source.Id), token);
        using var prepared = await files.PrepareConfirmedProbeAsync(original, request, token: token);
        if (changeSource) await files.UpsertAsync(new() { Id = source.Id, Path = source.Path, FileSize = 99 }, token);
        else await files.UpsertAsync(new() { Path = attachment, FileSize = 99 }, token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => files.CompletePreparedProbeAsync(prepared, token));
        Assert.Empty(await db.MediaItems.ToArrayAsync(token)); Assert.False(db.HasPendingChanges);
        if (changeSource)
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => files.PrepareConfirmedProbeAsync(original, request, token: token));
    }

    [Fact]
    public async Task Prepared_probe_rejects_foreign_database_disposal_outer_prepare_and_pending_draft()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        await using var foreign = await TestDatabase.CreateAsync();
        var db = database.Context; var files = new MediaFileService(db);
        var source = await files.UpsertAsync(new() { Path = temp.GetPath("movie.mkv") }, token);
        var original = await files.ReadProbeConfirmationAsync(new(source.Id), token);
        var request = new MediaProbeRequest { Media = new() { Kind = MediaItemKind.Movie, Name = "Movie" }, File = new() { Path = source.Path } };
        using var prepared = await files.PrepareConfirmedProbeAsync(original, request, token: token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new MediaFileService(foreign.Context).CompletePreparedProbeAsync(prepared, token));
        await using (var outer = await db.Database.BeginTransactionAsync(token))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => files.PrepareConfirmedProbeAsync(original, request, token: token));
            Assert.Same(outer, db.Database.CurrentTransaction);
        }
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        await Assert.ThrowsAsync<InvalidOperationException>(() => files.CompletePreparedProbeAsync(prepared, token));
        Assert.Equal(EntityState.Added, db.Entry(draft).State); db.ChangeTracker.Clear();
        prepared.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => files.CompletePreparedProbeAsync(prepared, token));
        Assert.Empty(await db.MediaItems.ToArrayAsync(token));
    }
}
