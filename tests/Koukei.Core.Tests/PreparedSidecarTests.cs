using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class PreparedSidecarTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Frozen_facts_and_shared_versions_survive_late_failure_and_original_retry(bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory(); await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var file = new MediaFile { Path = temp.GetPath("movie.mkv") };
        var a = new Movie { Name = "A", Versions = [MediaVersion.ForFile(file.Id)] };
        var b = new Movie { Name = "B", Versions = [MediaVersion.ForFile(file.Id)] };
        db.AddRange(file, a, b); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var store = new FileAttachmentStore(db); var original = await store.ReadAsync(file.Id, token);
        var revisions = original.MediaRevisions.ToDictionary(x => x.Key, x => x.Value);
        var path = temp.GetPath("subtitle.srt"); await File.WriteAllBytesAsync(path, [1, 2, 3], token);
        using var prepared = await store.PrepareSidecarAsync(original with { MediaRevisions = revisions }, MediaFileRole.Subtitle, path, true, token);
        revisions.Clear(); File.Delete(path);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectSidecar BEFORE UPDATE ON MediaItems BEGIN SELECT RAISE(ABORT, 'sidecar failure'); END", token);
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => store.CompleteSidecarAsync(prepared, token));
        Assert.Empty(await db.FileAttachments.ToArrayAsync(token)); Assert.Equal(1, await db.MediaFiles.CountAsync(token));
        Assert.Equal(original.MediaRevisions.OrderBy(x => x.Key), (await store.ReadAsync(file.Id, token)).MediaRevisions.OrderBy(x => x.Key));
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token)); Assert.False(db.HasPendingChanges);
        Assert.Same(outer, db.Database.CurrentTransaction);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectSidecar", token);
        var result = await store.CompleteSidecarAsync(prepared, token); Assert.True(result.HasChanges);
        var saved = await db.MediaFiles.SingleAsync(x => x.Id == result.FileId, token); Assert.Equal(3, saved.FileSize);
        var state = await store.ReadAsync(file.Id, token);
        Assert.All(original.MediaRevisions, x => Assert.Equal(x.Value + 1, state.MediaRevisions[x.Key]));
        Assert.Equal(result.FileId, Assert.Single(state.Attachments).AttachmentFileId);
        if (outer is null)
        {
            using var same = await store.PrepareSidecarAsync(state, MediaFileRole.Subtitle, path, true, token);
            Assert.False((await store.CompleteSidecarAsync(same, token)).HasChanges);
        }
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Empty(await db.FileAttachments.ToArrayAsync(token)); Assert.Equal(1, await db.MediaFiles.CountAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
            Assert.Equal(original.MediaRevisions.OrderBy(x => x.Key), (await store.ReadAsync(file.Id, token)).MediaRevisions.OrderBy(x => x.Key));
        }
    }

    [Theory]
    [InlineData("owner")] [InlineData("path")]
    public async Task Changed_inventory_or_owner_rejects_prepared_write_before_registration(string change)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory(); await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Movie" }.WithMediaFile(temp.GetPath("movie.mkv")); db.Add(movie); await db.SaveChangesAsync(token);
        var owner = movie.GetDefaultFileId()!.Value; var store = new FileAttachmentStore(db); var original = await store.ReadAsync(owner, token);
        var path = temp.GetPath("new.srt"); using var prepared = await store.PrepareSidecarAsync(original, MediaFileRole.Subtitle, path, true, token);
        if (change == "owner") await db.MediaFiles.Where(x => x.Id == owner).ExecuteUpdateAsync(x => x.SetProperty(f => f.ContentRevision, f => f.ContentRevision + 1), token);
        else { db.Add(new MediaFile { Path = path }); await db.SaveChangesAsync(token); }
        var count = await db.MediaFiles.CountAsync(token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.CompleteSidecarAsync(prepared, token));
        Assert.Empty(await db.FileAttachments.ToArrayAsync(token)); Assert.Equal(count, await db.MediaFiles.CountAsync(token));
        Assert.Equal(original.MediaRevisions[movie.Id], await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.CompleteSidecarAsync(prepared, token));
    }

    [Fact]
    public async Task Preparation_guards_outer_transactions_and_drafts_and_commit_rejects_foreign_or_disposed_values()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory(); await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Movie" }.WithMediaFile(temp.GetPath("movie.mkv")); db.Add(movie); await db.SaveChangesAsync(token);
        var store = new FileAttachmentStore(db); var state = await store.ReadAsync(movie.GetDefaultFileId()!.Value, token);
        using var prepared = await store.PrepareSidecarAsync(state, MediaFileRole.Lyrics, temp.GetPath("lyrics.lrc"), true, token);
        await using (var outer = await db.Database.BeginTransactionAsync(token))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.PrepareSidecarAsync(state, MediaFileRole.Lyrics, null, true, token));
            await outer.RollbackAsync(token);
        }
        db.Add(new MediaLibrary { Name = "Draft" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.PrepareSidecarAsync(state, MediaFileRole.Lyrics, null, true, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CompleteSidecarAsync(prepared, token));
        Assert.True(db.HasPendingChanges); db.ChangeTracker.Clear();
        await using var foreign = await TestDatabase.CreateAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new FileAttachmentStore(foreign.Context).CompleteSidecarAsync(prepared, token));
        Assert.Empty(await foreign.Context.MediaFiles.ToArrayAsync(token));
        prepared.Dispose(); await Assert.ThrowsAsync<ObjectDisposedException>(() => store.CompleteSidecarAsync(prepared, token));
        Assert.Empty(await db.FileAttachments.ToArrayAsync(token));
    }
}
