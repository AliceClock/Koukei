using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MetadataAlbumRevisionTests
{
    [Fact]
    public async Task Moving_tracks_requires_versions_of_both_albums_before_any_changes()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var old = new MusicAlbum { Name = "Same" }; var target = new MusicAlbum { Name = "Same" };
        var track = new Music { Name = "Track", AlbumTitle = old.Name, Membership = MediaMembership.ForParent(old) };
        db.AddRange(track, target); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var store = new MetadataStore(db); var snapshot = (await store.GetItemSnapshotAsync(track.Id))!;
        var revisions = snapshot.RelatedRevisions.ToDictionary(x => x.Key, x => x.Value);
        revisions.Add(target.Id, target.Revision);
        MetadataItemUpdate Request(IReadOnlyDictionary<Guid, long> versions) => new()
        { ItemId = track.Id, ExpectedRevision = snapshot.Revision, RelatedRevisions = versions,
            ExistingAlbumId = target.Id, Name = MetadataValue<string?>.From("Changed") };
        foreach (var id in new[] { old.Id, target.Id })
        {
            var missing = revisions.Where(x => x.Key != id).ToDictionary(x => x.Key, x => x.Value);
            await Assert.ThrowsAsync<MetadataConcurrencyException>(() => store.ApplyItemMetadataAsync(Request(missing)));
            var stale = revisions.ToDictionary(x => x.Key, x => x.Value); stale[id]++;
            await Assert.ThrowsAsync<MetadataConcurrencyException>(() => store.ApplyItemMetadataAsync(Request(stale)));
        }
        Assert.Equal(old.Id, (await store.GetItemSnapshotAsync(track.Id))!.ParentId);
        Assert.Equal("Track", await db.MusicTracks.Select(x => x.Name).SingleAsync());
        await store.ApplyItemMetadataAsync(Request(revisions));
        Assert.Equal(target.Id, (await store.GetItemSnapshotAsync(track.Id))!.ParentId);
        Assert.True((await store.GetItemSnapshotAsync(old.Id))!.Revision > revisions[old.Id]);
        Assert.True((await store.GetItemSnapshotAsync(target.Id))!.Revision > revisions[target.Id]);
    }

    [Fact]
    public async Task Album_rename_checks_all_tracks_and_updates_their_versions()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var album = new MusicAlbum { Name = "Old" };
        var tracks = Enumerable.Range(0, 2).Select(i => new Music
        { Name = "Track " + i, AlbumTitle = album.Name, Membership = MediaMembership.ForParent(album) }).ToArray();
        db.AddRange(tracks); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var store = new MetadataStore(db); var snapshot = (await store.GetItemSnapshotAsync(album.Id))!;
        Assert.Equal(2, snapshot.RelatedRevisions.Count);
        MetadataItemUpdate Request(IReadOnlyDictionary<Guid, long> versions) => new()
        { ItemId = album.Id, ExpectedRevision = snapshot.Revision, RelatedRevisions = versions, Name = MetadataValue<string?>.From("New") };
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => store.ApplyItemMetadataAsync(Request(new Dictionary<Guid, long>())));
        await db.MusicTracks.Where(x => x.Id == tracks[0].Id).ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Revision, x => x.Revision + 1));
        Assert.Equal(snapshot.Revision, (await store.GetItemSnapshotAsync(album.Id))!.Revision);
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => store.ApplyItemMetadataAsync(Request(snapshot.RelatedRevisions)));
        Assert.All(await db.MusicTracks.AsNoTracking().ToArrayAsync(), x => Assert.Equal("Old", x.AlbumTitle));
        var current = (await store.GetItemSnapshotAsync(album.Id))!;
        await store.ApplyItemMetadataAsync(Request(current.RelatedRevisions));
        foreach (var track in await db.MusicTracks.AsNoTracking().ToArrayAsync())
        { Assert.Equal("New", track.AlbumTitle); Assert.Equal(current.RelatedRevisions[track.Id] + 1, track.Revision); }
    }

    [Fact]
    public async Task Album_lock_protects_structured_draft_moves_without_a_scalar_album_field()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var album = new MusicAlbum { Name = "Album" };
        var track = new Music { Name = "Track", AlbumTitle = album.Name, Membership = MediaMembership.ForParent(album) };
        db.Add(track); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); var store = new MetadataStore(db);
        await store.SetFieldLocksAsync(track.Id, track.Revision, [Koukei.Data.Enums.MetadataField.Album]);
        var snapshot = (await store.GetItemSnapshotAsync(track.Id))!; var draftId = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ApplyItemMetadataAsync(new()
        { ItemId = track.Id, ExpectedRevision = snapshot.Revision, RelatedRevisions = snapshot.RelatedRevisions,
            NewAlbumDraftId = draftId, NewAlbumName = "New" }));
        Assert.Null(await store.GetItemSnapshotAsync(draftId));
        Assert.Equal(album.Id, (await store.GetItemSnapshotAsync(track.Id))!.ParentId);
    }

    [Fact]
    public async Task New_album_draft_cannot_reuse_an_existing_entity_even_with_its_version()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var album = new MusicAlbum { Name = "Album" }; var target = new MusicAlbum { Name = "Target" };
        var track = new Music { Name = "Track", AlbumTitle = album.Name, Membership = MediaMembership.ForParent(album) };
        db.AddRange(track, target); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); var store = new MetadataStore(db);
        var snapshot = (await store.GetItemSnapshotAsync(track.Id))!;
        var versions = snapshot.RelatedRevisions.ToDictionary(x => x.Key, x => x.Value); versions.Add(target.Id, target.Revision);
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => store.ApplyItemMetadataAsync(new()
        { ItemId = track.Id, ExpectedRevision = snapshot.Revision, RelatedRevisions = versions,
            NewAlbumDraftId = target.Id, NewAlbumName = target.Name }));
        Assert.Equal(album.Id, (await store.GetItemSnapshotAsync(track.Id))!.ParentId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_move_discards_new_album_and_restores_membership_and_versions(bool outer)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var old = new MusicAlbum { Name = "Old" };
        var track = new Music { Name = "Track", AlbumTitle = old.Name, Membership = MediaMembership.ForParent(old) };
        db.Add(track); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); var store = new MetadataStore(db);
        var snapshot = (await store.GetItemSnapshotAsync(track.Id))!; var draftId = Guid.NewGuid();
        var request = new MetadataItemUpdate { ItemId = track.Id, ExpectedRevision = snapshot.Revision,
            RelatedRevisions = snapshot.RelatedRevisions, NewAlbumDraftId = draftId, NewAlbumName = "Draft",
            Name = MetadataValue<string?>.From("Rejected") };
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectTrack BEFORE UPDATE OF Name ON MediaItems WHEN NEW.Name = 'Rejected' BEGIN SELECT RAISE(ABORT, 'Injected failure'); END;");
        await using var transaction = outer ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new Movie { Name = "Prior work" };
        if (outer) { db.Add(sentinel); await db.SaveChangesAsync(); }
        await Assert.ThrowsAsync<DbUpdateException>(() => store.ApplyItemMetadataAsync(request));
        Assert.Null(await store.GetItemSnapshotAsync(draftId));
        Assert.Equal(old.Id, (await store.GetItemSnapshotAsync(track.Id))!.ParentId);
        Assert.Equal(snapshot.RelatedRevisions[old.Id], (await store.GetItemSnapshotAsync(old.Id))!.Revision);
        if (outer) Assert.True(await db.Movies.AnyAsync(x => x.Id == sentinel.Id));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectTrack;");
        await store.ApplyItemMetadataAsync(request);
        Assert.Equal(draftId, (await store.GetItemSnapshotAsync(track.Id))!.ParentId);
        if (outer)
        {
            await transaction!.RollbackAsync();
            Assert.Null(await store.GetItemSnapshotAsync(draftId));
            Assert.Equal(old.Id, (await store.GetItemSnapshotAsync(track.Id))!.ParentId);
            Assert.False(await db.Movies.AnyAsync(x => x.Id == sentinel.Id));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_rename_rolls_back_track_titles_versions_and_preserves_outer_work(bool outer)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var album = new MusicAlbum { Name = "Old" };
        var track = new Music { Name = "Track", AlbumTitle = album.Name, Membership = MediaMembership.ForParent(album) };
        db.Add(track); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); var store = new MetadataStore(db);
        var snapshot = (await store.GetItemSnapshotAsync(album.Id))!;
        var request = new MetadataItemUpdate { ItemId = album.Id, ExpectedRevision = snapshot.Revision,
            RelatedRevisions = snapshot.RelatedRevisions, Name = MetadataValue<string?>.From("Rejected") };
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectAlbum BEFORE UPDATE OF Name ON MediaItems WHEN NEW.Name = 'Rejected' BEGIN SELECT RAISE(ABORT, 'Injected failure'); END;");
        await using var transaction = outer ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new Movie { Name = "Prior work" };
        if (outer) { db.Add(sentinel); await db.SaveChangesAsync(); }
        await Assert.ThrowsAsync<DbUpdateException>(() => store.ApplyItemMetadataAsync(request));
        var after = await db.MusicTracks.AsNoTracking().SingleAsync();
        Assert.Equal("Old", after.AlbumTitle); Assert.Equal(snapshot.RelatedRevisions[track.Id], after.Revision);
        Assert.Equal("Old", (await store.GetItemSnapshotAsync(album.Id))!.Name);
        if (outer) Assert.True(await db.Movies.AnyAsync(x => x.Id == sentinel.Id));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectAlbum;");
        await store.ApplyItemMetadataAsync(request);
        if (outer)
        {
            await transaction!.RollbackAsync();
            Assert.Equal("Old", (await store.GetItemSnapshotAsync(album.Id))!.Name);
            Assert.Equal(snapshot.RelatedRevisions[track.Id], (await db.MusicTracks.AsNoTracking().SingleAsync()).Revision);
            Assert.False(await db.Movies.AnyAsync(x => x.Id == sentinel.Id));
        }
    }
}
