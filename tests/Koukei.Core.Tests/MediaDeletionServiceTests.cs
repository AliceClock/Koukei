using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MediaDeletionServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Preview_rejects_changed_revision_even_when_audit_timestamp_is_unchanged(bool playlist)
    {
        await using var db = await TestDatabase.CreateAsync();
        var movie = new Movie { Name = "Movie" };
        var list = new Playlist { Name = "Playlist" };
        db.Context.AddRange(movie, list); await db.Context.SaveChangesAsync();
        var service = new MediaDeletionService(db.Context);
        var request = new MediaDeletionRequest { Operation = playlist ? MediaDeletionOperation.Playlists : MediaDeletionOperation.LibraryRecords,
            Ids = [playlist ? list.Id : movie.Id] };
        var preview = await service.PreviewAsync(request);
        if (playlist)
            await db.Context.Playlists.Where(value => value.Id == list.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(value => value.Revision, value => value.Revision + 1));
        else
            await db.Context.MediaItems.Where(value => value.Id == movie.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(value => value.Revision, value => value.Revision + 1));
        await Assert.ThrowsAsync<MediaDeletionChangedException>(() => service.DeleteAsync(request, preview.Token));
        Assert.True(await db.Context.MediaItems.AnyAsync(value => value.Id == movie.Id));
        Assert.True(await db.Context.Playlists.AnyAsync(value => value.Id == list.Id));
        var fresh = await service.PreviewAsync(request);
        Assert.NotEqual(preview.Token, fresh.Token);
        await service.DeleteAsync(request, fresh.Token);
    }

    [Fact]
    public async Task Deleting_one_shared_file_owner_preserves_files_attachments_and_other_version()
    {
        await using var db = await TestDatabase.CreateAsync();
        var file = new MediaFile { Path = "shared.mkv"  };
        var subtitle = new MediaFile { Path = "shared.srt"  };
        var first = new Movie { Name = "First", Versions = [MediaVersion.ForFile(file.Id)] };
        var second = new Movie { Name = "Second", Versions = [MediaVersion.ForFile(file.Id)] };
        db.Context.AddRange(file, subtitle, first, second);
        db.Context.Add(new FileAttachment { OwnerFileId = file.Id, AttachmentFileId = subtitle.Id,
            Role = Koukei.Data.Enums.MediaFileRole.Subtitle });
        await db.Context.SaveChangesAsync();
        var service = new MediaDeletionService(db.Context);
        var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = [first.Id] };
        var preview = await service.PreviewAsync(request);
        Assert.Equal(2, preview.FileCount);
        await service.DeleteAsync(request, preview.Token);
        Assert.Equal(second.Id, (await db.Context.MediaItems.SingleAsync()).Id);
        Assert.Equal(second.Id, (await db.Context.MediaVersions.SingleAsync()).ItemId);
        Assert.Equal(file.Id, (await db.Context.VersionParts.SingleAsync()).FileId);
        Assert.Equal(2, await db.Context.MediaFiles.CountAsync());
        Assert.Equal(subtitle.Id, (await db.Context.FileAttachments.SingleAsync()).AttachmentFileId);
        var lastOwner = new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = [second.Id] };
        var lastPreview = await service.PreviewAsync(lastOwner);
        await service.DeleteAsync(lastOwner, lastPreview.Token);
        db.Context.ChangeTracker.Clear();
        Assert.Empty(await db.Context.MediaItems.ToArrayAsync());
        Assert.Empty(await db.Context.MediaVersions.ToArrayAsync());
        Assert.Empty(await db.Context.VersionParts.ToArrayAsync());
        Assert.Equal(2, await db.Context.MediaFiles.CountAsync());
        Assert.Equal(subtitle.Id, (await db.Context.FileAttachments.SingleAsync()).AttachmentFileId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Overlapping_hierarchy_targets_are_deduplicated_and_scope_controls_member_deletion(bool deleteMedia)
    {
        await using var db = await TestDatabase.CreateAsync();
        var series = new TvSeries { Name = "Series" };
        var season = new TvSeason { Name = "Season", Membership =Koukei.Data.Entities.MediaMembership.Create(series.Id) };
        // Follow direct containment even when the cached ancestor is missing.
        var episode = new TvEpisode { Name = "Episode", Membership =Koukei.Data.Entities.MediaMembership.Create(season.Id) };
        var directEpisode = new TvEpisode { Name = "Special", Membership =Koukei.Data.Entities.MediaMembership.Create(series.Id)};
        var unrelated = new Movie { Name = "Keep" };
        db.Context.AddRange(series, season, episode, directEpisode, unrelated);
        await db.Context.SaveChangesAsync();
        var service = new MediaDeletionService(db.Context);
        var request = new MediaDeletionRequest
        {
            Operation = deleteMedia ? MediaDeletionOperation.LibraryRecords : MediaDeletionOperation.CollectionStructure,
            Ids = [season.Id, series.Id, series.Id]
        };

        var preview = await service.PreviewAsync(request);
        Assert.Equal(2, preview.CollectionCount);
        Assert.Equal(deleteMedia ? 2 : 0, preview.MediaCount);
        Assert.Equal(deleteMedia ? 0 : 2, preview.PreservedMediaCount);
        var result = await service.DeleteAsync(request, preview.Token);
        Assert.Equal(deleteMedia ? 4 : 2, result.DeletedMediaIds.Count);
        Assert.Empty(await db.Context.TvSeries.ToListAsync());
        Assert.Empty(await db.Context.TvSeasons.ToListAsync());
        var episodes = await db.Context.TvEpisodes.ToListAsync();
        Assert.Equal(deleteMedia ? 0 : 2, episodes.Count);
        Assert.All(episodes, item => { Assert.Null((item.Ancestry == null ? (Guid?)null : item.Ancestry.RootId)); Assert.Null((item.Membership == null ? (Guid?)null : item.Membership.ParentId)); });
        Assert.True(await db.Context.Movies.AnyAsync(item => item.Id == unrelated.Id));
    }

    [Fact]
    public async Task Album_and_mixed_media_delete_together_with_exact_preview_counts()
    {
        await using var db = await TestDatabase.CreateAsync();
        var album = new MusicAlbum { Name = "Album" };
        var track = new Music { Name = "Track", Membership =Koukei.Data.Entities.MediaMembership.Create(album.Id) };
        var movie = new Movie { Name = "Movie" };
        var keep = new MusicAlbum { Name = "Album" };
        db.Context.AddRange(album, track, movie, keep);
        await db.Context.SaveChangesAsync();
        var service = new MediaDeletionService(db.Context);
        var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = [album.Id, track.Id, movie.Id] };
        var preview = await service.PreviewAsync(request);
        Assert.Equal(2, preview.MediaCount);
        Assert.Equal(1, preview.CollectionCount);
        var result = await service.DeleteAsync(request, preview.Token);
        Assert.Equal(new[] { album.Id, track.Id, movie.Id }.Order(), result.DeletedMediaIds.Order());
        Assert.Equal(keep.Id, (await db.Context.MediaItems.SingleAsync()).Id);
    }

    [Fact]
    public async Task New_album_member_invalidates_confirmation_without_deleting_anything()
    {
        await using var db = await TestDatabase.CreateAsync();
        var album = new MusicAlbum { Name = "Album" };
        db.Context.Add(album);
        await db.Context.SaveChangesAsync();
        var service = new MediaDeletionService(db.Context);
        var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = [album.Id] };
        var preview = await service.PreviewAsync(request);
        db.Context.Add(new Music { Name = "Added after preview", Membership =Koukei.Data.Entities.MediaMembership.Create(album.Id) });
        await db.Context.SaveChangesAsync();

        await Assert.ThrowsAsync<MediaDeletionChangedException>(() => service.DeleteAsync(request, preview.Token));
        Assert.Equal(2, await db.Context.MediaItems.CountAsync());
        var refreshed = await service.PreviewAsync(request);
        Assert.Equal(1, refreshed.MediaCount);
        await service.DeleteAsync(request, refreshed.Token);
        Assert.Empty(await db.Context.MediaItems.ToListAsync());
    }

    [Fact]
    public async Task Nonempty_album_cannot_be_deleted_as_structure_or_detached_from_tracks()
    {
        await using var db = await TestDatabase.CreateAsync();
        var album = new MusicAlbum { Name = "Album" };
        var track = new Music { Name = "Track", Membership =Koukei.Data.Entities.MediaMembership.Create(album.Id) };
        db.Context.AddRange(album, track);
        await db.Context.SaveChangesAsync();
        var service = new MediaDeletionService(db.Context);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewAsync(new MediaDeletionRequest
            { Operation = MediaDeletionOperation.CollectionStructure, Ids = [album.Id] }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewAsync(new MediaDeletionRequest
            { Operation = MediaDeletionOperation.CollectionMembership, OwnerId = album.Id, Ids = [track.Id] }));
        Assert.Equal(album.Id, ((await db.Context.MusicTracks.SingleAsync()).Membership == null ? (Guid?)null : (await db.Context.MusicTracks.SingleAsync()).Membership.ParentId));
    }

    [Fact]
    public async Task Removing_season_structure_keeps_episodes_attached_to_the_series()
    {
        await using var db = await TestDatabase.CreateAsync();
        var series = new TvSeries { Name = "Series" };
        var season = new TvSeason { Name = "Season", Membership =Koukei.Data.Entities.MediaMembership.Create(series.Id) };
        var episode = new TvEpisode { Name = "Episode", Membership =Koukei.Data.Entities.MediaMembership.Create(season.Id)};
        db.Context.AddRange(series, season, episode);
        await db.Context.SaveChangesAsync();
        var service = new MediaDeletionService(db.Context);
        var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.CollectionStructure, Ids = [season.Id] };
        var preview = await service.PreviewAsync(request);
        Assert.Equal(1, preview.PreservedMediaCount);
        await service.DeleteAsync(request, preview.Token);
        var stored = await db.Context.TvEpisodes.SingleAsync();
        Assert.Equal(series.Id, (stored.Membership == null ? (Guid?)null : stored.Membership.ParentId));
        Assert.Equal(series.Id, (stored.Ancestry == null ? (Guid?)null : stored.Ancestry.RootId));
    }

    [Theory]
    [InlineData(MediaDeletionOperation.Playlists)]
    [InlineData(MediaDeletionOperation.PlaylistMembership)]
    [InlineData(MediaDeletionOperation.ClearPlaylist)]
    public async Task Playlist_operations_preserve_media_and_other_playlists(MediaDeletionOperation operation)
    {
        await using var db = await TestDatabase.CreateAsync();
        var movie = new Movie { Name = "Movie" };
        var secondMovie = new Movie { Name = "Second" };
        var playlist = new Playlist { Name = "Selected" };
        var other = new Playlist { Name = "Other" };
        var entry = new PlaylistItem { PlaylistId = playlist.Id, ItemId = movie.Id, SortOrder = 0 };
        var second = new PlaylistItem { PlaylistId = playlist.Id, ItemId = secondMovie.Id, SortOrder = 1 };
        db.Context.AddRange(movie, secondMovie, playlist, other, entry, second,
            new UserMediaState { ItemId = movie.Id, IsFavorite = true, PlayCount = 7 },
            new PlaylistItem { PlaylistId = other.Id, ItemId = movie.Id, SortOrder = 0 });
        await db.Context.SaveChangesAsync();
        var service = new MediaDeletionService(db.Context);
        var request = new MediaDeletionRequest
        {
            Operation = operation,
            OwnerId = operation == MediaDeletionOperation.Playlists ? null : playlist.Id,
            Ids = operation == MediaDeletionOperation.Playlists ? [playlist.Id] : operation == MediaDeletionOperation.PlaylistMembership ? [entry.Id] : []
        };
        var preview = await service.PreviewAsync(request);
        Assert.Equal(operation == MediaDeletionOperation.PlaylistMembership ? 1 : 2, preview.MembershipCount);
        Assert.Equal(0, preview.MediaCount);
        Assert.Empty((await service.DeleteAsync(request, preview.Token)).DeletedMediaIds);
        Assert.True(await db.Context.Movies.AnyAsync(item => item.Id == movie.Id));
        var state = await db.Context.UserMediaStates.SingleAsync(item => item.ItemId == movie.Id);
        Assert.True(state.IsFavorite);
        Assert.Equal(7, state.PlayCount);
        Assert.Equal(1, await db.Context.PlaylistItems.CountAsync(item => item.PlaylistId == other.Id));
        var remaining = await db.Context.PlaylistItems.Where(item => item.PlaylistId == playlist.Id).ToListAsync();
        Assert.Equal(operation == MediaDeletionOperation.PlaylistMembership ? 1 : 0, remaining.Count);
        if (remaining.Count > 0) Assert.Equal(0, remaining[0].SortOrder);
        Assert.Equal(operation != MediaDeletionOperation.Playlists, await db.Context.Playlists.AnyAsync(item => item.Id == playlist.Id));
    }

    [Fact]
    public async Task Foreign_playlist_entry_and_changed_clear_scope_are_rejected()
    {
        await using var db = await TestDatabase.CreateAsync();
        var movie = new Movie { Name = "Movie" };
        var selected = new Playlist { Name = "Selected" };
        var other = new Playlist { Name = "Other" };
        var entry = new PlaylistItem { PlaylistId = other.Id, ItemId = movie.Id };
        db.Context.AddRange(movie, selected, other, entry);
        await db.Context.SaveChangesAsync();
        var service = new MediaDeletionService(db.Context);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.PreviewAsync(new MediaDeletionRequest
            { Operation = MediaDeletionOperation.PlaylistMembership, OwnerId = selected.Id, Ids = [entry.Id] }));
        var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.ClearPlaylist, OwnerId = selected.Id };
        var preview = await service.PreviewAsync(request);
        db.Context.Add(new PlaylistItem { PlaylistId = selected.Id, ItemId = movie.Id });
        await db.Context.SaveChangesAsync();
        await Assert.ThrowsAsync<MediaDeletionChangedException>(() => service.DeleteAsync(request, preview.Token));
        Assert.Equal(2, await db.Context.PlaylistItems.CountAsync());
    }

    [Fact]
    public async Task Batch_structure_failure_rolls_back_earlier_success_and_preserves_members()
    {
        await using var db = await TestDatabase.CreateAsync();
        var first = new MovieSeries { Id = Guid.Parse("00000000-0000-0000-0000-000000000001"), Name = "First" };
        var last = new MovieSeries { Id = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"), Name = "Reject" };
        var movie = new Movie { Name = "Member",Membership =Koukei.Data.Entities.MediaMembership.Create(first.Id)};
        db.Context.AddRange(first, last, movie);
        await db.Context.SaveChangesAsync();
        await db.Context.Database.ExecuteSqlRawAsync("CREATE TRIGGER reject_delete BEFORE DELETE ON MediaItems WHEN OLD.Name = 'Reject' BEGIN SELECT RAISE(ABORT, 'test failure'); END;");
        var service = new MediaDeletionService(db.Context);
        var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.CollectionStructure, Ids = [first.Id, last.Id] };
        var preview = await service.PreviewAsync(request);
        await Assert.ThrowsAsync<DbUpdateException>(() => service.DeleteAsync(request, preview.Token));
        Assert.Equal(3, await db.Context.MediaItems.CountAsync());
        Assert.Equal(first.Id, ((await db.Context.Movies.SingleAsync()).Membership == null ? (Guid?)null : (await db.Context.Movies.SingleAsync()).Membership.ParentId));
        Assert.False(db.Context.ChangeTracker.HasChanges());
    }

    [Fact]
    public async Task Member_removal_validates_collection_ownership_and_preserves_library_records()
    {
        await using var db = await TestDatabase.CreateAsync();
        var collection = new MovieSeries { Name = "Collection" };
        var movie = new Movie { Name = "Member",Membership =Koukei.Data.Entities.MediaMembership.Create(collection.Id)};
        var other = new Movie { Name = "Other" };
        db.Context.AddRange(collection, movie, other);
        await db.Context.SaveChangesAsync();
        var service = new MediaDeletionService(db.Context);
        var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.CollectionMembership, OwnerId = collection.Id, Ids = [movie.Id] };
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewAsync(request with { Ids = [movie.Id, other.Id] }));
        var preview = await service.PreviewAsync(request);
        Assert.Equal(1, preview.MembershipCount);
        await service.DeleteAsync(request, preview.Token);
        Assert.Equal(3, await db.Context.MediaItems.CountAsync());
        Assert.Null(((await db.Context.Movies.SingleAsync(item => item.Id == movie.Id)).Membership == null ? (Guid?)null : (await db.Context.Movies.SingleAsync(item => item.Id == movie.Id)).Membership.ParentId));
    }

    [Fact]
    public async Task Cancellation_and_changed_request_leave_database_untouched()
    {
        await using var db = await TestDatabase.CreateAsync();
        var first = new Movie { Name = "First" };
        var second = new Movie { Name = "Second" };
        db.Context.AddRange(first, second);
        await db.Context.SaveChangesAsync();
        var service = new MediaDeletionService(db.Context);
        var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = [first.Id] };
        var preview = await service.PreviewAsync(request);
        await Assert.ThrowsAsync<MediaDeletionChangedException>(() => service.DeleteAsync(request with { Ids = [first.Id, second.Id] }, preview.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.DeleteAsync(request, preview.Token, new CancellationToken(true)));
        Assert.Equal(2, await db.Context.MediaItems.CountAsync());
    }

    [Fact]
    public async Task A_target_removed_during_confirmation_cancels_the_entire_batch()
    {
        await using var db = await TestDatabase.CreateAsync();
        var first = new Movie { Name = "First" };
        var second = new Movie { Name = "Second" };
        db.Context.AddRange(first, second);
        await db.Context.SaveChangesAsync();
        var service = new MediaDeletionService(db.Context);
        var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = [first.Id, second.Id] };
        var preview = await service.PreviewAsync(request);
        db.Context.Remove(second);
        await db.Context.SaveChangesAsync();
        await Assert.ThrowsAsync<MediaDeletionChangedException>(() => service.DeleteAsync(request, preview.Token));
        Assert.Equal(first.Id, (await db.Context.Movies.SingleAsync()).Id);
    }
}
