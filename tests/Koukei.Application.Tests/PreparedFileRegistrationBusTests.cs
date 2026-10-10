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

public sealed class PreparedFileRegistrationBusTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task Original_registration_retries_failure_and_notifies_only_own_actual_changes(bool sidecar, bool borrow)
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory("registration-boundary");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var changes = provider.GetRequiredService<MediaContentChangeNotifier>(); var notification = changes.Revision;
        var file = new MediaFile { Path = Path.Combine(temp.Path, "source.mkv") };
        var movie = new Movie { Name = "Movie", Versions = sidecar ? [Koukei.Data.Entities.MediaVersion.ForFile(file.Id)] : [] };
        db.Add(movie); if (sidecar) db.Add(file); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var path = Path.Combine(temp.Path, sidecar ? "subtitle.srt" : "new.mkv"); await File.WriteAllBytesAsync(path, [1, 2, 3], token);
        var role = sidecar ? Koukei.Application.Models.MediaFileRole.Subtitle : Koukei.Application.Models.MediaFileRole.Playable;
        var original = await bus.ReadFileRegistrationConfirmationAsync(movie.Id, movie.Revision, path, role, cancellationToken: token);
        Assert.Equal(sidecar ? file.Id : (Guid?)null, original.OwnerFileId);
        using var prepared = await bus.PrepareFileRegistrationAsync(original, token); File.Delete(path);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectRegistrationBus BEFORE UPDATE ON MediaItems BEGIN SELECT RAISE(ABORT, 'registration failure'); END", token);
        if (sidecar) await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => bus.CompletePreparedFileRegistrationAsync(prepared, token));
        else await Assert.ThrowsAsync<DbUpdateException>(() => bus.CompletePreparedFileRegistrationAsync(prepared, token));
        Assert.Equal(notification, changes.Revision); Assert.Equal(sidecar ? 1 : 0, await db.MediaFiles.CountAsync(token));
        Assert.Empty(await db.FileAttachments.ToArrayAsync(token)); Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectRegistrationBus", token);
        var saved = await bus.CompletePreparedFileRegistrationAsync(prepared, token);
        Assert.Equal(3, saved.FileSize); Assert.Equal(sidecar ? file.Id : (Guid?)null, saved.OwnerFileId);
        Assert.Equal(notification + (borrow ? 0 : 1), changes.Revision);
        var revision = await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token);
        Assert.Equal(original.ExpectedRevision + 1, revision);
        if (outer is null)
        {
            var repeat = await bus.ReadFileRegistrationConfirmationAsync(movie.Id, revision, path, role, cancellationToken: token);
            var again = await bus.RegisterFileAsync(repeat, token); Assert.Equal(saved.Id, again.Id);
            Assert.Equal(notification + 1, changes.Revision);
        }
        else
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Equal(sidecar ? 1 : 0, await db.MediaFiles.CountAsync(token)); Assert.Empty(await db.FileAttachments.ToArrayAsync(token));
            Assert.Equal(original.ExpectedRevision, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token)); Assert.Equal(notification, changes.Revision);
        }
    }

    [Fact]
    public async Task Public_registration_requires_original_version_and_rejects_changed_path_and_disposal()
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory("registration-confirmation");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var changes = provider.GetRequiredService<MediaContentChangeNotifier>(); var notification = changes.Revision;
        var movie = new Movie { Name = "Movie" }; db.Add(movie); await db.SaveChangesAsync(token);
        var path = Path.Combine(temp.Path, "new.mkv");
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => bus.ReadFileRegistrationConfirmationAsync(movie.Id, movie.Revision - 1, path, Koukei.Application.Models.MediaFileRole.Playable, cancellationToken: token));
        var original = await bus.ReadFileRegistrationConfirmationAsync(movie.Id, movie.Revision, path, Koukei.Application.Models.MediaFileRole.Playable, cancellationToken: token);
        using var prepared = await bus.PrepareFileRegistrationAsync(original, token);
        db.Add(new MediaFile { Path = path }); await db.SaveChangesAsync(token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => bus.CompletePreparedFileRegistrationAsync(prepared, token));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => bus.RegisterFileAsync(original, token));
        Assert.Empty(await db.VersionParts.ToArrayAsync(token)); Assert.Equal(notification, changes.Revision);
        prepared.Dispose(); await Assert.ThrowsAsync<ObjectDisposedException>(() => bus.CompletePreparedFileRegistrationAsync(prepared, token));
        var register = Assert.Single(typeof(IMediaFileBus).GetMethods().Where(x => x.Name == "RegisterFileAsync"));
        Assert.Equal(typeof(FileRegistrationConfirmation), register.GetParameters()[0].ParameterType);
        foreach (var type in new[] { typeof(FileRegistrationConfirmation), typeof(FileRegistrationPreparedWrite) })
        {
            Assert.Empty(type.GetConstructors());
            Assert.All(type.GetProperties(), property => Assert.DoesNotContain("Koukei.Data", property.PropertyType.ToString()));
        }
    }
}
