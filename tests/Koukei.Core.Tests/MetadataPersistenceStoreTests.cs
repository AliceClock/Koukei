using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MetadataPersistenceStoreTests
{
    [Fact]
    public async Task Apply_is_field_aware_and_preserves_identity_file_playback_playlist_stream_and_collection_relations()
    {
        using var directory = new TempDirectory();
        await using var context = SqliteTestDatabase.CreateContext(directory.GetPath("metadata.db"));
        await context.Database.MigrateAsync();
        var imagePath = new ArtworkAssetStore(context).ResolvePath("Images/poster.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(imagePath)!);
        await File.WriteAllBytesAsync(imagePath, [0xff, 0xd8, 0xff, 0xe0, 1, 2, 3, 4]);
        var series = new MovieSeries { Name = "Collection" };
        var movie = new Movie
        {
            Name = "File name"        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(series)}.WithMediaFile(@"C:\media\movie.mkv", fileSize: 1234, container: "matroska");
        var mediaFile = movie.Versions.SelectMany(version => version.Parts).Select(part => part.File).Single();
        var stream = new VideoStreamInfo
        {
            MediaFile = mediaFile,
            MediaFileId = mediaFile.Id,
            StreamIndex = 0,
            Codec = "h264",
            Width = 1920,
            Height = 1080
        };
        mediaFile.MediaStreams.Add(stream);
        var playlist = new Playlist { Name = "Watch later" };
        var playlistItem = new PlaylistItem
        {
            Playlist = playlist,
            Item = movie,
            SortOrder = 0
        };
        var state = new UserMediaState
        {
            Item = movie,
            IsFavorite = true,
            UserRating = 5,
            PlayCount = 3
        };
        movie.Versions.Single().UserState = new() { Part = movie.Versions.Single().Parts.Single(), PlaybackPositionTicks = 4567 };
        context.AddRange(series, movie, playlist, playlistItem, state);
        await context.SaveChangesAsync();
        var originalSaved = movie.DateLastSaved;

        var store = new MetadataStore(context);
        var result = await store.ApplyItemMetadataAsync(new MetadataItemUpdate
        {
            ItemId = movie.Id,
            ExpectedRevision = movie.Revision,
            Name = MetadataValue<string?>.From("Matched movie"),
            Overview = MetadataValue<string?>.From("Provider overview"),
            Tagline = MetadataValue<string?>.From("The signal returns."),
            OfficialRating = MetadataValue<string?>.From("PG-13"),
            ProductionYear = MetadataValue<int?>.From(2025),
            PremiereDate = MetadataValue<DateOnly?>.From(new DateOnly(2025, 2, 3)),
            Genres = MetadataValue<IReadOnlyList<string>>.From(["Drama", "Mystery"]),
            People = MetadataValue<IReadOnlyList<MetadataPersonValue>>.From(
            [
                new MetadataPersonValue("Director", RoleKind.Director),
                new MetadataPersonValue("Lead", RoleKind.Actor, 1, RoleName: "Captain")
            ]),
            ExternalIdsToUpsert =
            [
                new MetadataExternalIdValue("TMDB", "123", "https://www.themoviedb.org/movie/123", true)
            ],
            FieldSourcesToUpsert =
            [
                new MetadataFieldSourceValue(
                    MetadataField.Name,
                    MetadataSourceKind.RemoteProvider,
                    "TMDB",
                    "123",
                    "payload-hash")
            ],
            FieldsToLock = [MetadataField.Overview],
            ImagesToUpsert =
            [
                new MetadataImageWrite(
                    LinkedImageType.Primary,
                    0,
                    imagePath,
                    MetadataImageSourceKind.RemoteProvider,
                    "TMDB",
                    "https://image.tmdb.org/poster.jpg",
                    1000,
                    1500,
                    "zh-CN",
                    "image-hash",
                    true, "image/jpeg")
            ]
        });

        context.ChangeTracker.Clear();
        var persisted = await context.Movies.AsNoTracking().SingleAsync(entity => entity.Id == movie.Id);
        var persistedFile = await context.MediaFiles.AsNoTracking()
            .SingleAsync(entity => entity.VersionParts.Any(part => part.Version.ItemId == movie.Id));
        var persistedStream = await context.VideoStreams.AsNoTracking()
            .SingleAsync(entity => entity.Id == stream.Id);
        var persistedState = await context.UserMediaStates.AsNoTracking()
            .SingleAsync(entity => entity.ItemId == movie.Id);
        var persistedPlaylistItem = await context.PlaylistItems.AsNoTracking()
            .SingleAsync(entity => entity.Id == playlistItem.Id);

        Assert.Equal(movie.Id, result.ItemId);
        Assert.Equal("Matched movie", persisted.Name);
        Assert.Equal("The signal returns.", persisted.Tagline);
        Assert.Equal("PG-13", persisted.OfficialRating);
        Assert.Equal(Path.GetFullPath(@"C:\media\movie.mkv"), persistedFile.Path);
        Assert.Equal(1234, persistedFile.FileSize);
        Assert.Equal("matroska", persistedFile.Container);
        Assert.Equal(series.Id, (persisted.Membership == null ? (Guid?)null : persisted.Membership.ParentId));
        Assert.Equal("h264", persistedStream.Codec);
        Assert.Equal(1920, persistedStream.Width);
        Assert.True(persistedState.IsFavorite);
        Assert.Equal(3, persistedState.PlayCount);
        Assert.Equal(4567, persisted.GetPlaybackPositionTicks());
        Assert.Equal(movie.Id, persistedPlaylistItem.ItemId);

        var snapshot = await store.GetItemSnapshotAsync(movie.Id);
        Assert.NotNull(snapshot);
        Assert.Equal("Matched movie", snapshot.Name);
        Assert.Equal(new DateOnly(2025, 2, 3), snapshot.PremiereDate);
        Assert.Equal(["Drama", "Mystery"], snapshot.Genres);
        Assert.Contains(snapshot.People, value => value.Name == "Director" && value.Role == RoleKind.Director);
        Assert.Contains(snapshot.People, value => value.Name == "Lead" && value.RoleName == "Captain");
        Assert.Contains(snapshot.ExternalIds, value => value.ProviderKey == "tmdb" && value.ExternalId == "123");
        Assert.Contains(snapshot.FieldLocks, value => value.Field == MetadataField.Overview);
        Assert.Contains(snapshot.FieldSources, value =>
            value.Field == MetadataField.Name &&
            value.ProviderKey == "tmdb" &&
            value.PayloadHash == "payload-hash");
        var poster = Assert.Single(snapshot.Images);
        Assert.Equal("tmdb", poster.ProviderKey);
        Assert.Equal(1000, poster.Width);
        Assert.True(poster.IsUserSelected);
        Assert.Equal(imagePath, poster.Path);
        Assert.Equal(64, poster.ContentHash!.Length);
        Assert.Single(await context.MediaArtwork.ToListAsync());
        Assert.Single(await context.ArtworkAssets.ToListAsync());
        Assert.Empty(await context.LinkedImages.ToListAsync());
        Assert.Single(await context.MediaFiles.ToListAsync());
        await store.ApplyItemMetadataAsync(new MetadataItemUpdate
        {
            ItemId = movie.Id, ExpectedRevision = snapshot.Revision,
            ImageSlotsToRemove = [new(LinkedImageType.Primary, 0)]
        });
        context.ChangeTracker.Clear();
        Assert.Empty((await store.GetItemSnapshotAsync(movie.Id))!.Images);
        Assert.Empty(await context.MediaArtwork.ToListAsync());
        Assert.Single(await context.ArtworkAssets.ToListAsync());
        Assert.True(File.Exists(imagePath));
    }

    [Fact]
    public async Task Locked_or_stale_updates_fail_without_writing_any_metadata_changes()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var movie = new Movie { Name = "Original", Overview = "Manual" };
        context.Movies.Add(movie);
        await context.SaveChangesAsync();
        var store = new MetadataStore(context);
        await store.SetFieldLocksAsync(movie.Id, (await store.GetItemSnapshotAsync(movie.Id))!.Revision, [MetadataField.Overview]);
        context.ChangeTracker.Clear();
        var snapshot = await store.GetItemSnapshotAsync(movie.Id);
        Assert.NotNull(snapshot);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ApplyItemMetadataAsync(
            new MetadataItemUpdate
            {
                ItemId = movie.Id,
                ExpectedRevision = snapshot.Revision,
                Overview = MetadataValue<string?>.From("Remote"),
                ExternalIdsToUpsert = [new MetadataExternalIdValue("tmdb", "123")]
            }));

        context.ChangeTracker.Clear();
        Assert.Equal("Manual", await context.Movies
            .Where(entity => entity.Id == movie.Id)
            .Select(entity => entity.Overview)
            .SingleAsync());
        Assert.Empty(await context.MediaMetadataExternalIds.Where(entity => entity.ItemId == movie.Id).ToListAsync());

        var current = await context.Movies.SingleAsync(entity => entity.Id == movie.Id);
        current.Name = "User edit";
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => store.ApplyItemMetadataAsync(
            new MetadataItemUpdate
            {
                ItemId = movie.Id,
                ExpectedRevision = snapshot.Revision,
                Name = MetadataValue<string?>.From("Stale provider value")
            }));

        context.ChangeTracker.Clear();
        Assert.Equal("User edit", await context.Movies
            .Where(entity => entity.Id == movie.Id)
            .Select(entity => entity.Name)
            .SingleAsync());
    }

    [Fact]
    public async Task Explicit_set_operations_replace_provider_ids_and_field_locks_deterministically()
    {
        await using var database = await TestDatabase.CreateAsync();
        var movie = new Movie { Name = "Movie" };
        database.Context.Movies.Add(movie);
        await database.Context.SaveChangesAsync();
        var store = new MetadataStore(database.Context);

        await store.SetExternalIdsAsync(movie.Id, (await store.GetItemSnapshotAsync(movie.Id))!.Revision,
        [
            new MetadataExternalIdValue("TMDB", "one"),
            new MetadataExternalIdValue("tmdb", "two"),
            new MetadataExternalIdValue("IMDB", "tt0001")
        ]);
        await store.SetFieldLocksAsync(movie.Id, (await store.GetItemSnapshotAsync(movie.Id))!.Revision, [MetadataField.Name, MetadataField.Images]);
        await store.SetExternalIdsAsync(movie.Id, (await store.GetItemSnapshotAsync(movie.Id))!.Revision, [new MetadataExternalIdValue("tmdb", "three")]);
        await store.SetFieldLocksAsync(movie.Id, (await store.GetItemSnapshotAsync(movie.Id))!.Revision, [MetadataField.Name]);

        database.Context.ChangeTracker.Clear();
        var snapshot = await store.GetItemSnapshotAsync(movie.Id);
        Assert.NotNull(snapshot);
        var provider = Assert.Single(snapshot.ExternalIds);
        Assert.Equal("tmdb", provider.ProviderKey);
        Assert.Equal("three", provider.ExternalId);
        var fieldLock = Assert.Single(snapshot.FieldLocks);
        Assert.Equal(MetadataField.Name, fieldLock.Field);
    }

    [Fact]
    public async Task Snapshot_and_scope_resolution_include_managed_location_audio_lookup_and_collection_hierarchy()
    {
        await using var database = await TestDatabase.CreateAsync();
        var library = new MediaLibrary { Name = "Music", ItemKind = MediaItemKind.Music };
        var root = new MediaLibraryRoot
        {
            MediaLibrary = library,
            Name = "Music root",
            Path = @"C:\music"
        };
        var album = new MusicAlbum { Name = "Album" };
        var first = new Music
        {
            Name = "Track 1",
            AlbumTitle = "Old album"
,Membership = Koukei.Data.Entities.MediaMembership.ForParent(album)        }.WithMediaFile(@"C:\music\track1.flac", root);
        var second = new Music
        {
            Name = "Track 2",Membership = Koukei.Data.Entities.MediaMembership.ForParent(album)}.WithMediaFile(@"C:\music\track2.flac", root);
        database.Context.AddRange(library, root, album, first, second);
        first.LibraryMemberships.Clear();
        second.LibraryMemberships.Clear();
        first.LibraryMemberships.Add(new LibraryMembership { Library = library, LibraryId = library.Id });
        second.LibraryMemberships.Add(new LibraryMembership { Library = library, LibraryId = library.Id });
        await database.Context.SaveChangesAsync();
        var store = new MetadataStore(database.Context);

        database.Context.ChangeTracker.Clear();
        var snapshot = await store.GetItemSnapshotAsync(first.Id);
        Assert.NotNull(snapshot);
        Assert.Equal(@"C:\music\track1.flac", snapshot.Path);
        Assert.Equal(library.Id, snapshot.LibraryId);
        Assert.Equal([library.Id], snapshot.LibraryIds);
        Assert.Equal(root.Id, snapshot.RootId);
        Assert.Equal(album.Id, snapshot.ParentId);
        Assert.Equal(album.Id, snapshot.RootAncestorId);
        Assert.Null(snapshot.Artist);
        Assert.Equal("Old album", snapshot.Album);

        await Assert.ThrowsAsync<MetadataPersonIdentityException>(() => store.ApplyItemMetadataAsync(new MetadataItemUpdate
        {
            ItemId = first.Id,
            ExpectedRevision = snapshot.Revision, RelatedRevisions = snapshot.RelatedRevisions,
            Artist = MetadataValue<string?>.From("New artist"),
            Album = MetadataValue<string?>.From("New album")
        }));
        Assert.Equal("Old album", (await store.GetItemSnapshotAsync(first.Id))!.Album);
        await store.ApplyItemMetadataAsync(new MetadataItemUpdate
        {
            ItemId = first.Id, ExpectedRevision = snapshot.Revision, RelatedRevisions = snapshot.RelatedRevisions,
            Album = MetadataValue<string?>.From("New album")
        });
        database.Context.ChangeTracker.Clear();
        var updated = await database.Context.MusicTracks.AsNoTracking().SingleAsync(entity => entity.Id == first.Id);
        Assert.Null(Koukei.Data.Services.MediaCreditProjection.Artist(updated));
        Assert.Null((await store.GetItemSnapshotAsync(first.Id))!.Artist);
        Assert.Equal("Album", updated.AlbumTitle);
        Assert.Equal(album.Id, (updated.Membership == null ? (Guid?)null : updated.Membership.ParentId));

        var libraryScope = await store.ResolveRefreshItemIdsAsync(library.Id, null, includeChildren: true);
        Assert.Equal(3, libraryScope.Count);
        Assert.Equal(album.Id, libraryScope[0]);
        Assert.Contains(album.Id, libraryScope);
        Assert.Contains(first.Id, libraryScope);
        Assert.Contains(second.Id, libraryScope);

        var collectionOnly = await store.ResolveRefreshItemIdsAsync(null, album.Id, includeChildren: false);
        Assert.Equal([album.Id], collectionOnly);
        var collectionTree = await store.ResolveRefreshItemIdsAsync(null, album.Id, includeChildren: true);
        Assert.Equal(3, collectionTree.Count);
        Assert.Equal(album.Id, collectionTree[0]);
        Assert.Contains(first.Id, collectionTree);
        Assert.Contains(second.Id, collectionTree);
    }

    [Fact]
    public async Task Failed_metadata_job_can_be_resolved_by_keeping_local_information()
    {
        await using var database = await TestDatabase.CreateAsync();
        var movie = new Movie { Name = "Local movie" };
        database.Context.Movies.Add(movie);
        await database.Context.SaveChangesAsync();
        var store = new MetadataStore(database.Context);
        var job = await store.CreateRefreshJobAsync(new MetadataRefreshJobCreate(null,
            MetadataRefreshTrigger.Import, MetadataRefreshMode.FillMissing, [movie.Id]));
        await store.StartRefreshJobAsync(job.Id);
        await store.UpdateRefreshJobItemAsync(job.Id,
            new MetadataRefreshJobItemUpdate(movie.Id, MetadataRefreshItemStatus.Failed, ErrorMessage: "offline"));
        Assert.False(await store.CompleteAwaitingRefreshJobItemAsync(job.Id, movie.Id));
        await store.CompleteRefreshJobAsync(job.Id, MetadataRefreshJobStatus.Failed);
        Assert.True(await store.CompleteAwaitingRefreshJobItemAsync(job.Id, movie.Id, "{\"Reviewed\":true}"));
        database.Context.ChangeTracker.Clear();
        var completed = await store.GetRefreshJobAsync(job.Id);
        Assert.Equal(MetadataRefreshJobStatus.Completed, completed!.Status);
        Assert.Equal(0, completed.FailedItems);
        Assert.Equal("Local movie", (await database.Context.Movies.FindAsync(movie.Id))!.Name);
    }

    [Fact]
    public async Task Keeping_one_interrupted_item_does_not_complete_other_pending_items()
    {
        await using var database = await TestDatabase.CreateAsync();
        var first = new Movie { Name = "First local movie" };
        var second = new Movie { Name = "Second local movie" };
        database.Context.Movies.AddRange(first, second);
        await database.Context.SaveChangesAsync();
        var store = new MetadataStore(database.Context);
        var job = await store.CreateRefreshJobAsync(new MetadataRefreshJobCreate(null,
            MetadataRefreshTrigger.Import, MetadataRefreshMode.FillMissing, [first.Id, second.Id]));
        await store.StartRefreshJobAsync(job.Id);
        await store.CompleteRefreshJobAsync(job.Id, MetadataRefreshJobStatus.Interrupted);
        Assert.True(await store.CompleteAwaitingRefreshJobItemAsync(job.Id, first.Id));
        Assert.Equal(MetadataRefreshJobStatus.Interrupted, (await store.GetRefreshJobAsync(job.Id))!.Status);
        Assert.True(await store.CompleteAwaitingRefreshJobItemAsync(job.Id, second.Id));
        Assert.Equal(MetadataRefreshJobStatus.Completed, (await store.GetRefreshJobAsync(job.Id))!.Status);
    }

    [Fact]
    public async Task Reviewed_ambiguous_job_item_closes_the_terminal_job_without_reopening_it()
    {
        await using var database = await TestDatabase.CreateAsync();
        var movie = new Movie { Name = "Ambiguous movie" };
        database.Context.Movies.Add(movie);
        await database.Context.SaveChangesAsync();
        var store = new MetadataStore(database.Context);

        var job = await store.CreateRefreshJobAsync(new MetadataRefreshJobCreate(
            null,
            MetadataRefreshTrigger.Manual,
            MetadataRefreshMode.UpdateIdentified,
            [movie.Id]));
        await store.StartRefreshJobAsync(job.Id);
        await store.UpdateRefreshJobItemAsync(
            job.Id,
            new MetadataRefreshJobItemUpdate(
                movie.Id,
                MetadataRefreshItemStatus.AwaitingConfirmation,
                "tmdb",
                "123",
                0.91));
        await store.CompleteRefreshJobAsync(
            job.Id,
            MetadataRefreshJobStatus.CompletedWithErrors,
            "0 item(s) failed and 1 item(s) require confirmation.");

        Assert.True(await store.CompleteAwaitingRefreshJobItemAsync(
            job.Id,
            movie.Id,
            "{\"Reviewed\":true}"));
        Assert.False(await store.CompleteAwaitingRefreshJobItemAsync(job.Id, movie.Id));

        database.Context.ChangeTracker.Clear();
        var reviewed = await store.GetRefreshJobAsync(job.Id);
        Assert.NotNull(reviewed);
        Assert.Equal(MetadataRefreshJobStatus.Completed, reviewed.Status);
        Assert.Equal(1, reviewed.CompletedItems);
        Assert.Equal(0, reviewed.AmbiguousItems);
        Assert.Null(reviewed.ErrorMessage);
        var reviewedItem = Assert.Single(reviewed.Items);
        Assert.Equal(MetadataRefreshItemStatus.Completed, reviewedItem.Status);
        Assert.NotNull(reviewedItem.CompletedAt);
        Assert.Null(reviewedItem.ErrorMessage);
    }
}
