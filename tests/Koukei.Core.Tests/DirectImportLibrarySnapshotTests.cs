using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class DirectImportLibrarySnapshotTests
{
    [Theory]
    [InlineData("revision", false)] [InlineData("revision", true)]
    [InlineData("removed", false)] [InlineData("removed", true)]
    [InlineData("added", false)] [InlineData("added", true)]
    public async Task Formal_library_set_and_versions_are_part_of_original_confirmation(string change, bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory();
        var collection = new MovieSeries { Name = "Collection" };
        var first = new MediaLibrary { Name = "Same" }; var second = new MediaLibrary { Name = "Same" };
        db.AddRange(collection, first, second);
        db.Add(new LibraryMembership { ItemId = collection.Id, LibraryId = first.Id });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaImportService(db);
        var request = new DirectMediaImportRequest { ExistingCollectionId = collection.Id,
            Probe = new() { Media = new() { Name = "Imported", Kind = MediaItemKind.Movie },
                File = new() { Path = directory.GetPath("movie.mkv") } } };
        var snapshot = await service.ReadTargetSnapshotAsync(request);
        Assert.Null(snapshot.LibraryRevision);
        Assert.Equal(first.Id, Assert.Single(snapshot.Libraries).Id);
        var confirmed = request with { ExpectedTargets = snapshot };
        // Isolate library protection from the already tested media revision checks.
        if (change == "revision") await db.MediaLibraries.Where(x => x.Id == first.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1));
        else if (change == "removed") await db.LibraryMemberships.Where(x => x.LibraryId == first.Id).ExecuteDeleteAsync();
        else { db.Add(new LibraryMembership { ItemId = collection.Id, LibraryId = second.Id }); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); }
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior work" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var result = await service.CommitDirectAsync(confirmed);
        Assert.Equal("import.targets-conflict", result.ErrorCode); Assert.False(result.HasChanges);
        Assert.Single(await db.MediaItems.ToArrayAsync()); Assert.Empty(await db.MediaFiles.ToArrayAsync());
        Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        var fresh = request with { ExpectedTargets = await service.ReadTargetSnapshotAsync(request) };
        Assert.False(snapshot.Libraries.SequenceEqual(fresh.ExpectedTargets!.Libraries));
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectLibraryConfirmed BEFORE INSERT ON MediaMembership BEGIN SELECT RAISE(ABORT, 'failure'); END");
        await Assert.ThrowsAsync<DbUpdateException>(() => service.CommitDirectAsync(fresh));
        Assert.Single(await db.MediaItems.ToArrayAsync()); Assert.Empty(await db.MediaFiles.ToArrayAsync());
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectLibraryConfirmed");
        Assert.True((await service.CommitDirectAsync(fresh)).HasChanges);
        // A containing collection's library never implicitly collects the new movie.
        Assert.False(await db.LibraryMemberships.AnyAsync(x => x.ItemId != collection.Id));
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.Single(await db.MediaItems.ToArrayAsync());
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        }
    }
}
