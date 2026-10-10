using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class LibraryImportTests
{
    [Fact]
    public async Task Album_drafts_are_scoped_and_explicit_reuse_does_not_propagate_library_inclusion()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("albums.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var first = new MediaLibrary { Name = "Same", ItemKind = MediaItemKind.Music };
        var second = new MediaLibrary { Name = "Same", ItemKind = MediaItemKind.Music };
        db.AddRange(first, second); await db.SaveChangesAsync();
        var albumId = Guid.NewGuid();
        async Task<DirectMediaImportRequest> AlbumRequest(Guid libraryId, string name, bool reuse = false) => new()
        {
            LibraryId = libraryId,
            ExpectedLibraryRevision = await db.MediaLibraries.Where(x => x.Id == libraryId).Select(x => x.Revision).SingleAsync(),
            ExistingAlbumId = reuse ? albumId : null,
            NewAlbumDraftId = reuse ? null : albumId, NewAlbumName = reuse ? null : "Album",
            Probe = new MediaProbeRequest
            {
                Media = new MediaItemProbeMetadata { Kind = MediaItemKind.Music, Name = name },
                File = new MediaFileProbeResult { Path = temp.GetPath(name + ".flac"), Extension = ".flac" }
            }
        };
        var imports = new MediaImportService(db);
        var created = await imports.CommitPreparedAsync(await AlbumRequest(first.Id, "First"));
        Assert.Equal(DirectMediaImportCommitStatus.Imported, created.Status);
        var rejected = await imports.CommitPreparedAsync(await AlbumRequest(second.Id, "Rejected"));
        Assert.Equal(DirectMediaImportCommitStatus.Failed, rejected.Status);
        Assert.Equal("album.required-or-invalid", rejected.ErrorCode);
        Assert.Single(await db.MediaFiles.ToListAsync());
        var reused = await imports.CommitPreparedAsync(await AlbumRequest(second.Id, "Second", reuse: true));
        Assert.Equal(DirectMediaImportCommitStatus.Imported, reused.Status);
        Assert.Equal(first.Id, await db.LibraryMemberships.Where(x => x.ItemId == albumId).Select(x => x.LibraryId).SingleAsync());
        Assert.Equal(second.Id, await db.LibraryMemberships.Where(x => x.ItemId == reused.MediaItemId).Select(x => x.LibraryId).SingleAsync());
        var collections = new MediaCollectionService(db);
        Assert.Equal(albumId, Assert.Single((await collections.SearchAsync(new() { Kind = MediaItemKind.MusicAlbum, LibraryId = first.Id })).Items).Id);
        Assert.Empty((await collections.SearchAsync(new() { Kind = MediaItemKind.MusicAlbum, LibraryId = second.Id })).Items);
        var emptyAlbum = new Koukei.Data.Entities.Audio.Music.MusicAlbum
        {
            Name = "Empty album", LibraryMemberships = [new() { LibraryId = second.Id }]
        };
        db.Add(emptyAlbum); await db.SaveChangesAsync();
        var emptyPage = await collections.SearchAsync(new() { Kind = MediaItemKind.MusicAlbum, LibraryId = second.Id });
        Assert.Equal(emptyAlbum.Id, Assert.Single(emptyPage.Items).Id);
        Assert.Empty((await collections.GetItemsAsync(new() { CollectionId = emptyAlbum.Id })).Items);
    }

    [Fact]
    public async Task Same_file_in_different_libraries_creates_independent_works_unless_reuse_is_explicit()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("library-import.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var libraries = Enumerable.Range(0, 3).Select(_ => new MediaLibrary { Name = "Same" }).ToArray();
        db.AddRange(libraries); await db.SaveChangesAsync();
        var importer = new MediaImportService(db);
        var file = temp.GetPath("same.mkv");
        var first = await importer.CommitPreparedAsync(Request(libraries[0], file));
        var second = await importer.CommitPreparedAsync(Request(libraries[1], file));
        Assert.Equal(DirectMediaImportCommitStatus.Imported, first.Status);
        Assert.Equal(DirectMediaImportCommitStatus.Imported, second.Status);
        Assert.NotEqual(first.MediaItemId, second.MediaItemId);
        Assert.Equal(2, await db.MediaItems.CountAsync());
        Assert.Single(await db.MediaFiles.ToListAsync());
        Assert.Equal(2, await db.LibraryMemberships.CountAsync());
        Assert.Equal(first.MediaItemId, Assert.Single(await importer.PreflightPathsAsync([file], libraryId: libraries[0].Id)).MediaItemId);
        Assert.Equal(second.MediaItemId, Assert.Single(await importer.PreflightPathsAsync([file], libraryId: libraries[1].Id)).MediaItemId);
        Assert.Null(Assert.Single(await importer.PreflightPathsAsync([file], libraryId: libraries[2].Id)).MediaItemId);
        var revision = await db.MediaItems.Where(x => x.Id == first.MediaItemId).Select(x => x.Revision).SingleAsync();
        var shared = await importer.CommitPreparedAsync(Request(libraries[2], file, first.MediaItemId, revision));
        Assert.Equal(DirectMediaImportCommitStatus.Existing, shared.Status);
        Assert.Equal(first.MediaItemId, shared.MediaItemId);
        Assert.Equal(2, await db.MediaItems.CountAsync());
        Assert.Equal(3, await db.LibraryMemberships.CountAsync());
        libraries[0].Revision = await db.MediaLibraries.Where(x => x.Id == libraries[0].Id).Select(x => x.Revision).SingleAsync();
        db.ChangeTracker.Clear();
        var repeated = await importer.CommitPreparedAsync(Request(libraries[0], file));
        Assert.Equal(first.MediaItemId, repeated.MediaItemId);
        Assert.Equal(DirectMediaImportCommitStatus.Existing, repeated.Status);
    }

    [Fact]
    public async Task Stale_library_rejects_import_before_registering_files()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("stale.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var library = new MediaLibrary { Name = "Library" };
        db.Add(library); await db.SaveChangesAsync();
        var request = Request(library, temp.GetPath("movie.mkv"));
        library.Name = "Changed"; await db.SaveChangesAsync();
        var result = await new MediaImportService(db).CommitPreparedAsync(request);
        Assert.Equal("library.conflict", result.ErrorCode);
        Assert.Empty(await db.MediaItems.ToListAsync());
        Assert.Empty(await db.MediaFiles.ToListAsync());
        Assert.Empty(await db.LibraryMemberships.ToListAsync());
    }

    private static DirectMediaImportRequest Request(MediaLibrary library, string path, Guid? existing = null, long? revision = null) => new()
    {
        LibraryId = library.Id, ExpectedLibraryRevision = library.Revision,
        ExistingMediaItemId = existing, ExpectedItemRevision = revision,
        DuplicateResolution = existing is null ? MediaImportDuplicateResolution.CreateNew : MediaImportDuplicateResolution.UseExisting,
        Probe = new MediaProbeRequest
        {
            Media = new MediaItemProbeMetadata { Kind = MediaItemKind.Movie, Name = "Same" },
            File = new MediaFileProbeResult { Path = path, Extension = ".mkv" }
        }
    };
}
