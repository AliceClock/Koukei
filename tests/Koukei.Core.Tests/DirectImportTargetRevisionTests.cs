using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class DirectImportTargetRevisionTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task Explicit_target_without_library_requires_current_revision_and_preserves_outer_work(bool version, bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory();
        var target = new Movie { Name = "Target" }; db.Add(target); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var expected = target.Revision;
        var store = new MediaImportService(db);
        DirectMediaImportRequest Request(long? revision) => new()
        {
            ExistingMediaItemId = target.Id, ExpectedItemRevision = revision,
            DuplicateResolution = version ? MediaImportDuplicateResolution.AttachAsVersion : MediaImportDuplicateResolution.UseExisting,
            Probe = new() { Media = new() { Name = "New version", Kind = MediaItemKind.Movie },
                File = new() { Path = directory.GetPath("movie.mkv"), Extension = ".mkv" } }
        };
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior work" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        async Task AssertRejected(long? revision, string error)
        {
            var result = await store.CommitPreparedAsync(Request(revision));
            Assert.Equal(DirectMediaImportCommitStatus.Failed, result.Status); Assert.Equal(error, result.ErrorCode);
            Assert.False(result.HasChanges); Assert.Empty(db.ChangeTracker.Entries());
            Assert.Same(outer, db.Database.CurrentTransaction);
            Assert.Empty(await db.MediaFiles.ToArrayAsync()); Assert.Empty(await db.VersionParts.ToArrayAsync());
            Assert.Empty(await db.LibraryMemberships.ToArrayAsync());
            Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        }
        await AssertRejected(null, "duplicate.target-conflict");
        await db.MediaItems.Where(x => x.Id == target.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1));
        await AssertRejected(expected, "duplicate.target-conflict");
        var fresh = await db.MediaItems.Where(x => x.Id == target.Id).Select(x => x.Revision).SingleAsync();
        var success = await store.CommitPreparedAsync(Request(fresh));
        Assert.Equal(version ? DirectMediaImportCommitStatus.Imported : DirectMediaImportCommitStatus.Existing, success.Status);
        Assert.Equal(target.Id, success.MediaItemId); Assert.Equal(version, success.HasChanges);
        Assert.Equal(version ? 1 : 0, await db.MediaFiles.CountAsync());
        Assert.Empty(await db.LibraryMemberships.ToArrayAsync());
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
            Assert.Equal(expected, await db.MediaItems.Where(x => x.Id == target.Id).Select(x => x.Revision).SingleAsync());
            Assert.Empty(await db.MediaFiles.ToArrayAsync()); Assert.Empty(await db.MediaVersions.ToArrayAsync());
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Version_save_failure_without_library_rolls_back_and_same_request_retries(bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory();
        var target = new Movie { Name = "Target" }; db.Add(target); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var request = new DirectMediaImportRequest
        {
            ExistingMediaItemId = target.Id, ExpectedItemRevision = target.Revision,
            DuplicateResolution = MediaImportDuplicateResolution.AttachAsVersion,
            Probe = new() { Media = new() { Name = "Version", Kind = MediaItemKind.Movie },
                File = new() { Path = directory.GetPath("movie.mkv"), Extension = ".mkv" } }
        };
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior work" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectVersion BEFORE INSERT ON MediaVersions BEGIN SELECT RAISE(ABORT, 'failure'); END");
        var store = new MediaImportService(db);
        await Assert.ThrowsAsync<DbUpdateException>(() => store.CommitPreparedAsync(request));
        Assert.Equal(target.Revision, await db.MediaItems.Select(x => x.Revision).SingleAsync());
        Assert.Empty(await db.MediaFiles.ToArrayAsync()); Assert.Empty(await db.MediaVersions.ToArrayAsync());
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id)); Assert.Same(outer, db.Database.CurrentTransaction);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectVersion");
        var result = await store.CommitPreparedAsync(request); Assert.True(result.HasChanges);
        Assert.Equal(DirectMediaImportCommitStatus.Imported, result.Status);
        Assert.True(await db.MediaItems.Select(x => x.Revision).SingleAsync() > target.Revision);
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
            Assert.Equal(target.Revision, await db.MediaItems.Select(x => x.Revision).SingleAsync());
            Assert.Empty(await db.MediaFiles.ToArrayAsync()); Assert.Empty(await db.MediaVersions.ToArrayAsync());
        }
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task Deleted_explicit_target_without_library_never_creates_a_replacement(bool version, bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory();
        var target = new Movie { Name = "Same" }; db.Add(target); await db.SaveChangesAsync();
        var expected = target.Revision;
        db.Remove(target); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var replacement = new Movie { Name = "Same" }; db.Add(replacement); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var result = await new MediaImportService(db).CommitPreparedAsync(new()
        {
            ExistingMediaItemId = target.Id, ExpectedItemRevision = expected,
            DuplicateResolution = version ? MediaImportDuplicateResolution.AttachAsVersion : MediaImportDuplicateResolution.UseExisting,
            Probe = new() { Media = new() { Name = "Same", Kind = MediaItemKind.Movie },
                File = new() { Path = directory.GetPath("movie.mkv"), Extension = ".mkv" } }
        });
        Assert.Equal(DirectMediaImportCommitStatus.Failed, result.Status); Assert.Equal("duplicate.target-missing", result.ErrorCode);
        Assert.False(result.HasChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.Equal(replacement.Id, (await db.MediaItems.SingleAsync()).Id);
        Assert.Empty(await db.MediaFiles.ToArrayAsync()); Assert.Empty(await db.MediaVersions.ToArrayAsync());
    }
}
