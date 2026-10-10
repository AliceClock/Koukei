using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class PreparedFileRegistrationTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task Registration_rolls_back_frozen_file_and_versions_then_retries_original(bool sidecar, bool borrow)
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context; var files = new MediaFileService(db);
        var source = new MediaFile { Path = temp.GetPath("source.mkv") };
        var movie = new Movie { Name = "Movie", Versions = sidecar ? [MediaVersion.ForFile(source.Id)] : [] };
        var shared = new Movie { Name = "Shared", Versions = sidecar ? [MediaVersion.ForFile(source.Id)] : [] };
        db.AddRange(movie, shared); if (sidecar) db.Add(source); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var path = temp.GetPath(sidecar ? "subtitle.srt" : "new.mkv"); await File.WriteAllBytesAsync(path, [1, 2, 3], token);
        var original = await files.ReadFileRegistrationConfirmationAsync(movie.Id, path, movie.Revision, new() { Role = sidecar ? MediaFileRole.Subtitle : MediaFileRole.Playable }, token);
        using var prepared = await files.PrepareFileRegistrationAsync(original, token); File.Delete(path);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectRegistration BEFORE UPDATE ON MediaItems BEGIN SELECT RAISE(ABORT, 'registration failure'); END", token);
        if (sidecar) await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => files.CompleteFileRegistrationAsync(prepared, token));
        else await Assert.ThrowsAsync<DbUpdateException>(() => files.CompleteFileRegistrationAsync(prepared, token));
        Assert.Equal(sidecar ? 1 : 0, await db.MediaFiles.CountAsync(token)); Assert.Empty(await db.FileAttachments.ToArrayAsync(token));
        Assert.Equal(movie.Revision, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction); Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectRegistration", token);
        var result = await files.CompleteFileRegistrationAsync(prepared, token); Assert.True(result.HasChanges); Assert.Equal(3, result.File.FileSize);
        Assert.Equal(movie.Revision + 1, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.Equal(shared.Revision + (sidecar ? 1 : 0), await db.MediaItems.Where(x => x.Id == shared.Id).Select(x => x.Revision).SingleAsync(token));
        if (!sidecar) Assert.Equal(result.File.Id, (await files.SelectPlaybackFileAsync(movie.Id, cancellationToken: token))!.Id);
        if (outer is null)
        {
            var revision = await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token);
            var repeat = await files.ReadFileRegistrationConfirmationAsync(movie.Id, path, revision, original.Options, token);
            using var same = await files.PrepareFileRegistrationAsync(repeat, token);
            Assert.False((await files.CompleteFileRegistrationAsync(same, token)).HasChanges);
        }
        else
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Equal(sidecar ? 1 : 0, await db.MediaFiles.CountAsync(token)); Assert.Empty(await db.FileAttachments.ToArrayAsync(token));
            Assert.Equal(movie.Revision, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
            if (!sidecar)
            {
                await outer.DisposeAsync();
                await using var retry = await db.Database.BeginTransactionAsync(token);
                var committed = await files.CompleteFileRegistrationAsync(prepared, token);
                await retry.CommitAsync(token);
                await retry.DisposeAsync();
                await using var persisted = new Koukei.Data.KoukeiDbContext(
                    new DbContextOptionsBuilder<Koukei.Data.KoukeiDbContext>()
                        .UseSqlite(db.Database.GetDbConnection()).Options);
                Assert.Equal(committed.File.Id, (await new MediaFileService(persisted).SelectPlaybackFileAsync(movie.Id, cancellationToken: token))!.Id);
            }
        }
    }

    [Theory]
    [InlineData("path")] [InlineData("owner")]
    public async Task Confirmed_path_absence_and_shared_owner_inventory_cannot_be_recaptured(string change)
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context; var files = new MediaFileService(db);
        var source = new MediaFile { Path = temp.GetPath("source.mkv") };
        var movie = new Movie { Name = "Movie", Versions = [MediaVersion.ForFile(source.Id)] }; db.AddRange(source, movie); await db.SaveChangesAsync(token);
        var path = temp.GetPath("new.srt"); var original = await files.ReadFileRegistrationConfirmationAsync(movie.Id, path, movie.Revision, new() { Role = MediaFileRole.Subtitle }, token);
        using var prepared = await files.PrepareFileRegistrationAsync(original, token);
        if (change == "path") { db.Add(new MediaFile { Path = path }); await db.SaveChangesAsync(token); }
        else await db.MediaFiles.Where(x => x.Id == source.Id).ExecuteUpdateAsync(x => x.SetProperty(f => f.ContentRevision, f => f.ContentRevision + 1), token);
        var count = await db.MediaFiles.CountAsync(token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => files.CompleteFileRegistrationAsync(prepared, token));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => files.PrepareFileRegistrationAsync(original, token));
        Assert.Equal(count, await db.MediaFiles.CountAsync(token)); Assert.Empty(await db.FileAttachments.ToArrayAsync(token));
    }

    [Fact]
    public async Task Registration_requires_original_revision_and_rejects_drafts_outer_preparation_foreign_and_disposed_requests()
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context; var files = new MediaFileService(db);
        var movie = new Movie { Name = "Movie" }; db.Add(movie); await db.SaveChangesAsync(token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => files.ReadFileRegistrationConfirmationAsync(movie.Id, temp.GetPath("new.mkv"), movie.Revision - 1, new(), token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => files.ReadFileRegistrationConfirmationAsync(
            movie.Id, temp.GetPath("new.mkv"), movie.Revision, new() { PartIndex = -1 }, token));
        Assert.False(db.HasPendingChanges);
        Assert.Empty(await db.MediaFiles.ToArrayAsync(token));
        Assert.Equal(movie.Revision, await db.MediaItems.Select(x => x.Revision).SingleAsync(token));
        var original = await files.ReadFileRegistrationConfirmationAsync(movie.Id, temp.GetPath("new.mkv"), movie.Revision, new(), token);
        using var prepared = await files.PrepareFileRegistrationAsync(original, token);
        await using (var outer = await db.Database.BeginTransactionAsync(token))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => files.PrepareFileRegistrationAsync(original, token)); await outer.RollbackAsync(token);
        }
        db.Add(new MediaLibrary { Name = "Draft" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => files.CompleteFileRegistrationAsync(prepared, token)); Assert.True(db.HasPendingChanges); db.ChangeTracker.Clear();
        await using var foreign = await TestDatabase.CreateAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new MediaFileService(foreign.Context).CompleteFileRegistrationAsync(prepared, token));
        Assert.Empty(await foreign.Context.MediaFiles.ToArrayAsync(token));
        prepared.Dispose(); await Assert.ThrowsAsync<ObjectDisposedException>(() => files.CompleteFileRegistrationAsync(prepared, token));
        Assert.Empty(await db.MediaFiles.ToArrayAsync(token));
    }
}
