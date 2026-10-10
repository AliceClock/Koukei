using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MusicAlbumRulesTests
{
    [Fact]
    public async Task Eligible_album_targets_include_empty_albums_after_first_five_hundred()
    {
        await using var db = await TestDatabase.CreateAsync();
        db.Context.MusicAlbums.AddRange(Enumerable.Range(0, 503).Select(i => new MusicAlbum { Name = $"Album {i:D4}", SortName = $"Album {i:D4}" }));
        await db.Context.SaveChangesAsync();
        var service = new MediaOrganizationService(db.Context);
        var ids = new HashSet<Guid>();
        for (string? cursor = null; ;)
        {
            var page = await service.GetTargetsAsync(new MediaOrganizationTargetQuery { Kind = MediaItemKind.MusicAlbum, OnlyUnmanaged = true, Cursor = cursor, Take = 100 });
            foreach (var album in page.Items) Assert.True(ids.Add(album.Id));
            cursor = page.NextCursor;
            if (cursor is null) break;
        }
        Assert.Equal(503, ids.Count);
    }

    [Fact]
    public async Task Import_initializes_album_artist_and_year_once_and_preserves_unlinked_audio_numbers()
    {
        await using var db = await TestDatabase.CreateAsync();
        var imports = new MediaImportService(db.Context);
        var shared = Guid.NewGuid();
        foreach (var year in new[] { 1999, 2020 })
        {
            var result = await imports.CommitPreparedAsync(new DirectMediaImportRequest
            {
                NewAlbumDraftId = shared, NewAlbumName = "Release", NewAlbumArtist = "Ensemble", NewAlbumYear = year,
                IndexNumber = 3, ParentIndexNumber = 2,
                Probe = new MediaProbeRequest { Media = new() { Kind = MediaItemKind.Music, Name = "Track" },
                    File = new() { Path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".flac") } }
            });
            Assert.Equal(DirectMediaImportCommitStatus.Imported, result.Status);
        }
        var album = await db.Context.MusicAlbums.Include(a => a.RelatedPeople).ThenInclude(p => p.Person).SingleAsync();
        Assert.Equal(1999, album.ProductionYear);
        Assert.Empty(album.RelatedPeople); // Free-form album artist is not an identity assignment.
        Assert.All(await db.Context.MusicTracks.ToListAsync(), t => { Assert.Equal(3, t.TrackNumber); Assert.Equal(2, t.ParentIndexNumber); });
        foreach (var kind in new[] { MediaItemKind.AudioBook, MediaItemKind.RadioEpisode })
        {
            var result = await imports.CommitPreparedAsync(new DirectMediaImportRequest { IndexNumber = 7, ParentIndexNumber = 2,
                Probe = new MediaProbeRequest { Media = new() { Kind = kind, Name = "Part" },
                    File = new() { Path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".m4b") } } });
            Assert.Equal(DirectMediaImportCommitStatus.Imported, result.Status);
        }
        Assert.Equal(7, (await db.Context.AudioBooks.SingleAsync()).VolumeNumber);
        var radio = await db.Context.RadioEpisodes.SingleAsync();
        Assert.Equal(7, radio.EpisodeNumber); Assert.Equal(2, radio.SeasonNumber);
    }

    private static DirectMediaImportRequest Track(string name, Guid? draft = null, string? album = null,
        Guid? existing = null, int? disc = 1, int? number = 1, string? path = null,
        MediaImportDuplicateResolution resolution = MediaImportDuplicateResolution.CreateNew, Guid? target = null, long? expectedRevision = null) => new()
    {
        ExistingAlbumId = existing, NewAlbumDraftId = draft, NewAlbumName = album,
        IndexNumber = number, ParentIndexNumber = disc,
        DuplicateResolution = resolution, ExistingMediaItemId = target, ExpectedItemRevision = expectedRevision,
        Probe = new MediaProbeRequest
        {
            Media = new MediaItemProbeMetadata { Kind = MediaItemKind.Music, Name = name, Artist = "Artist" },
            File = new MediaFileProbeResult { Path = path ?? Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".flac"),
                Duration = TimeSpan.FromMinutes(3) }
        }
    };

    [Fact]
    public async Task Music_requires_explicit_album_identity_and_nonempty_name_without_partial_writes()
    {
        await using var db = await TestDatabase.CreateAsync();
        var imports = new MediaImportService(db.Context);
        foreach (var request in new[] { Track("Missing"), Track("Blank", Guid.NewGuid(), " "),
            Track("Unknown", existing: Guid.NewGuid()), Track("Ambiguous", Guid.NewGuid(), "New", Guid.NewGuid()) })
            Assert.Equal(DirectMediaImportCommitStatus.Failed, (await imports.CommitPreparedAsync(request)).Status);
        Assert.Empty(await db.Context.MediaItems.ToListAsync());
        Assert.Empty(await db.Context.MediaFiles.ToListAsync());
    }

    [Fact]
    public async Task Shared_draft_is_one_album_but_same_name_different_drafts_remain_distinct()
    {
        await using var db = await TestDatabase.CreateAsync();
        var imports = new MediaImportService(db.Context);
        var shared = Guid.NewGuid();
        foreach (var request in new[] { Track("One", shared, "Same"), Track("Two", shared, "Same"), Track("Three", Guid.NewGuid(), "Same") })
            Assert.Equal(DirectMediaImportCommitStatus.Imported, (await imports.CommitPreparedAsync(request)).Status);
        Assert.Equal(2, await db.Context.MusicAlbums.CountAsync());
        Assert.Equal(2, await db.Context.MusicTracks.CountAsync(track => (track.Membership == null ? (Guid?)null : track.Membership.ParentId) == shared));
        Assert.All(await db.Context.MusicTracks.ToListAsync(), track =>
        { Assert.NotNull((track.Membership == null ? (Guid?)null : track.Membership.ParentId)); Assert.Equal((track.Membership == null ? (Guid?)null : track.Membership.ParentId), (track.Ancestry == null ? (Guid?)null : track.Ancestry.RootId)); });
    }

    [Fact]
    public async Task Album_search_deduplicates_track_matches_and_pages_albums_and_disc_order()
    {
        await using var db = await TestDatabase.CreateAsync();
        var imports = new MediaImportService(db.Context);
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        foreach (var request in new[] { Track("Match last", first, "First", disc:2, number:1),
            Track("Match second", first, "First", disc:1, number:2), Track("Match first", first, "First", disc:1, number:1),
            Track("Match other", second, "Second") }) await imports.CommitPreparedAsync(request);
        db.Context.ChangeTracker.Clear();
        var service = new MediaCollectionService(db.Context);
        Assert.Equal(0, (await service.SearchAsync(new MediaCollectionQuery
        { Kind = MediaItemKind.MusicAlbum, SearchText = "Artist" })).TotalCount);
        var artist = new Person { Name = "Artist" };
        foreach (var track in await db.Context.MusicTracks.ToListAsync())
            db.Context.Add(new ItemPerson { ItemId = track.Id, Person = artist, Role = RoleKind.Artist });
        await db.Context.SaveChangesAsync();
        foreach (var search in new[] { "Match", "Artist" })
        {
            var page = await service.SearchAsync(new MediaCollectionQuery { Kind = MediaItemKind.MusicAlbum, SearchText = search, Take = 1 });
            Assert.Equal(2, page.TotalCount); Assert.Single(page.Items);
            var next = await service.SearchAsync(new MediaCollectionQuery { Kind = MediaItemKind.MusicAlbum, SearchText = search, Take = 1, Cursor = page.NextCursor });
            Assert.NotEqual(page.Items[0].Id, next.Items[0].Id);
        }
        var detail = await service.GetAsync(first);
        Assert.Equal(TimeSpan.FromMinutes(9), detail!.TotalDuration);
        Assert.Empty(detail.Artists); // Track credits must not become album credits.
        var tracks = await service.GetItemsAsync(new MediaCollectionItemsQuery { CollectionId = first, Take = 2 });
        Assert.Equal(["Match first", "Match second"], tracks.Items.Select(item => item.Name));
        Assert.Equal("Match last", Assert.Single((await service.GetItemsAsync(new MediaCollectionItemsQuery { CollectionId = first, Cursor = tracks.NextCursor })).Items).Name);
    }

    [Fact]
    public async Task Duplicate_reuse_and_versions_validate_album_and_can_move_atomically()
    {
        await using var db = await TestDatabase.CreateAsync();
        var imports = new MediaImportService(db.Context);
        var original = Track("Original", Guid.NewGuid(), "Album");
        var saved = await imports.CommitPreparedAsync(original);
        foreach (var request in new[] { Track("Duplicate", path:original.Probe.File.Path),
            Track("Reuse", resolution:MediaImportDuplicateResolution.UseExisting, target:saved.MediaItemId),
            Track("Version", resolution:MediaImportDuplicateResolution.AttachAsVersion, target:saved.MediaItemId) })
            Assert.Equal(DirectMediaImportCommitStatus.Failed, (await imports.CommitPreparedAsync(request)).Status);
        Assert.Equal(1, await db.Context.MediaFiles.CountAsync());
        var destination = Guid.NewGuid();
        var moved = await imports.CommitPreparedAsync(Track("Move", destination, "New album", path:original.Probe.File.Path));
        Assert.Equal(DirectMediaImportCommitStatus.Existing, moved.Status);
        Assert.Equal(destination, ((await db.Context.MusicTracks.SingleAsync()).Membership == null ? (Guid?)null : (await db.Context.MusicTracks.SingleAsync()).Membership.ParentId));
    }

    [Fact]
    public async Task Metadata_moves_and_track_number_updates_preserve_real_album_identity()
    {
        await using var db = await TestDatabase.CreateAsync();
        var original = await new MediaImportService(db.Context).CommitPreparedAsync(Track("Song", Guid.NewGuid(), "Old"));
        var destination = Guid.NewGuid();
        var metadata = new MetadataStore(db.Context);
        await metadata.ApplyItemMetadataAsync(new MetadataItemUpdate { ItemId = original.MediaItemId!.Value, ExpectedRevision = (await metadata.GetItemSnapshotAsync(original.MediaItemId!.Value))!.Revision,
            RelatedRevisions = (await metadata.GetItemSnapshotAsync(original.MediaItemId!.Value))!.RelatedRevisions, NewAlbumDraftId = destination, NewAlbumName = "New", IndexNumber = MetadataValue<int?>.From(7) });
        var track = await db.Context.MusicTracks.AsNoTracking().SingleAsync();
        Assert.Equal(destination, (track.Membership == null ? (Guid?)null : track.Membership.ParentId)); Assert.Equal("New", track.AlbumTitle); Assert.Equal(7, track.TrackNumber);
        await metadata.ApplyItemMetadataAsync(new MetadataItemUpdate { ItemId = destination, ExpectedRevision = (await metadata.GetItemSnapshotAsync(destination))!.Revision,
            People = MetadataValue<IReadOnlyList<MetadataPersonValue>>.From([new("Album artist A", RoleKind.AlbumArtist), new("Album artist B", RoleKind.AlbumArtist, 1)]), ProductionYear = MetadataValue<int?>.From(2026) });
        var album = await new MediaCollectionService(db.Context).GetAsync(destination);
        Assert.Equal(["Album artist A", "Album artist B"], album!.Artists);
        Assert.Equal(2026, album.ProductionYear);

    }

    [Fact]
    public async Task Reclassification_without_album_and_nonempty_album_deletion_are_rejected()
    {
        await using var db = await TestDatabase.CreateAsync();
        var albumId = Guid.NewGuid();
        await new MediaImportService(db.Context).CommitPreparedAsync(Track("Song", albumId, "Album"));
        var collections = new MediaCollectionService(db.Context);
        var track = await db.Context.MusicTracks.SingleAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => DeletionTestActions.RemoveAsync(db.Context, albumId, [track.Id]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DeletionTestActions.DeleteAsync(db.Context, albumId));
        var organization = new MediaOrganizationService(db.Context);
        var input = (await organization.GetItemAsync(track.Id))!;
        var preview = await organization.PreviewAsync(new MediaOrganizationPreviewRequest { Assignments =
            [new MediaOrganizationAssignment { ItemId = track.Id, ExpectedRevision = input.Revision,
                TargetKind = MediaItemKind.Music, Resolution = MediaOrganizationResolutionKind.KeepIndependent }] });
        Assert.False(Assert.Single(preview.Items).IsValid);
    }

    [Fact]
    public async Task Removing_tracks_preserves_files_and_album_and_refreshes_counts_and_paging()
    {
        using var directory = new TempDirectory();
        await using var db = await TestDatabase.CreateAsync();
        var imports = new MediaImportService(db.Context);
        var albumId = Guid.NewGuid();
        var trackIds = new List<Guid>();
        for (var index = 1; index <= 3; index++)
        {
            var path = directory.GetPath($"Track {index}.flac");
            await File.WriteAllTextAsync(path, $"Audio {index}");
            var result = await imports.CommitPreparedAsync(Track($"Track {index}", albumId, "Album", number: index, path: path));
            Assert.Equal(DirectMediaImportCommitStatus.Imported, result.Status);
            trackIds.Add(result.MediaItemId!.Value);
        }

        for (var removeCount = 1; removeCount <= 3; removeCount++)
        {
            Assert.True(await DeletionTestActions.DeleteAsync(db.Context, trackIds[removeCount - 1]));
            Assert.False(await DeletionTestActions.DeleteAsync(db.Context, trackIds[0]));

            db.Context.ChangeTracker.Clear();
            var collections = new MediaCollectionService(db.Context);
            var detail = await collections.GetAsync(albumId);
            Assert.NotNull(detail);
            Assert.Equal(3 - removeCount, detail.ItemCount);
            Assert.Equal(TimeSpan.FromMinutes(3 * (3 - removeCount)), detail.TotalDuration ?? TimeSpan.Zero);
            var page = await collections.GetItemsAsync(new MediaCollectionItemsQuery { CollectionId = albumId, Take = 1 });
            Assert.Equal(3 - removeCount, page.TotalCount);
            var remaining = new List<Guid>();
            while (true)
            {
                remaining.AddRange(page.Items.Select(item => item.Id));
                if (page.NextCursor is null) break;
                page = await collections.GetItemsAsync(new MediaCollectionItemsQuery
                    { CollectionId = albumId, Cursor = page.NextCursor, Take = 1 });
            }
            Assert.Equal(trackIds.Skip(removeCount), remaining);
            Assert.All(await db.Context.MusicTracks.ToListAsync(), track => Assert.Equal(albumId, (track.Membership == null ? (Guid?)null : track.Membership.ParentId)));
            Assert.Equal(3, await db.Context.MediaFiles.CountAsync());
            Assert.Equal(removeCount, await db.Context.MediaFiles.CountAsync(file => !file.VersionParts.Any()));
            for (var index = 1; index <= 3; index++)
                Assert.Equal($"Audio {index}", await File.ReadAllTextAsync(directory.GetPath($"Track {index}.flac")));

            if (removeCount < 3)
                await Assert.ThrowsAsync<InvalidOperationException>(() => DeletionTestActions.DeleteAsync(db.Context, albumId));
            else
            {
                Assert.True(await DeletionTestActions.DeleteAsync(db.Context, albumId));
                Assert.Null(await collections.GetAsync(albumId));
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(105)]
    public async Task Deleting_album_with_tracks_removes_all_pages_and_links_but_preserves_files_and_other_albums(int count)
    {
        using var directory = new TempDirectory();
        await using var db = await TestDatabase.CreateAsync();
        var collections = new MediaCollectionService(db.Context);
        var album = await collections.CreateAsync(MediaItemKind.MusicAlbum, "Same name");
        var imports = new MediaImportService(db.Context);
        var paths = new List<string>();
        var trackIds = new List<Guid>();
        for (var index = 0; index < count; index++)
        {
            var path = directory.GetPath($"track-{index}.flac");
            await File.WriteAllTextAsync(path, "original audio");
            paths.Add(path);
            var result = await imports.CommitPreparedAsync(Track($"Track {index}", existing: album.Id, path: path));
            Assert.Equal(DirectMediaImportCommitStatus.Imported, result.Status);
            trackIds.Add(result.MediaItemId!.Value);
        }
        if (count > 0)
        {
            var path = directory.GetPath("alternate.flac");
            await File.WriteAllTextAsync(path, "original audio");
            paths.Add(path);
            var revision = await db.Context.MediaItems.Where(x => x.Id == trackIds[0]).Select(x => x.Revision).SingleAsync();
            var attached = await imports.CommitPreparedAsync(Track("Alternate", existing: album.Id, path: path,
                resolution: MediaImportDuplicateResolution.AttachAsVersion, target: trackIds[0], expectedRevision: revision));
            Assert.Equal(DirectMediaImportCommitStatus.Imported, attached.Status);
        }
        var otherAlbumId = Guid.NewGuid();
        var other = await imports.CommitPreparedAsync(Track("Keep", otherAlbumId, "Same name"));
        var deletedIds = trackIds.Append(album.Id).ToArray();
        var playlist = new Playlist { Name = "Keep playlist" };
        db.Context.Playlists.Add(playlist);
        foreach (var id in deletedIds)
        {
            db.Context.UserMediaStates.Add(new UserMediaState { ItemId = id, IsFavorite = true, PlayCount = 1 });
            db.Context.LinkedImages.Add(new LinkedImage { ItemId = id, ImageType = LinkedImageType.Primary });
        }
        var sortOrder = 0;
        foreach (var id in trackIds.Append(other.MediaItemId!.Value))
            db.Context.PlaylistItems.Add(new PlaylistItem { PlaylistId = playlist.Id, ItemId = id, SortOrder = sortOrder++ });
        await db.Context.SaveChangesAsync();
        var fileCount = await db.Context.MediaFiles.CountAsync();

        Assert.True(await DeletionTestActions.DeleteAlbumAsync(db.Context, album.Id));
        Assert.False(await DeletionTestActions.DeleteAlbumAsync(db.Context, album.Id));
        Assert.False(await db.Context.MediaItems.AnyAsync(item => deletedIds.Contains(item.Id)));
        Assert.Equal(otherAlbumId, ((await db.Context.MusicTracks.SingleAsync()).Membership == null ? (Guid?)null : (await db.Context.MusicTracks.SingleAsync()).Membership.ParentId));
        Assert.NotNull(await collections.GetAsync(otherAlbumId));
        Assert.Empty(await db.Context.UserMediaStates.ToListAsync());
        Assert.Empty(await db.Context.LinkedImages.ToListAsync());
        Assert.Equal(other.MediaItemId, (await db.Context.PlaylistItems.SingleAsync()).ItemId);
        Assert.Single(await db.Context.Playlists.ToListAsync());
        Assert.Equal(fileCount, await db.Context.MediaFiles.CountAsync());
        Assert.Equal(paths.Count, await db.Context.MediaFiles.CountAsync(file => !file.VersionParts.Any()));
        foreach (var path in paths) Assert.Equal("original audio", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task Album_deletion_failure_rolls_back_track_and_file_changes()
    {
        await using var db = await TestDatabase.CreateAsync();
        var albumId = Guid.NewGuid();
        var imports = new MediaImportService(db.Context);
        await imports.CommitPreparedAsync(Track("One", albumId, "Album"));
        await imports.CommitPreparedAsync(Track("Two", albumId, "Album"));
        await db.Context.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER reject_album_deletion BEFORE DELETE ON MediaItems
            WHEN OLD.ItemKind = 13 BEGIN SELECT RAISE(ABORT, 'Simulated deletion failure'); END;
            """);
        var collections = new MediaCollectionService(db.Context);
        await Assert.ThrowsAsync<DbUpdateException>(() => DeletionTestActions.DeleteAlbumAsync(db.Context, albumId));
        Assert.NotNull(await collections.GetAsync(albumId));
        Assert.Equal(2, await db.Context.MusicTracks.CountAsync(track => (track.Membership == null ? (Guid?)null : track.Membership.ParentId) == albumId));
        Assert.Equal(2, await db.Context.MediaFiles.CountAsync(file => file.VersionParts.Any()));
    }

    [Fact]
    public async Task Album_deletion_rejects_non_album_targets_and_honors_cancellation()
    {
        await using var db = await TestDatabase.CreateAsync();
        var albumId = Guid.NewGuid();
        var imported = await new MediaImportService(db.Context).CommitPreparedAsync(Track("Song", albumId, "Album"));
        var collections = new MediaCollectionService(db.Context);
        await Assert.ThrowsAsync<InvalidOperationException>(() => DeletionTestActions.DeleteAlbumAsync(db.Context, imported.MediaItemId!.Value));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DeletionTestActions.DeleteAlbumAsync(db.Context, albumId, cancellation.Token));
        Assert.Equal(2, await db.Context.MediaItems.CountAsync());
        Assert.Equal(1, await db.Context.MediaFiles.CountAsync(file => file.VersionParts.Any()));
    }

}
