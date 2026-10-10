using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MetadataAlbumLibraryRevisionTests
{
    [Fact]
    public async Task Draft_creation_requires_the_original_library_revision_and_increments_it_once()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var library = new MediaLibrary { Name = "Library" }; var album = new MusicAlbum { Name = "Old" };
        var track = new Music { Name = "Track", AlbumTitle = album.Name, Membership = MediaMembership.ForParent(album),
            LibraryMemberships = [new() { Library = library }] };
        db.Add(track); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); var store = new MetadataStore(db);
        var snapshot = (await store.GetItemSnapshotAsync(track.Id))!; var draftId = Guid.NewGuid();
        Assert.Equal(library.Revision, snapshot.LibraryRevisions[library.Id]);
        MetadataItemUpdate Request(IReadOnlyDictionary<Guid, long> versions) => new()
        { ItemId = track.Id, ExpectedRevision = snapshot.Revision, RelatedRevisions = snapshot.RelatedRevisions,
            LibraryRevisions = versions, NewAlbumDraftId = draftId, NewAlbumName = "New" };
        foreach (var versions in new IReadOnlyDictionary<Guid, long>[]
        { new Dictionary<Guid, long>(), new Dictionary<Guid, long> { [library.Id] = 0 },
            new Dictionary<Guid, long> { [library.Id] = library.Revision + 1 } })
            await Assert.ThrowsAsync<MetadataConcurrencyException>(() => store.ApplyItemMetadataAsync(Request(versions)));
        await db.MediaLibraries.Where(x => x.Id == library.Id).ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.Name, "Concurrent edit").SetProperty(x => x.Revision, x => x.Revision + 1));
        Assert.Equal(snapshot.Revision, (await store.GetItemSnapshotAsync(track.Id))!.Revision);
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => store.ApplyItemMetadataAsync(Request(snapshot.LibraryRevisions)));
        Assert.Null(await store.GetItemSnapshotAsync(draftId));
        Assert.Equal(album.Id, (await store.GetItemSnapshotAsync(track.Id))!.ParentId);
        var current = (await store.GetItemSnapshotAsync(track.Id))!;
        await store.ApplyItemMetadataAsync(Request(current.LibraryRevisions));
        Assert.Equal(current.LibraryRevisions[library.Id] + 1, await db.MediaLibraries.Select(x => x.Revision).SingleAsync());
        Assert.True(await db.LibraryMemberships.AnyAsync(x => x.LibraryId == library.Id && x.ItemId == draftId));
        var moved = (await store.GetItemSnapshotAsync(track.Id))!;
        await store.ApplyItemMetadataAsync(new() { ItemId = track.Id, ExpectedRevision = moved.Revision,
            RelatedRevisions = moved.RelatedRevisions, Name = MetadataValue<string?>.From("Updated track") });
        Assert.Equal(moved.LibraryRevisions[library.Id], await db.MediaLibraries.Select(x => x.Revision).SingleAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removed_library_or_inclusion_cannot_silently_create_an_unmanaged_album(bool deleteLibrary)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var library = new MediaLibrary { Name = "Library" }; var album = new MusicAlbum { Name = "Old" };
        var track = new Music { Name = "Track", AlbumTitle = album.Name, Membership = MediaMembership.ForParent(album),
            LibraryMemberships = [new() { Library = library }] };
        db.Add(track); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); var store = new MetadataStore(db);
        var snapshot = (await store.GetItemSnapshotAsync(track.Id))!; var draftId = Guid.NewGuid();
        if (deleteLibrary) await db.MediaLibraries.Where(x => x.Id == library.Id).ExecuteDeleteAsync();
        else await db.LibraryMemberships.Where(x => x.LibraryId == library.Id).ExecuteDeleteAsync();
        Assert.Equal(snapshot.Revision, (await store.GetItemSnapshotAsync(track.Id))!.Revision);
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => store.ApplyItemMetadataAsync(new()
        { ItemId = track.Id, ExpectedRevision = snapshot.Revision, RelatedRevisions = snapshot.RelatedRevisions,
            LibraryRevisions = snapshot.LibraryRevisions, NewAlbumDraftId = draftId, NewAlbumName = "New" }));
        Assert.Null(await store.GetItemSnapshotAsync(draftId));
        Assert.Equal(album.Id, (await store.GetItemSnapshotAsync(track.Id))!.ParentId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_library_version_write_rolls_back_new_album_memberships_and_other_versions(bool outer)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var library = new MediaLibrary { Name = "Library" }; var album = new MusicAlbum { Name = "Old" };
        var track = new Music { Name = "Track", AlbumTitle = album.Name, Membership = MediaMembership.ForParent(album),
            LibraryMemberships = [new() { Library = library }] };
        db.Add(track); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); var store = new MetadataStore(db);
        var snapshot = (await store.GetItemSnapshotAsync(track.Id))!; var draftId = Guid.NewGuid();
        var request = new MetadataItemUpdate { ItemId = track.Id, ExpectedRevision = snapshot.Revision,
            RelatedRevisions = snapshot.RelatedRevisions, LibraryRevisions = snapshot.LibraryRevisions,
            NewAlbumDraftId = draftId, NewAlbumName = "New" };
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectLibrary BEFORE UPDATE OF Revision ON MediaLibraries BEGIN SELECT RAISE(ABORT, 'Injected failure'); END;");
        await using var transaction = outer ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new Movie { Name = "Prior work" };
        if (outer) { db.Add(sentinel); await db.SaveChangesAsync(); }
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => store.ApplyItemMetadataAsync(request));
        Assert.Null(await store.GetItemSnapshotAsync(draftId)); Assert.Single(await db.LibraryMemberships.ToArrayAsync());
        var unchanged = (await store.GetItemSnapshotAsync(track.Id))!;
        Assert.Equal(snapshot.Revision, unchanged.Revision); Assert.Equal(album.Id, unchanged.ParentId);
        Assert.Equal(snapshot.LibraryRevisions[library.Id], unchanged.LibraryRevisions[library.Id]);
        Assert.Equal(snapshot.RelatedRevisions[album.Id], (await store.GetItemSnapshotAsync(album.Id))!.Revision);
        if (outer) Assert.True(await db.Movies.AnyAsync(x => x.Id == sentinel.Id));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectLibrary;");
        await store.ApplyItemMetadataAsync(request);
        Assert.Equal(snapshot.LibraryRevisions[library.Id] + 1, await db.MediaLibraries.Select(x => x.Revision).SingleAsync());
        if (outer)
        {
            await transaction!.RollbackAsync();
            Assert.Null(await store.GetItemSnapshotAsync(draftId)); Assert.Single(await db.LibraryMemberships.ToArrayAsync());
            Assert.Equal(snapshot.LibraryRevisions[library.Id], await db.MediaLibraries.Select(x => x.Revision).SingleAsync());
            Assert.False(await db.Movies.AnyAsync(x => x.Id == sentinel.Id));
        }
    }
}
