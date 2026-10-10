using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class PreparedSidecarBusTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Prepared_sidecar_retries_shared_owner_failure_and_notifies_only_actual_own_commit(bool borrow)
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory("prepared-sidecar");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var changes = provider.GetRequiredService<MediaContentChangeNotifier>(); var beforeNotification = changes.Revision;
        var source = new MediaFile { Path = Path.Combine(temp.Path, "movie.mkv") };
        var a = new Movie { Name = "A", Versions = [Koukei.Data.Entities.MediaVersion.ForFile(source.Id)] };
        var b = new Movie { Name = "B", Versions = [Koukei.Data.Entities.MediaVersion.ForFile(source.Id)] };
        db.AddRange(source, a, b); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var original = await bus.GetAttachmentEditStateAsync(source.Id, token);
        var path = Path.Combine(temp.Path, "movie.srt"); await File.WriteAllBytesAsync(path, [1, 2, 3], token);
        using var prepared = await bus.PrepareSidecarAsync(original, Koukei.Application.Models.MediaFileRole.Subtitle, path, token);
        File.Delete(path);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectSidecarBus BEFORE UPDATE ON MediaItems BEGIN SELECT RAISE(ABORT, 'sidecar failure'); END", token);
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => bus.CompletePreparedSidecarAsync(prepared, token));
        Assert.Equal(beforeNotification, changes.Revision); Assert.Empty(await db.FileAttachments.ToArrayAsync(token));
        Assert.Equal(1, await db.MediaFiles.CountAsync(token)); Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectSidecarBus", token);
        await bus.CompletePreparedSidecarAsync(prepared, token);
        Assert.Equal(beforeNotification + (borrow ? 0 : 1), changes.Revision);
        var attachment = await db.FileAttachments.SingleAsync(token); Assert.Equal(source.Id, attachment.OwnerFileId);
        Assert.Equal(3, await db.MediaFiles.Where(x => x.Id == attachment.AttachmentFileId).Select(x => x.FileSize).SingleAsync(token));
        var saved = await bus.GetAttachmentEditStateAsync(source.Id, token);
        Assert.All(original.ExpectedRevisions, x => Assert.Equal(x.Value + 1, saved.ExpectedRevisions[x.Key]));
        if (outer is null)
        {
            var notification = changes.Revision;
            await bus.SetSidecarAsync(saved, Koukei.Application.Models.MediaFileRole.Subtitle, path, token);
            Assert.Equal(notification, changes.Revision);
            var clear = await bus.GetAttachmentEditStateAsync(source.Id, token);
            await bus.SetSidecarAsync(clear, Koukei.Application.Models.MediaFileRole.Subtitle, null, token);
            Assert.Equal(notification + 1, changes.Revision);
            var empty = await bus.GetAttachmentEditStateAsync(source.Id, token);
            await bus.SetSidecarAsync(empty, Koukei.Application.Models.MediaFileRole.Subtitle, null, token);
            Assert.Equal(notification + 1, changes.Revision);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => bus.SetSidecarAsync(saved, Koukei.Application.Models.MediaFileRole.Subtitle, null, token));
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Empty(await db.FileAttachments.ToArrayAsync(token)); Assert.Equal(1, await db.MediaFiles.CountAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token)); Assert.Equal(beforeNotification, changes.Revision);
        }
    }

    [Fact]
    public async Task Original_file_revision_and_prepared_path_identity_are_checked_without_public_data_types()
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory("sidecar-confirmation");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var changes = provider.GetRequiredService<MediaContentChangeNotifier>(); var before = changes.Revision;
        var file = new MediaFile { Path = Path.Combine(temp.Path, "source.mkv") };
        var movie = new Movie { Name = "Movie", Versions = [Koukei.Data.Entities.MediaVersion.ForFile(file.Id)] };
        db.AddRange(file, movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var original = await bus.GetAttachmentEditStateAsync(file.Id, token);
        await db.MediaFiles.Where(x => x.Id == file.Id).ExecuteUpdateAsync(x => x.SetProperty(f => f.ContentRevision, f => f.ContentRevision + 1), token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => bus.PrepareSidecarAsync(original, Koukei.Application.Models.MediaFileRole.Lyrics, Path.Combine(temp.Path, "unused.lrc"), token));
        var current = await bus.GetAttachmentEditStateAsync(file.Id, token); var path = Path.Combine(temp.Path, "late.lrc");
        using var prepared = await bus.PrepareSidecarAsync(current, Koukei.Application.Models.MediaFileRole.Lyrics, path, token);
        db.Add(new MediaFile { Path = path }); await db.SaveChangesAsync(token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => bus.CompletePreparedSidecarAsync(prepared, token));
        Assert.Empty(await db.FileAttachments.ToArrayAsync(token)); Assert.Equal(before, changes.Revision);
        prepared.Dispose(); await Assert.ThrowsAsync<ObjectDisposedException>(() => bus.CompletePreparedSidecarAsync(prepared, token));
        foreach (var type in new[] { typeof(FileAttachmentEditState), typeof(SidecarPreparedWrite) })
        {
            Assert.Empty(type.GetConstructors());
            Assert.All(type.GetProperties(), p => Assert.DoesNotContain("Koukei.Data", p.PropertyType.ToString()));
        }
    }
}
