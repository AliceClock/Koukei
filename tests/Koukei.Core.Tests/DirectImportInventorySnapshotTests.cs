using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class DirectImportInventorySnapshotTests
{
    [Theory]
    [InlineData("revision", false)] [InlineData("revision", true)]
    [InlineData("availability", false)] [InlineData("availability", true)]
    [InlineData("storage", false)] [InlineData("storage", true)]
    [InlineData("discovery", false)] [InlineData("discovery", true)]
    [InlineData("root", false)] [InlineData("root", true)]
    [InlineData("library", false)] [InlineData("library", true)]
    [InlineData("snapshot", false)] [InlineData("snapshot", true)]
    [InlineData("outgoing", false)] [InlineData("outgoing", true)]
    [InlineData("incoming", false)] [InlineData("incoming", true)]
    [InlineData("appeared", false)] [InlineData("appeared", true)]
    [InlineData("deleted", false)] [InlineData("deleted", true)]
    [InlineData("attachment", false)] [InlineData("attachment", true)]
    public async Task Unassigned_file_inventory_changes_reject_old_confirmation_and_retry_atomically(string changed, bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory(); var path = directory.GetPath("movie.mkv");
        var library = new MediaLibrary { Name = "Library" }; var other = new MediaLibrary { Name = "Other" };
        var root = new MediaLibraryRoot { Name = "Root", Path = directory.Path, MediaLibrary = library };
        var file = new MediaFile { Path = path, Container = "old", Availability = MediaFileAvailability.Available,
            Discovery = new() { Library = library, Root = root } };
        var attachment = new MediaFile { Path = directory.GetPath("movie.srt") };
        db.AddRange(library, other, root, attachment); if (changed != "appeared") db.Add(file);
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaImportService(db);
        var request = new DirectMediaImportRequest
        {
            Probe = new() { Media = new() { Kind = MediaItemKind.Movie, Name = "Imported" },
                File = new() { Path = path, Attachments = [new() { Path = attachment.Path, Role = MediaFileRole.Subtitle }] } }
        };
        var confirmed = request with { ExpectedTargets = await service.ReadTargetSnapshotAsync(request) };
        Assert.Empty(confirmed.ExpectedTargets.Media); Assert.False(string.IsNullOrWhiteSpace(confirmed.ExpectedTargets.InventoryFingerprint));
        switch (changed)
        {
            case "revision": await db.MediaFiles.Where(x => x.Id == file.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.ContentRevision, y => y.ContentRevision + 1).SetProperty(y => y.Container, "new")); break;
            case "availability": await db.MediaFiles.Where(x => x.Id == file.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Availability, MediaFileAvailability.Missing)); break;
            case "storage": await db.StorageRoots.Where(x => x.Id == file.StorageRootId).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1)); break;
            case "discovery": await db.Set<FileDiscoveryState>().Where(x => x.FileId == file.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.LibraryId, other.Id)); break;
            case "root": await db.MediaLibraryRoots.Where(x => x.Id == root.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.IsEnabled, false)); break;
            case "library": await db.MediaLibraries.Where(x => x.Id == library.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1)); break;
            case "snapshot": db.MediaFileMetadataSnapshots.Add(new() { MediaFileId = file.Id, PayloadJson = "{\"title\":\"new\"}" }); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); break;
            case "outgoing": db.FileAttachments.Add(new() { OwnerFileId = file.Id, AttachmentFileId = attachment.Id, Role = MediaFileRole.Subtitle }); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); break;
            case "incoming": db.FileAttachments.Add(new() { OwnerFileId = attachment.Id, AttachmentFileId = file.Id, Role = MediaFileRole.Other }); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); break;
            case "attachment": await db.MediaFiles.Where(x => x.Id == attachment.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.ContentRevision, y => y.ContentRevision + 1)); break;
            case "appeared": file.Discovery = new() { LibraryId = library.Id, RootId = root.Id }; db.Add(file); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); break;
            case "deleted": await db.MediaFiles.IgnoreAutoIncludes().Where(x => x.Id == file.Id).ExecuteDeleteAsync(); break;
        }
        var before = await db.MediaFiles.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.ContentRevision, x.Container, x.Availability }).ToListAsync();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Equal("import.targets-conflict", (await service.CommitDirectAsync(confirmed)).ErrorCode);
        Assert.Empty(await db.MediaItems.ToArrayAsync()); Assert.Empty(await db.VersionParts.ToArrayAsync()); Assert.Empty(db.ChangeTracker.Entries());
        Assert.Same(outer, db.Database.CurrentTransaction); Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        var freshSnapshot = await service.ReadTargetSnapshotAsync(request);
        Assert.NotEqual(confirmed.ExpectedTargets.InventoryFingerprint, freshSnapshot.InventoryFingerprint);
        var fresh = request with { ExpectedTargets = freshSnapshot };
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectInventoryCommit BEFORE INSERT ON MediaItems WHEN NEW.Name = 'Imported' BEGIN SELECT RAISE(ABORT, 'failure'); END");
        await Assert.ThrowsAsync<DbUpdateException>(() => service.CommitDirectAsync(fresh));
        Assert.Equal(before, await db.MediaFiles.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.ContentRevision, x.Container, x.Availability }).ToListAsync());
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectInventoryCommit");
        if (changed == "incoming")
        {
            // Applying the requested reverse attachment would make a cycle.
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => service.CommitDirectAsync(fresh));
            Assert.Contains("File attachment cycle", error.InnerException!.Message);
            Assert.Empty(await db.MediaItems.ToArrayAsync());
        }
        else Assert.Equal(DirectMediaImportCommitStatus.Imported, (await service.CommitDirectAsync(fresh)).Status);
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id)); Assert.Empty(await db.MediaItems.ToArrayAsync());
            Assert.Equal(before, await db.MediaFiles.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.ContentRevision, x.Container, x.Availability }).ToListAsync());
        }
    }

    [Fact]
    public async Task Changing_an_unregistered_path_after_confirmation_requires_a_new_snapshot()
    {
        await using var database = await TestDatabase.CreateAsync();
        using var directory = new TempDirectory(); var service = new MediaImportService(database.Context);
        var request = new DirectMediaImportRequest { Probe = new() { Media = new() { Kind = MediaItemKind.Movie, Name = "Movie" }, File = new() { Path = directory.GetPath("one.mkv") } } };
        var original = await service.ReadTargetSnapshotAsync(request);
        var changed = request with { ExpectedTargets = original, Probe = new() { Media = request.Probe.Media, File = new() { Path = directory.GetPath("two.mkv") } } };
        Assert.Equal("import.targets-conflict", (await service.CommitDirectAsync(changed)).ErrorCode);
        Assert.Empty(await database.Context.MediaFiles.ToArrayAsync());
    }
}
