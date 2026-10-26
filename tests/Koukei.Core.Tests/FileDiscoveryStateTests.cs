using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Core.Tests;

public sealed class FileDiscoveryStateTests
{
    [Fact]
    public async Task Observing_existing_unmanaged_file_adds_source_without_changing_content_or_creating_work()
    {
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var library = new MediaLibrary { Name = "Library" };
        var root = new MediaLibraryRoot { MediaLibrary = library, Path = temp.Path };
        db.Add(root); await db.SaveChangesAsync();
        var service = new MediaFileService(db);
        var file = await service.UpsertAsync(new() { Path = temp.GetPath("existing.mkv") });
        var revision = file.ContentRevision;
        Assert.Null(file.Discovery);
        db.ChangeTracker.Clear();
        await service.UpsertAsync(new() { Id = file.Id, Path = file.Path, LibraryRootId = root.Id });
        db.ChangeTracker.Clear();
        var saved = await db.MediaFiles.SingleAsync();
        Assert.Equal(file.Id, saved.Id); Assert.Equal(revision, saved.ContentRevision);
        Assert.Equal(library.Id, saved.Discovery!.LibraryId);
        Assert.Empty(await db.MediaItems.ToListAsync());
        Assert.Empty(await db.LibraryMemberships.ToListAsync());
        var page = await service.SearchAsync(new() { LibraryRootId = root.Id, MediaLibraryId = library.Id });
        Assert.Equal(file.Id, Assert.Single(page.Items).Id);
    }

    [Fact]
    public async Task Scan_resolves_its_source_and_invalid_observations_leave_no_partial_file_or_state()
    {
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var library = new MediaLibrary { Name = "Library" };
        var root = new MediaLibraryRoot { MediaLibrary = library, Path = temp.GetPath("media") };
        var scan = new MediaLibraryScan { LibraryRoot = root, ScanRun = new() { MediaLibrary = library } };
        db.Add(scan); await db.SaveChangesAsync();
        var service = new MediaFileService(db);
        var file = await service.UpsertAsync(new() { Path = Path.Combine(root.Path, "movie.mkv"), LastSeenScanId = scan.Id });
        Assert.Equal(root.Id, file.Discovery!.RootId); Assert.Equal(library.Id, file.Discovery.LibraryId);
        foreach (var request in new Koukei.Data.Dtos.UpsertMediaFileRequest[]
        {
            new() { Path = Path.Combine(root.Path, "invalid.mkv"), LastSeenScanId = Guid.NewGuid() },
            new() { Id = file.Id, Path = temp.GetPath("outside.mkv"), LastSeenScanId = scan.Id }
        })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpsertAsync(request));
            Assert.False(db.HasPendingChanges);
        }
        db.ChangeTracker.Clear();
        var saved = await db.MediaFiles.SingleAsync();
        Assert.Equal(file.Id, saved.Id); Assert.Equal(file.Path, saved.Path);
        Assert.Equal(scan.Id, saved.Discovery!.ScanId);
        Assert.Equal(1, await db.Set<FileDiscoveryState>().CountAsync());
    }

    [Fact]
    public async Task Old_discovery_schema_is_rejected_without_creating_library_inclusion()
    {
        await LegacyLibraryCompatibility.AssertRejectedAsync("20260929155449_RemovePhysicalFileRole", "discovery");
    }

    [Fact]
    public async Task Technical_refresh_preserves_discovery_and_removing_scan_root_preserves_file_and_work()
    {
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var library = new MediaLibrary { Name = "Library", ItemKind = MediaItemKind.Movie };
        var root = new MediaLibraryRoot { MediaLibrary = library, Path = temp.Path };
        db.Add(root); await db.SaveChangesAsync();
        var service = new MediaFileService(db);
        var file = await service.UpsertAsync(new() { Path = temp.GetPath("movie.mkv"), LibraryRootId = root.Id });
        var id = file.Id;
        var movie = await service.EnsureProvisionalMediaAsync(id);
        Assert.NotNull(movie);
        Assert.Empty(await db.LibraryMemberships.ToArrayAsync());
        var inclusion = new LibraryMembershipStore(db);
        var confirmed = await inclusion.ReadAsync(library.Id, movie.Id);
        await inclusion.SetIncludedAsync(library.Id, movie.Id, true, confirmed.LibraryRevision, confirmed.ItemRevision);
        await service.UpsertAsync(new() { Id = id, Path = file.Path, FileSize = 42 });
        db.ChangeTracker.Clear();
        file = await db.MediaFiles.SingleAsync();
        Assert.Equal(root.Id, file.Discovery!.RootId); Assert.Equal(library.Id, file.Discovery.LibraryId);
        Assert.Equal(42, file.FileSize);
        var revision = file.ContentRevision;
        await db.MediaLibraryRoots.Where(value => value.Id == root.Id).ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
        file = await db.MediaFiles.SingleAsync();
        Assert.Equal(id, file.Id); Assert.Equal(revision, file.ContentRevision);
        Assert.Null(file.Discovery!.RootId); Assert.Equal(library.Id, file.Discovery.LibraryId);
        Assert.Equal(movie!.Id, (await db.MediaItems.SingleAsync()).Id);
        Assert.Equal(library.Id, (await db.LibraryMemberships.SingleAsync()).LibraryId);
    }
}
