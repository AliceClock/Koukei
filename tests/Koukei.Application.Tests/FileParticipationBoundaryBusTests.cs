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

public sealed class FileParticipationBoundaryBusTests
{
    [Theory]
    [InlineData("attach", false)] [InlineData("attach", true)]
    [InlineData("detach", false)] [InlineData("detach", true)]
    [InlineData("part", false)] [InlineData("part", true)]
    [InlineData("default", false)] [InlineData("default", true)]
    public async Task Participation_failure_rolls_back_and_retry_notifies_only_own_commit(string operation, bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("file-participation-boundary");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var changes = provider.GetRequiredService<MediaContentChangeNotifier>();
        var a = new MediaFile { Path = Path.Combine(temp.Path, "a.mkv") };
        var b = new MediaFile { Path = Path.Combine(temp.Path, "b.mkv") };
        var c = new MediaFile { Path = Path.Combine(temp.Path, "c.mkv") };
        var first = MediaVersion.ForFile(a.Id); var second = MediaVersion.ForFile(b.Id, false);
        var partId = first.Parts.Single().Id;
        var movie = new Movie { Name = "Movie", Versions = [first, second] };
        db.AddRange(a, b, c, movie); await db.SaveChangesAsync(token); var before = movie.Revision;
        db.ChangeTracker.Clear();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectParticipationRevision BEFORE UPDATE ON MediaItems BEGIN SELECT RAISE(ABORT, 'participation failure'); END", token);
        Func<long, Task> perform = operation switch
        {
            "attach" => revision => bus.AttachFileAsync(movie.Id, c.Id, revision, new() { VersionId = second.Id }, token),
            "detach" => revision => bus.DetachFileAsync(movie.Id, a.Id, revision, token),
            "part" => revision => bus.DetachVersionPartAsync(movie.Id, a.Id, partId, revision, token),
            _ => revision => bus.SetDefaultVersionAsync(movie.Id, second.Id, revision, token)
        };
        await Assert.ThrowsAsync<DbUpdateException>(() => perform(before));
        Assert.Equal(before, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.Equal(2, await db.VersionParts.CountAsync(token));
        Assert.Equal(first.Id, await db.MediaVersions.Where(x => x.ItemId == movie.Id && x.IsDefault).Select(x => x.Id).SingleAsync(token));
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction); Assert.Equal(0, changes.Revision);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectParticipationRevision", token);
        long? returnedRevision = null;
        if (operation == "default") returnedRevision = await bus.SetDefaultVersionAsync(movie.Id, second.Id, before, token);
        else await perform(before);
        var saved = await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token);
        Assert.True(saved > before); Assert.Equal(borrow ? 0 : 1, changes.Revision);
        if (operation == "default")
        {
            Assert.Equal(before + 1, returnedRevision);
            Assert.Equal(saved, returnedRevision);
            var detail = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(movie.Id, token);
            Assert.Equal(saved, detail!.Revision);
            await Assert.ThrowsAsync<MediaVersionConflictException>(() => bus.SetDefaultVersionAsync(movie.Id, second.Id, before, token));
            Assert.Equal(borrow ? 0 : 1, changes.Revision);
        }
        Assert.Equal(operation == "attach" ? 3 : operation == "default" ? 2 : 1, await db.VersionParts.CountAsync(token));
        Assert.False(db.HasPendingChanges);
        if (operation is "attach" or "default")
        {
            await perform(saved);
            Assert.Equal(saved, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token));
            Assert.Equal(borrow ? 0 : 1, changes.Revision);
        }
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Equal(before, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token));
            Assert.Equal(2, await db.VersionParts.CountAsync(token));
            Assert.Equal(first.Id, await db.MediaVersions.Where(x => x.ItemId == movie.Id && x.IsDefault).Select(x => x.Id).SingleAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token)); Assert.Equal(0, changes.Revision);
        }
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task Document_or_shared_sidecar_attach_is_atomic_idempotent_and_outer_notification_free(bool sidecar, bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("file-participation-sidecar");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var changes = provider.GetRequiredService<MediaContentChangeNotifier>();
        var file = new MediaFile { Path = Path.Combine(temp.Path, "sidecar.nfo") };
        var owner = new MediaFile { Path = Path.Combine(temp.Path, "owner.mkv") };
        var movie = new Movie { Name = "Movie" }; var shared = new Movie { Name = "Shared" };
        if (sidecar) { movie.SetDefaultFileId(owner.Id); shared.SetDefaultFileId(owner.Id); }
        db.AddRange(file, owner, movie, shared); await db.SaveChangesAsync(token);
        var before = movie.Revision; var sharedBefore = shared.Revision; db.ChangeTracker.Clear();
        var options = new MediaFileAttachOptions { Role = MediaFileRole.Metadata, OwnerFileId = sidecar ? owner.Id : null };
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectSidecarRevision BEFORE UPDATE ON MediaItems BEGIN SELECT RAISE(ABORT, 'sidecar failure'); END", token);
        if (sidecar)
            await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => bus.AttachFileAsync(movie.Id, file.Id, before, options, token));
        else
            await Assert.ThrowsAsync<DbUpdateException>(() => bus.AttachFileAsync(movie.Id, file.Id, before, options, token));
        Assert.Empty(await db.FileAttachments.ToListAsync(token)); Assert.Empty(await db.MediaMetadataDocuments.ToListAsync(token));
        Assert.Equal(before, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.Equal(sharedBefore, await db.MediaItems.Where(x => x.Id == shared.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.False(db.HasPendingChanges); Assert.Equal(0, changes.Revision); Assert.Same(outer, db.Database.CurrentTransaction);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectSidecarRevision", token);
        await bus.AttachFileAsync(movie.Id, file.Id, before, options, token);
        var saved = await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token);
        Assert.True(saved > before);
        var sharedSaved = await db.MediaItems.Where(x => x.Id == shared.Id).Select(x => x.Revision).SingleAsync(token);
        Assert.Equal(sidecar ? sharedBefore + 1 : sharedBefore, sharedSaved);
        await bus.AttachFileAsync(movie.Id, file.Id, saved, options, token);
        Assert.Equal(saved, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.Equal(borrow ? 0 : 1, changes.Revision);
        Assert.Equal(sidecar ? 1 : 0, await db.FileAttachments.CountAsync(token));
        Assert.Equal(sidecar ? 0 : 1, await db.MediaMetadataDocuments.CountAsync(token));
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Empty(await db.FileAttachments.ToListAsync(token)); Assert.Empty(await db.MediaMetadataDocuments.ToListAsync(token));
            Assert.Equal(before, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token));
            Assert.Equal(sharedBefore, await db.MediaItems.Where(x => x.Id == shared.Id).Select(x => x.Revision).SingleAsync(token));
        }
    }

    [Fact]
    public async Task Attach_preserves_drafts_and_rejects_stale_revision_without_notifications()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("file-participation-draft");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var file = new MediaFile { Path = Path.Combine(temp.Path, "file.mkv") }; var movie = new Movie { Name = "Movie" };
        db.AddRange(file, movie); await db.SaveChangesAsync(token); var before = movie.Revision; db.ChangeTracker.Clear();
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.AttachFileAsync(movie.Id, file.Id, before, token));
        Assert.Equal(EntityState.Added, db.Entry(draft).State); db.ChangeTracker.Clear();
        var changed = await db.MediaItems.SingleAsync(x => x.Id == movie.Id, token); changed.Name = "Changed";
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => bus.AttachFileAsync(movie.Id, file.Id, before, token));
        Assert.Empty(await db.VersionParts.ToListAsync(token)); Assert.False(db.HasPendingChanges);
        Assert.Equal(0, provider.GetRequiredService<MediaContentChangeNotifier>().Revision);
    }
}
