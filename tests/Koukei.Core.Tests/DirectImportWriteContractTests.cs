using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class DirectImportWriteContractTests
{
    private static DirectMediaImportRequest Request(string path, Guid? libraryId = null, long? revision = null) => new()
    { LibraryId = libraryId, ExpectedLibraryRevision = revision,
        Probe = new() { Media = new() { Kind = MediaItemKind.Movie, Name = "Movie" }, File = new() { Path = path, Extension = ".mkv" } } };

    [Fact]
    public async Task Import_rejects_unsaved_drafts_and_distinguishes_real_changes_from_repeated_paths()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Saved" }; db.Add(movie); await db.SaveChangesAsync(); movie.Name = "Unsaved";
        var store = new MediaImportService(db); var request = Request(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mkv"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CommitPreparedAsync(request));
        Assert.True(db.HasPendingChanges); Assert.Equal("Unsaved", movie.Name); Assert.Empty(await db.MediaFiles.ToArrayAsync());
        db.ChangeTracker.Clear();
        var first = await store.CommitPreparedAsync(request); Assert.True(first.HasChanges);
        Assert.Equal(DirectMediaImportCommitStatus.Imported, first.Status);
        var repeat = await store.CommitPreparedAsync(request); Assert.False(repeat.HasChanges);
        Assert.Equal(DirectMediaImportCommitStatus.Existing, repeat.Status); Assert.Equal(first.MediaItemId, repeat.MediaItemId);
        Assert.Equal(2, await db.MediaItems.CountAsync()); Assert.Single(await db.MediaFiles.ToArrayAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_late_inclusion_rolls_back_files_media_library_version_and_preserves_outer_work(bool outer)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var library = new MediaLibrary { Name = "Library" }; db.Add(library); await db.SaveChangesAsync();
        var request = Request(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mkv"), library.Id, library.Revision);
        var store = new MediaImportService(db);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectInclusion BEFORE INSERT ON LibraryMembership BEGIN SELECT RAISE(ABORT, 'Injected failure'); END;");
        await using var transaction = outer ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new Movie { Name = "Prior work" }; if (outer) { db.Add(sentinel); await db.SaveChangesAsync(); }
        await Assert.ThrowsAsync<DbUpdateException>(() => store.CommitPreparedAsync(request));
        Assert.Empty(await db.MediaFiles.ToArrayAsync()); Assert.Empty(await db.VersionParts.ToArrayAsync());
        Assert.Empty(await db.LibraryMemberships.ToArrayAsync());
        Assert.Equal(request.ExpectedLibraryRevision, await db.MediaLibraries.Select(x => x.Revision).SingleAsync());
        Assert.Equal(outer ? 1 : 0, await db.MediaItems.CountAsync());
        if (outer) Assert.True(await db.MediaItems.AnyAsync(x => x.Id == sentinel.Id));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectInclusion;");
        var saved = await store.CommitPreparedAsync(request); Assert.True(saved.HasChanges);
        Assert.Equal(DirectMediaImportCommitStatus.Imported, saved.Status);
        if (outer)
        {
            await transaction!.RollbackAsync();
            Assert.Empty(await db.MediaFiles.ToArrayAsync()); Assert.Empty(await db.MediaItems.ToArrayAsync());
            Assert.Equal(request.ExpectedLibraryRevision, await db.MediaLibraries.Select(x => x.Revision).SingleAsync());
        }
    }
}
