using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Audio.Radio;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

using VideoItem = Koukei.Data.Entities.Video.Video;

namespace Koukei.Core.Tests;

public sealed class MediaCollectionServiceTests
{
    [Fact]
    public async Task Detail_reports_maximum_season_number_from_all_direct_seasons()
    {
        await using var database = await TestDatabase.CreateAsync();
        var series = new TvSeries { Name = "Same" };
        var other = new TvSeries { Name = "Same" };
        database.Context.AddRange(series, other);
        database.Context.AddRange(Enumerable.Range(1, 205).Select(number => new TvSeason
        {
            Name = "Season", IndexNumber = number, Membership = MediaMembership.ForParent(series)
        }));
        database.Context.AddRange(
            new TvSeason { Name = "Unknown", Membership = MediaMembership.ForParent(series) },
            new TvSeason { Name = "Other", IndexNumber = 999, Membership = MediaMembership.ForParent(other) });
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var service = new MediaCollectionService(database.Context);
        Assert.Equal(205, (await service.GetAsync(series.Id))!.MaximumSeasonNumber);
        Assert.Equal(999, (await service.GetAsync(other.Id))!.MaximumSeasonNumber);
        var last = await database.Context.TvSeasons.SingleAsync(season => season.IndexNumber == 205);
        database.Context.Remove(last);
        await database.Context.SaveChangesAsync();
        Assert.Equal(204, (await service.GetAsync(series.Id))!.MaximumSeasonNumber);
        var empty = new TvSeries { Name = "Empty" };
        database.Context.Add(empty); await database.Context.SaveChangesAsync();
        Assert.Null((await service.GetAsync(empty.Id))!.MaximumSeasonNumber);
    }

    [Fact]
    public async Task Member_cursor_survives_anchor_deletion_and_rejects_another_collection()
    {
        await using var database = await TestDatabase.CreateAsync();
        var graph = await SeedCollectionsAsync(database.Context);
        database.Context.ChangeTracker.Clear();
        var service = new MediaCollectionService(database.Context);
        var all = await service.GetItemsAsync(new() { CollectionId = graph.Album.Id, Take = 100 });
        var first = await service.GetItemsAsync(new() { CollectionId = graph.Album.Id, Take = 1 });
        Assert.NotNull(first.NextCursor);
        var anchor = await database.Context.MediaItems.FindAsync(first.Items[0].Id);
        database.Context.Remove(anchor!); await database.Context.SaveChangesAsync(); database.Context.ChangeTracker.Clear();
        var rest = await service.GetItemsAsync(new() { CollectionId = graph.Album.Id, Cursor = first.NextCursor, Take = 100 });
        Assert.Equal(all.Items.Skip(1).Select(item => item.Id), rest.Items.Select(item => item.Id));
        Assert.Equal(all.TotalCount, rest.TotalCount);
        Assert.Null(rest.NextCursor);
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetItemsAsync(new()
            { CollectionId = graph.AudioBookSeries.Id, Cursor = first.NextCursor }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetItemsAsync(new()
            { CollectionId = graph.Album.Id, Cursor = "invalid" }));
    }

    [Fact]
    public async Task Member_cursors_preserve_each_collection_order_and_reject_another_scope()
    {
        await using var database = await TestDatabase.CreateAsync();
        var graph = await SeedCollectionsAsync(database.Context);
        database.Context.ChangeTracker.Clear();
        var service = new MediaCollectionService(database.Context);
        foreach (var id in new[] { graph.Album.Id, graph.AudioBookSeries.Id, graph.Radio.Id,
                     graph.MovieSeries.Id, graph.TvSeries.Id, graph.FirstSeason.Id })
        {
            var expected = await service.GetItemsAsync(new() { CollectionId = id, Take = 200 });
            var actual = new List<Guid>(); string? cursor = null;
            do
            {
                var page = await service.GetItemsAsync(new() { CollectionId = id, Cursor = cursor, Take = 1 });
                Assert.Equal(expected.TotalCount, page.TotalCount);
                Assert.Equal(actual.Count, page.Skip);
                actual.AddRange(page.Items.Select(item => item.Id));
                Assert.True(actual.Count <= expected.TotalCount);
                cursor = page.NextCursor;
                if (cursor is not null)
                    await Assert.ThrowsAsync<ArgumentException>(() => service.GetItemsAsync(new()
                        { CollectionId = id, Cursor = cursor, SearchText = "different" }));
            } while (cursor is not null);
            Assert.Equal(expected.Items.Select(item => item.Id), actual);
        }
        Assert.Empty(database.Context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Album_duration_aggregates_track_maxima_and_preserves_missing_versus_zero()
    {
        await using var database = await TestDatabase.CreateAsync();
        var albums = Enumerable.Range(0, 4).Select(i => new MusicAlbum { Name = $"Album {i}" }).ToArray();
        database.Context.AddRange(albums);
        AddTrack(albums[0], 20, 30);
        AddTrack(albums[0], 15);
        AddTrack(albums[0], null);
        AddTrack(albums[1], 0);
        AddTrack(albums[2], null);
        await database.Context.SaveChangesAsync(); database.Context.ChangeTracker.Clear();
        var service = new MediaCollectionService(database.Context);
        var page = await service.SearchAsync(new() { Kind = MediaItemKind.MusicAlbum });
        Assert.Equal(TimeSpan.FromSeconds(45), page.Items.Single(item => item.Id == albums[0].Id).TotalDuration);
        Assert.Equal(TimeSpan.Zero, page.Items.Single(item => item.Id == albums[1].Id).TotalDuration);
        Assert.Null(page.Items.Single(item => item.Id == albums[2].Id).TotalDuration);
        Assert.Null(page.Items.Single(item => item.Id == albums[3].Id).TotalDuration);
        Assert.Empty(database.Context.ChangeTracker.Entries());

        void AddTrack(MusicAlbum album, params double?[]? durations)
        {
            var track = new Music { Name = "Same track", Membership = MediaMembership.ForParent(album) };
            foreach (var duration in durations ?? [null])
            {
                var file = new MediaFile { Path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.flac"),
                    MediaStreams = [new AudioStreamInfo { Duration = duration }] };
                database.Context.Add(file);
                track.Versions.Add(MediaVersion.ForFile(file.Id, track.Versions.Count == 0));
            }
            database.Context.Add(track);
        }
    }

    [Fact]
    public async Task Collection_page_keeps_season_number_order_and_same_name_identity_after_materialization()
    {
        await using var database = await TestDatabase.CreateAsync();
        var series = new TvSeries { Name = "Same name" };
        var seasons = Enumerable.Range(0, 5).Select(index => new TvSeason
        {
            Name = "Same name", IndexNumber = index,
            Membership = MediaMembership.ForParent(series)
        }).ToArray();
        database.Context.AddRange(seasons.Reverse());
        await database.Context.SaveChangesAsync(); database.Context.ChangeTracker.Clear();
        var service = new MediaCollectionService(database.Context);
        var first = await service.SearchAsync(new()
        {
            Kind = MediaItemKind.TvSeason, ParentCollectionId = series.Id,
            SearchText = "Same", Take = 1,
            SortField = MediaLibrarySortField.Name, SortDirection = SortDirection.Descending
        });
        var page = await service.SearchAsync(new()
        {
            Kind = MediaItemKind.TvSeason, ParentCollectionId = series.Id,
            SearchText = "Same", Cursor = first.NextCursor, Take = 2,
            SortField = MediaLibrarySortField.Name, SortDirection = SortDirection.Descending
        });
        Assert.Equal(5, page.TotalCount);
        Assert.Equal(seasons.Skip(1).Take(2).Select(item => item.Id), page.Items.Select(item => item.Id));
        Assert.Empty(database.Context.ChangeTracker.Entries());
        var last = await service.SearchAsync(new()
        {
            Kind = MediaItemKind.TvSeason, ParentCollectionId = series.Id,
            SearchText = "Same", Cursor = page.NextCursor, Take = 2,
            SortField = MediaLibrarySortField.Name, SortDirection = SortDirection.Descending
        });
        Assert.Equal(seasons.Skip(3).Select(item => item.Id), last.Items.Select(item => item.Id));
        Assert.Null(last.NextCursor);
        Assert.Equal(5, last.TotalCount);
    }

    [Fact]
    public async Task Collection_tag_facets_and_filter_use_collection_tags()
    {
        await using var database = await TestDatabase.CreateAsync();
        var featured = new Tag { Name = "Featured" };
        var first = new TvSeries { Name = "First" };
        var second = new TvSeries { Name = "Second" };
        var third = new TvSeries { Name = "Third" };
        first.Tags.Add(new ItemTag { Tag = featured });
        second.Tags.Add(new ItemTag { Tag = featured });
        third.Tags.Add(new ItemTag { Tag = new Tag { Name = "Archive" } });
        database.Context.AddRange(first, second, third);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();

        var service = new MediaCollectionService(database.Context);
        var filtered = await service.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaItemKind.TvSeries,
            TagName = "Featured",
            Take = 20
        });
        var filteredWithEither = await service.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaItemKind.TvSeries,
            TagNames = ["Featured", "Archive"],
            Take = 20
        });
        var facets = await service.GetTagFacetsAsync(new MediaCollectionQuery
        {
            Kind = MediaItemKind.TvSeries
        });

        Assert.Equal(new[] { first.Id, second.Id }.Order(), filtered.Items.Select(item => item.Id).Order());
        Assert.Equal(
            new[] { first.Id, second.Id, third.Id }.Order(),
            filteredWithEither.Items.Select(item => item.Id).Order());
        Assert.Equal(
            [("Archive", 1), ("Featured", 2)],
            facets.Select(facet => (facet.Name, facet.Count)));
    }

    [Fact]
    public async Task Create_builds_writable_collection_types_and_tv_hierarchy()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new MediaCollectionService(database.Context);

        var album = await service.CreateAsync(
            MediaItemKind.MusicAlbum,
            "  Album  ",
            "  Album overview  ");
        var audioBookSeries = await service.CreateAsync(
            MediaItemKind.AudioBookSeries,
            "Audio books");
        var radio = await service.CreateAsync(MediaItemKind.Radio, "Radio");
        var movieSeries = await service.CreateAsync(MediaItemKind.MovieSeries, "Movies");
        var series = await service.CreateAsync(MediaItemKind.TvSeries, "Series");
        var season = await service.CreateAsync(
            MediaItemKind.TvSeason,
            "Season 2",
            expectedParentRevision: (await service.GetAsync(series.Id))!.Revision, parentCollectionId: series.Id,
            indexNumber: 2);

        Assert.Equal("Album", album.Name);
        Assert.Equal("Album overview", album.Overview);
        Assert.Equal(MediaItemKind.MusicAlbum, album.Kind);
        Assert.Equal(MediaItemKind.AudioBookSeries, audioBookSeries.Kind);
        Assert.Equal(MediaItemKind.Radio, radio.Kind);
        Assert.Equal(MediaItemKind.MovieSeries, movieSeries.Kind);

        var storedAlbum = await database.Context.MusicAlbums
            .AsNoTracking()
            .SingleAsync(item => item.Id == album.Id);
        var storedAudioBookSeries = await database.Context.AudioBookSeries
            .AsNoTracking()
            .SingleAsync(item => item.Id == audioBookSeries.Id);
        var storedRadio = await database.Context.Radios
            .AsNoTracking()
            .SingleAsync(item => item.Id == radio.Id);
        var storedMovieSeries = await database.Context.MovieSeries
            .AsNoTracking()
            .SingleAsync(item => item.Id == movieSeries.Id);
        var storedSeries = await database.Context.TvSeries
            .AsNoTracking()
            .SingleAsync(item => item.Id == series.Id);
        var storedSeason = await database.Context.TvSeasons
            .AsNoTracking()
            .SingleAsync(item => item.Id == season.Id);
        Assert.Equal(series.Id, (storedSeason.Membership == null ? (Guid?)null : storedSeason.Membership.ParentId));
        Assert.Equal(series.Id, (storedSeason.Membership == null ? (Guid?)null : storedSeason.Membership.ParentId));
        Assert.Equal(series.Id, (storedSeason.Ancestry == null ? (Guid?)null : storedSeason.Ancestry.RootId));
        Assert.Equal(2, storedSeason.IndexNumber);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await service.CreateAsync(
            MediaItemKind.AudioBook,
            "Unsupported"));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await service.CreateAsync(
            MediaItemKind.TvSeason,
            "Missing parent",
            parentCollectionId: Guid.NewGuid()));
    }

    [Fact]
    public async Task Season_summaries_include_played_unplayed_and_favorite_state()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new MediaCollectionService(database.Context);
        var firstEpisode = new TvEpisode { Name = "Episode one" };
        var secondEpisode = new TvEpisode { Name = "Episode two" };
        database.Context.TvEpisodes.AddRange(firstEpisode, secondEpisode);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();

        var series = await service.CreateAsync(MediaItemKind.TvSeries, "Series");
        var season = await service.CreateAsync(
            MediaItemKind.TvSeason,
            "Season 1",
            expectedParentRevision: (await service.GetAsync(series.Id))!.Revision, parentCollectionId: series.Id,
            indexNumber: 1);
        Assert.Equal(2, await ApplyMembersAsync(
            service,
            MediaItemKind.TvSeries,
            MediaItemKind.TvEpisode,
            [firstEpisode.Id, secondEpisode.Id],
            series.Id,
            season.Id));
        database.Context.UserMediaStates.AddRange(
            new UserMediaState { ItemId = firstEpisode.Id, PlayCount = 1 },
            new UserMediaState { ItemId = season.Id, IsFavorite = true });
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();

        var page = await service.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaItemKind.TvSeason,
            ParentCollectionId = series.Id,
            Take = 20
        });

        var summary = Assert.Single(page.Items);
        Assert.Equal(season.Id, summary.Id);
        Assert.Equal(2, summary.ItemCount);
        Assert.Equal(1, summary.PlayedItemCount);
        Assert.Equal(1, summary.UnplayedItemCount);
        Assert.True(summary.IsFavorite);
    }

    [Fact]
    public async Task Delete_rejects_nonempty_music_album_and_allows_empty_album()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new MediaCollectionService(database.Context);
        var track = new Music { Name = "Track" };
        database.Context.MusicTracks.Add(track);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();

        var album = await service.CreateAsync(MediaItemKind.MusicAlbum, "Album");
        Assert.Equal(1, await ApplyMembersAsync(
            service, MediaItemKind.MusicAlbum, MediaItemKind.Music, [track.Id], album.Id));

        await Assert.ThrowsAsync<InvalidOperationException>(() => DeletionTestActions.DeleteAsync(database.Context, album.Id));
        Assert.Equal(album.Id, ((await database.Context.MusicTracks.AsNoTracking().SingleAsync()).Membership == null ? (Guid?)null : (await database.Context.MusicTracks.AsNoTracking().SingleAsync()).Membership.ParentId));
        var destination = await service.CreateAsync(MediaItemKind.MusicAlbum, "Destination");
        await ApplyMembersAsync(service, MediaItemKind.MusicAlbum, MediaItemKind.Music, [track.Id], destination.Id);
        Assert.True(await DeletionTestActions.DeleteAsync(database.Context, album.Id));
        Assert.False(await DeletionTestActions.DeleteAsync(database.Context, album.Id));
    }

    [Fact]
    public async Task Delete_tv_structure_preserves_episodes_and_applies_the_expected_hierarchy()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new MediaCollectionService(database.Context);
        var episode = new TvEpisode { Name = "Episode" };
        database.Context.TvEpisodes.Add(episode);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();

        var series = await service.CreateAsync(MediaItemKind.TvSeries, "Series");
        var season = await service.CreateAsync(
            MediaItemKind.TvSeason,
            "Season 1",
            expectedParentRevision: (await service.GetAsync(series.Id))!.Revision, parentCollectionId: series.Id,
            indexNumber: 1);
        Assert.Equal(1, await ApplyMembersAsync(
            service, MediaItemKind.TvSeries, MediaItemKind.TvEpisode,
            [episode.Id], series.Id, season.Id));

        Assert.True(await DeletionTestActions.DeleteAsync(database.Context, season.Id));
        var afterSeasonDelete = await LoadEpisodeAsync(database.Context, episode.Id);
        AssertTvHierarchy(
            afterSeasonDelete,
            series.Id,
            seasonId: null,
            parentId: series.Id,
            topParentId: series.Id);
        Assert.Null(afterSeasonDelete.ParentIndexNumber);

        var replacementSeason = await service.CreateAsync(
            MediaItemKind.TvSeason,
            "Season 2",
            expectedParentRevision: (await service.GetAsync(series.Id))!.Revision, parentCollectionId: series.Id,
            indexNumber: 2);
        Assert.Equal(1, await ApplyMembersAsync(
            service, MediaItemKind.TvSeries, MediaItemKind.TvEpisode,
            [episode.Id], series.Id, replacementSeason.Id));

        Assert.True(await DeletionTestActions.DeleteAsync(database.Context, series.Id));
        Assert.False(await database.Context.TvSeries
            .AsNoTracking()
            .AnyAsync(item => item.Id == series.Id));
        Assert.False(await database.Context.TvSeasons
            .AsNoTracking()
            .AnyAsync(item => item.Id == replacementSeason.Id));
        var afterSeriesDelete = await LoadEpisodeAsync(database.Context, episode.Id);
        AssertTvHierarchy(
            afterSeriesDelete,
            seriesId: null,
            seasonId: null,
            parentId: null,
            topParentId: null);
        Assert.Null(afterSeriesDelete.ParentIndexNumber);
    }

    [Fact]
    public async Task Composite_assignment_creates_collection_and_tv_season_atomically()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new MediaCollectionService(database.Context);
        var track = new Music { Name = "Track" };
        var episode = new TvEpisode { Name = "Episode" };
        database.Context.AddRange(track, episode);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();

        var albumResult = await ApplyCurrentAsync(service, 
            new MediaCollectionAssignment
            {
                CollectionKind = MediaItemKind.MusicAlbum,
                ItemIds = [track.Id],
                NewCollectionName = "New album"
            });
        Assert.Equal(1, albumResult.AffectedCount);
        Assert.NotNull(albumResult.CollectionId);
        var assignedTrack = await database.Context.MusicTracks
            .AsNoTracking()
            .SingleAsync(item => item.Id == track.Id);
        Assert.Equal(albumResult.CollectionId, (assignedTrack.Membership == null ? (Guid?)null : assignedTrack.Membership.ParentId));
        Assert.Equal("New album", assignedTrack.AlbumTitle);

        var tvResult = await ApplyCurrentAsync(service, 
            new MediaCollectionAssignment
            {
                CollectionKind = MediaItemKind.TvSeries,
                ItemIds = [episode.Id],
                NewCollectionName = "New series",
                NewSeasonName = "Season 3",
                NewSeasonIndexNumber = 3
            });
        Assert.Equal(1, tvResult.AffectedCount);
        Assert.NotNull(tvResult.CollectionId);
        Assert.NotNull(tvResult.SeasonId);
        var assignedEpisode = await LoadEpisodeAsync(database.Context, episode.Id);
        AssertTvHierarchy(
            assignedEpisode,
            tvResult.CollectionId,
            tvResult.SeasonId,
            tvResult.SeasonId,
            tvResult.CollectionId);
        Assert.Equal(3, assignedEpisode.ParentIndexNumber);
    }

    [Fact]
    public async Task Composite_assignment_rolls_back_new_collections_when_any_item_is_invalid()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new MediaCollectionService(database.Context);
        var episode = new TvEpisode { Name = "Episode" };
        database.Context.TvEpisodes.Add(episode);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ApplyCurrentAsync(service, new MediaCollectionAssignment
            {
                CollectionKind = MediaItemKind.TvSeries,
                ItemIds = [episode.Id, Guid.NewGuid()],
                NewCollectionName = "Rolled back series",
                NewSeasonName = "Rolled back season",
                NewSeasonIndexNumber = 1
            }));

        Assert.False(await database.Context.TvSeries
            .AsNoTracking()
            .AnyAsync(item => item.Name == "Rolled back series"));
        Assert.False(await database.Context.TvSeasons
            .AsNoTracking()
            .AnyAsync(item => item.Name == "Rolled back season"));
        var unchangedEpisode = await LoadEpisodeAsync(database.Context, episode.Id);
        AssertTvHierarchy(unchangedEpisode, null, null, null, null);
        Assert.Null(unchangedEpisode.ParentIndexNumber);
    }

    [Fact]
    public async Task Music_assignment_synchronizes_hierarchy_and_rejects_unassignment()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new MediaCollectionService(database.Context);
        var album = await service.CreateAsync(MediaItemKind.MusicAlbum, "Album");
        var first = new Music { Name = "First" };
        var second = new Music { Name = "Second" };
        database.Context.AddRange(first, second);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();

        Assert.Equal(2, await ApplyMembersAsync(
            service, MediaItemKind.MusicAlbum, MediaItemKind.Music,
            [first.Id, second.Id], album.Id));

        var assigned = await database.Context.MusicTracks
            .AsNoTracking()
            .Where(item => item.Id == first.Id || item.Id == second.Id)
            .ToListAsync();
        Assert.All(assigned, track =>
        {
            Assert.Equal(album.Id, (track.Membership == null ? (Guid?)null : track.Membership.ParentId));
            Assert.Equal("Album", track.AlbumTitle);
            Assert.Equal(album.Id, (track.Membership == null ? (Guid?)null : track.Membership.ParentId));
            Assert.Equal(album.Id, (track.Ancestry == null ? (Guid?)null : track.Ancestry.RootId));
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyMembersAsync(
            service, MediaItemKind.MusicAlbum, MediaItemKind.Music, [first.Id], null));
        Assert.Equal(album.Id, ((await database.Context.MusicTracks.AsNoTracking().SingleAsync(item => item.Id == first.Id)).Membership == null ? (Guid?)null : (await database.Context.MusicTracks.AsNoTracking().SingleAsync(item => item.Id == first.Id)).Membership.ParentId));
    }

    [Fact]
    public async Task Movie_audio_book_and_radio_assignments_preserve_items_and_state_and_can_unassign()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new MediaCollectionService(database.Context);
        var audioBookSeries = await service.CreateAsync(
            MediaItemKind.AudioBookSeries,
            "Audio books");
        var radio = await service.CreateAsync(MediaItemKind.Radio, "Radio");
        var movieSeries = await service.CreateAsync(MediaItemKind.MovieSeries, "Movies");
        var audioBook = new AudioBook { Name = "Book" };
        var radioEpisode = new RadioEpisode { Name = "Episode" };
        var movie = new Movie { Name = "Movie" };
        database.Context.AddRange(audioBook, radioEpisode, movie);
        database.Context.UserMediaStates.Add(new UserMediaState
        {
            Item = movie,
            IsFavorite = true,
            PlayCount = 7
        });
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();

        Assert.Equal(1, await ApplyMembersAsync(
            service, MediaItemKind.AudioBookSeries, MediaItemKind.AudioBook,
            [audioBook.Id], audioBookSeries.Id));
        Assert.Equal(1, await ApplyMembersAsync(
            service, MediaItemKind.Radio, MediaItemKind.RadioEpisode,
            [radioEpisode.Id], radio.Id));
        Assert.Equal(1, await ApplyMembersAsync(
            service, MediaItemKind.MovieSeries, MediaItemKind.Movie,
            [movie.Id], movieSeries.Id));

        var storedAudioBook = await database.Context.AudioBooks
            .AsNoTracking()
            .SingleAsync(item => item.Id == audioBook.Id);
        AssertCollectionHierarchy(
            (storedAudioBook.Membership == null ? (Guid?)null : storedAudioBook.Membership.ParentId),
            (storedAudioBook.Membership == null ? (Guid?)null : storedAudioBook.Membership.ParentId),
            (storedAudioBook.Ancestry == null ? (Guid?)null : storedAudioBook.Ancestry.RootId),
            audioBookSeries.Id);
        var storedRadioEpisode = await database.Context.RadioEpisodes
            .AsNoTracking()
            .SingleAsync(item => item.Id == radioEpisode.Id);
        AssertCollectionHierarchy(
            (storedRadioEpisode.Membership == null ? (Guid?)null : storedRadioEpisode.Membership.ParentId),
            (storedRadioEpisode.Membership == null ? (Guid?)null : storedRadioEpisode.Membership.ParentId),
            (storedRadioEpisode.Ancestry == null ? (Guid?)null : storedRadioEpisode.Ancestry.RootId),
            radio.Id);
        var storedMovie = await database.Context.Movies
            .AsNoTracking()
            .SingleAsync(item => item.Id == movie.Id);
        AssertCollectionHierarchy(
            (storedMovie.Membership == null ? (Guid?)null : storedMovie.Membership.ParentId),
            (storedMovie.Membership == null ? (Guid?)null : storedMovie.Membership.ParentId),
            (storedMovie.Ancestry == null ? (Guid?)null : storedMovie.Ancestry.RootId),
            movieSeries.Id);
        var state = await database.Context.UserMediaStates
            .AsNoTracking()
            .SingleAsync(item => item.ItemId == movie.Id);
        Assert.True(state.IsFavorite);
        Assert.Equal(7, state.PlayCount);

        Assert.Equal(1, await ApplyMembersAsync(
            service, MediaItemKind.AudioBookSeries, MediaItemKind.AudioBook, [audioBook.Id], null));
        Assert.Equal(1, await ApplyMembersAsync(
            service, MediaItemKind.Radio, MediaItemKind.RadioEpisode, [radioEpisode.Id], null));
        Assert.Equal(1, await ApplyMembersAsync(
            service, MediaItemKind.MovieSeries, MediaItemKind.Movie, [movie.Id], null));

        storedAudioBook = await database.Context.AudioBooks
            .AsNoTracking()
            .SingleAsync(item => item.Id == audioBook.Id);
        AssertCollectionHierarchy(
            (storedAudioBook.Membership == null ? (Guid?)null : storedAudioBook.Membership.ParentId),
            (storedAudioBook.Membership == null ? (Guid?)null : storedAudioBook.Membership.ParentId),
            (storedAudioBook.Ancestry == null ? (Guid?)null : storedAudioBook.Ancestry.RootId),
            null);
        storedRadioEpisode = await database.Context.RadioEpisodes
            .AsNoTracking()
            .SingleAsync(item => item.Id == radioEpisode.Id);
        AssertCollectionHierarchy(
            (storedRadioEpisode.Membership == null ? (Guid?)null : storedRadioEpisode.Membership.ParentId),
            (storedRadioEpisode.Membership == null ? (Guid?)null : storedRadioEpisode.Membership.ParentId),
            (storedRadioEpisode.Ancestry == null ? (Guid?)null : storedRadioEpisode.Ancestry.RootId),
            null);
        storedMovie = await database.Context.Movies
            .AsNoTracking()
            .SingleAsync(item => item.Id == movie.Id);
        AssertCollectionHierarchy(
            (storedMovie.Membership == null ? (Guid?)null : storedMovie.Membership.ParentId),
            (storedMovie.Membership == null ? (Guid?)null : storedMovie.Membership.ParentId),
            (storedMovie.Ancestry == null ? (Guid?)null : storedMovie.Ancestry.RootId),
            null);
        Assert.True(await database.Context.UserMediaStates
            .AsNoTracking()
            .AnyAsync(item => item.ItemId == movie.Id && item.PlayCount == 7));
    }

    [Fact]
    public async Task Tv_assignments_keep_series_season_parent_and_top_parent_in_sync()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new MediaCollectionService(database.Context);
        var firstSeries = await service.CreateAsync(MediaItemKind.TvSeries, "First series");
        var secondSeries = await service.CreateAsync(MediaItemKind.TvSeries, "Second series");
        var season = await service.CreateAsync(
            MediaItemKind.TvSeason,
            "Season",
            expectedParentRevision: (await service.GetAsync(firstSeries.Id))!.Revision, parentCollectionId: firstSeries.Id,
            indexNumber: 1);
        var episode = new TvEpisode { Name = "Episode" };
        database.Context.TvEpisodes.Add(episode);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();

        Assert.Equal(1, await ApplyMembersAsync(
            service, MediaItemKind.TvSeries, MediaItemKind.TvEpisode,
            [episode.Id], firstSeries.Id, season.Id));
        var assigned = await LoadEpisodeAsync(database.Context, episode.Id);
        AssertTvHierarchy(assigned, firstSeries.Id, season.Id, season.Id, firstSeries.Id);
        Assert.Equal(1, assigned.ParentIndexNumber);

        Assert.Equal(1, await ApplyMembersAsync(
            service, MediaItemKind.TvSeries, MediaItemKind.TvSeason,
            [season.Id], secondSeries.Id));
        var movedSeason = await database.Context.TvSeasons
            .AsNoTracking()
            .SingleAsync(item => item.Id == season.Id);
        Assert.Equal(secondSeries.Id, (movedSeason.Membership == null ? (Guid?)null : movedSeason.Membership.ParentId));
        Assert.Equal(secondSeries.Id, (movedSeason.Membership == null ? (Guid?)null : movedSeason.Membership.ParentId));
        Assert.Equal(secondSeries.Id, (movedSeason.Ancestry == null ? (Guid?)null : movedSeason.Ancestry.RootId));
        var movedEpisode = await LoadEpisodeAsync(database.Context, episode.Id);
        AssertTvHierarchy(movedEpisode, secondSeries.Id, season.Id, season.Id, secondSeries.Id);
        Assert.Equal(1, movedEpisode.ParentIndexNumber);

        Assert.Equal(1, await ApplyMembersAsync(
            service, MediaItemKind.TvSeries, MediaItemKind.TvEpisode,
            [episode.Id], secondSeries.Id));
        var seriesOnly = await LoadEpisodeAsync(database.Context, episode.Id);
        AssertTvHierarchy(seriesOnly, secondSeries.Id, null, secondSeries.Id, secondSeries.Id);
        Assert.Null(seriesOnly.ParentIndexNumber);

        Assert.Equal(1, await ApplyMembersAsync(
            service, MediaItemKind.TvSeries, MediaItemKind.TvEpisode, [episode.Id], null));
        var unassigned = await LoadEpisodeAsync(database.Context, episode.Id);
        AssertTvHierarchy(unassigned, null, null, null, null);
        Assert.Null(unassigned.ParentIndexNumber);
    }

    [Fact]
    public async Task Invalid_assignment_batches_roll_back_every_target()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new MediaCollectionService(database.Context);
        var album = await service.CreateAsync(MediaItemKind.MusicAlbum, "Album");
        var movieSeries = await service.CreateAsync(MediaItemKind.MovieSeries, "Movies");
        var series = await service.CreateAsync(MediaItemKind.TvSeries, "Series");
        var otherSeries = await service.CreateAsync(MediaItemKind.TvSeries, "Other series");
        var season = await service.CreateAsync(
            MediaItemKind.TvSeason,
            "Season",
            expectedParentRevision: (await service.GetAsync(series.Id))!.Revision, parentCollectionId: series.Id);
        var music = new Music { Name = "Music" };
        var movie = new Movie { Name = "Movie" };
        var wrongType = new VideoItem { Name = "Video" };
        var episode = new TvEpisode
        {
            Name = "Episode",
            Membership =Koukei.Data.Entities.MediaMembership.Create(season.Id)        };
        database.Context.AddRange(music, movie, wrongType, episode);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ApplyMembersAsync(
                service, MediaItemKind.MusicAlbum, MediaItemKind.Music,
                [music.Id, wrongType.Id], album.Id));
        var unchangedMusic = await database.Context.MusicTracks
            .AsNoTracking()
            .SingleAsync(item => item.Id == music.Id);
        Assert.Null((unchangedMusic.Membership == null ? (Guid?)null : unchangedMusic.Membership.ParentId));
        Assert.Null((unchangedMusic.Membership == null ? (Guid?)null : unchangedMusic.Membership.ParentId));
        Assert.Null((unchangedMusic.Ancestry == null ? (Guid?)null : unchangedMusic.Ancestry.RootId));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ApplyMembersAsync(
                service, MediaItemKind.MovieSeries, MediaItemKind.Movie,
                [movie.Id, music.Id], movieSeries.Id));
        var unchangedMovie = await database.Context.Movies
            .AsNoTracking()
            .SingleAsync(item => item.Id == movie.Id);
        Assert.Null((unchangedMovie.Membership == null ? (Guid?)null : unchangedMovie.Membership.ParentId));
        Assert.Null((unchangedMovie.Membership == null ? (Guid?)null : unchangedMovie.Membership.ParentId));
        Assert.Null((unchangedMovie.Ancestry == null ? (Guid?)null : unchangedMovie.Ancestry.RootId));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ApplyMembersAsync(
                service, MediaItemKind.TvSeries, MediaItemKind.TvEpisode,
                [episode.Id], otherSeries.Id, season.Id));
        var unchangedEpisode = await LoadEpisodeAsync(database.Context, episode.Id);
        AssertTvHierarchy(unchangedEpisode, series.Id, season.Id, season.Id, series.Id);
    }

    [Fact]
    public async Task Search_and_detail_use_persisted_direct_collection_relationships()
    {
        await using var database = await TestDatabase.CreateAsync();
        var graph = await SeedCollectionsAsync(database.Context);
        var service = new MediaCollectionService(database.Context);

        var expected = new Dictionary<MediaItemKind, (Guid Id, int Items, int Children)>
        {
            [MediaItemKind.MusicAlbum] = (graph.Album.Id, 3, 0),
            [MediaItemKind.AudioBookSeries] = (graph.AudioBookSeries.Id, 1, 0),
            [MediaItemKind.Radio] = (graph.Radio.Id, 1, 0),
            [MediaItemKind.MovieSeries] = (graph.MovieSeries.Id, 1, 0),
            [MediaItemKind.TvSeries] = (graph.TvSeries.Id, 3, 2)
        };
        foreach (var (kind, value) in expected)
        {
            var page = await service.SearchAsync(new MediaCollectionQuery
            {
                Kind = kind,
                Take = 10
            });
            var collection = Assert.Single(page.Items);
            Assert.Equal(value.Id, collection.Id);
            Assert.Equal(value.Items, collection.ItemCount);
            Assert.Equal(value.Children, collection.ChildCollectionCount);
        }

        var seasons = await service.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaItemKind.TvSeason,
            ParentCollectionId = graph.TvSeries.Id,
            Take = 10
        });
        Assert.Equal(2, seasons.TotalCount);
        Assert.All(seasons.Items, season => Assert.Equal(graph.TvSeries.Id, season.ParentCollectionId));
        Assert.Equal([2, 1], seasons.Items.Select(season => season.ItemCount).OrderDescending());

        var unrelatedSeasons = await service.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaItemKind.TvSeason,
            ParentCollectionId = Guid.NewGuid(),
            Take = 10
        });
        Assert.Equal(0, unrelatedSeasons.TotalCount);

        var detail = Assert.IsType<MediaCollectionDetail>(await service.GetAsync(graph.Album.Id));
        Assert.Equal(MediaItemKind.MusicAlbum, detail.Kind);
        Assert.Equal(3, detail.ItemCount);
        Assert.Equal([Path.GetFullPath("album-cover.jpg")], detail.ThumbnailPaths);
        Assert.Equal(["Rock"], detail.GenreNames);
        Assert.Equal(["Favorite"], detail.TagNames);
    }

    [Fact]
    public async Task Member_pages_follow_direct_parent_identity_and_semantic_order()
    {
        await using var database = await TestDatabase.CreateAsync();
        var graph = await SeedCollectionsAsync(database.Context);
        var service = new MediaCollectionService(database.Context);

        var firstTrackPage = await service.GetItemsAsync(new MediaCollectionItemsQuery
        {
            CollectionId = graph.Album.Id,
            Take = 1
        });
        Assert.Equal(3, firstTrackPage.TotalCount);
        Assert.Equal("Track One", Assert.Single(firstTrackPage.Items).Name);

        var secondTrackPage = await service.GetItemsAsync(new MediaCollectionItemsQuery
        {
            CollectionId = graph.Album.Id,
            Cursor = firstTrackPage.NextCursor,
            Take = 1
        });
        Assert.Equal("Track Two", Assert.Single(secondTrackPage.Items).Name);
        var thirdTrackPage = await service.GetItemsAsync(new MediaCollectionItemsQuery
        {
            CollectionId = graph.Album.Id,
            Cursor = secondTrackPage.NextCursor,
            Take = 1
        });
        Assert.Equal("Directly linked track", Assert.Single(thirdTrackPage.Items).Name);

        var seriesEpisodes = await service.GetItemsAsync(new MediaCollectionItemsQuery
        {
            CollectionId = graph.TvSeries.Id,
            Take = 10
        });
        Assert.Equal(3, seriesEpisodes.TotalCount);
        Assert.Equal(
            ["S1E1", "S1E2", "S2E1"],
            seriesEpisodes.Items.Select(item => item.Name));

        var firstSeasonEpisodes = await service.GetItemsAsync(new MediaCollectionItemsQuery
        {
            CollectionId = graph.FirstSeason.Id,
            Take = 10
        });
        Assert.Equal(2, firstSeasonEpisodes.TotalCount);
        Assert.Equal(["S1E1", "S1E2"], firstSeasonEpisodes.Items.Select(item => item.Name));

        var searched = await service.GetItemsAsync(new MediaCollectionItemsQuery
        {
            CollectionId = graph.TvSeries.Id,
            SearchText = "S2",
            Take = 10
        });
        Assert.Equal("S2E1", Assert.Single(searched.Items).Name);
    }

    [Fact]
    public async Task Invalid_collection_queries_are_rejected()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new MediaCollectionService(database.Context);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.SearchAsync(
            new MediaCollectionQuery { Kind = MediaItemKind.Music }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync(
            new MediaCollectionQuery
            {
                Kind = MediaItemKind.MusicAlbum,
                ParentCollectionId = Guid.NewGuid()
            }));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.GetItemsAsync(
            new MediaCollectionItemsQuery
            {
                CollectionId = Guid.NewGuid()
            }));
    }

    [Fact]
    public async Task Collection_search_uses_inclusion_while_explicit_assignment_preserves_independent_library_membership()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var firstLibrary = new MediaLibrary
        {
            Name = "First library",
            ItemKind = MediaItemKind.Music
        };
        var secondLibrary = new MediaLibrary
        {
            Name = "Second library",
            ItemKind = MediaItemKind.Music
        };
        var firstRoot = CreateRoot(firstLibrary, "C:\\media\\first");
        var secondFirstRoot = CreateRoot(firstLibrary, "C:\\media\\first-extra");
        var secondRoot = CreateRoot(secondLibrary, "C:\\media\\second");
        var firstAlbum = new MusicAlbum { Name = "First album" };
        var secondAlbum = new MusicAlbum { Name = "Second album" };
        firstAlbum.LibraryMemberships.Add(new() { Library = firstLibrary, LibraryId = firstLibrary.Id });
        secondAlbum.LibraryMemberships.Add(new() { Library = secondLibrary, LibraryId = secondLibrary.Id });
        var unmanagedAlbum = new MusicAlbum { Name = "Unmanaged album" };
        var firstTrack = new Music
        {
            Name = "First track"        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(firstAlbum)}.WithLibraryRoot(firstRoot);
        var secondTrack = new Music
        {
            Name = "Second track"        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(secondAlbum)}.WithLibraryRoot(secondRoot);
        var unmanagedTrack = new Music
        {
            Name = "Unmanaged track"        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(unmanagedAlbum)};
        var sameLibraryTrack = new Music
        {
            Name = "Same-library track"
        }.WithLibraryRoot(secondFirstRoot);
        firstTrack.LibraryMemberships.Clear();
        secondTrack.LibraryMemberships.Clear();
        sameLibraryTrack.LibraryMemberships.Clear();
        firstTrack.LibraryMemberships.Add(new() { LibraryId = firstLibrary.Id });
        secondTrack.LibraryMemberships.Add(new() { LibraryId = secondLibrary.Id });
        sameLibraryTrack.LibraryMemberships.Add(new() { LibraryId = firstLibrary.Id });
        context.AddRange(
            firstLibrary,
            secondLibrary,
            firstRoot,
            secondFirstRoot,
            secondRoot,
            firstAlbum,
            secondAlbum,
            unmanagedAlbum,
            firstTrack,
            secondTrack,
            unmanagedTrack,
            sameLibraryTrack);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var service = new MediaCollectionService(context);
        var firstLibraryAlbums = await service.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaItemKind.MusicAlbum,
            LibraryId = firstLibrary.Id,
            Take = 20
        });
        Assert.Equal(firstAlbum.Id, Assert.Single(firstLibraryAlbums.Items).Id);

        var secondLibraryAlbums = await service.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaItemKind.MusicAlbum,
            LibraryId = secondLibrary.Id,
            Take = 20
        });
        Assert.Equal(secondAlbum.Id, Assert.Single(secondLibraryAlbums.Items).Id);

        var unmanagedAlbums = await service.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaItemKind.MusicAlbum,
            OnlyUnmanaged = true,
            Take = 20
        });
        Assert.Equal(unmanagedAlbum.Id, Assert.Single(unmanagedAlbums.Items).Id);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync(
            new MediaCollectionQuery
            {
                Kind = MediaItemKind.MusicAlbum,
                LibraryId = firstLibrary.Id,
                OnlyUnmanaged = true
            }));

        var explicitMove = await ApplyCurrentAsync(service, new MediaCollectionAssignment
            {
                CollectionKind = MediaItemKind.MusicAlbum,
                ItemIds = [secondTrack.Id],
                ExistingCollectionId = firstAlbum.Id
            });
        Assert.Equal(1, explicitMove.AffectedCount);
        Assert.Equal(secondLibrary.Id, await context.LibraryMemberships.Where(link => link.ItemId == secondTrack.Id)
            .Select(link => link.LibraryId).SingleAsync());
        Assert.Equal(
            firstAlbum.Id,
            ((await context.MusicTracks.AsNoTracking()
                .SingleAsync(item => item.Id == secondTrack.Id)).Membership == null ? (Guid?)null : (await context.MusicTracks.AsNoTracking()
                .SingleAsync(item => item.Id == secondTrack.Id)).Membership.ParentId));

        Assert.Equal(
            1,
            await ApplyMembersAsync(
                service, MediaItemKind.MusicAlbum, MediaItemKind.Music,
                [sameLibraryTrack.Id], firstAlbum.Id));
        Assert.Equal(
            firstAlbum.Id,
            ((await context.MusicTracks.AsNoTracking()
                .SingleAsync(item => item.Id == sameLibraryTrack.Id)).Membership == null ? (Guid?)null : (await context.MusicTracks.AsNoTracking()
                .SingleAsync(item => item.Id == sameLibraryTrack.Id)).Membership.ParentId));

        var crossScopeFirst = new Music
        {
            Name = "Cross-scope first",
            LibraryMemberships = [new() { LibraryId = firstLibrary.Id }]
        };
        var crossScopeSecond = new Music
        {
            Name = "Cross-scope second",
            LibraryMemberships = [new() { LibraryId = secondLibrary.Id }]
        };
        context.AddRange(crossScopeFirst, crossScopeSecond);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var created = await ApplyCurrentAsync(service, new MediaCollectionAssignment
            {
                CollectionKind = MediaItemKind.MusicAlbum,
                ItemIds = [crossScopeFirst.Id, crossScopeSecond.Id],
                NewCollectionName = "Explicit new collection"
            });
        Assert.Equal(2, created.AffectedCount);
        var newAlbumId = await context.MusicAlbums.Where(item => item.Name == "Explicit new collection").Select(item => item.Id).SingleAsync();
        Assert.False(await context.LibraryMemberships.AnyAsync(link => link.ItemId == newAlbumId));
        Assert.Equal(firstLibrary.Id, await context.LibraryMemberships.Where(link => link.ItemId == crossScopeFirst.Id).Select(link => link.LibraryId).SingleAsync());
        Assert.Equal(secondLibrary.Id, await context.LibraryMemberships.Where(link => link.ItemId == crossScopeSecond.Id).Select(link => link.LibraryId).SingleAsync());
    }

    [Fact]
    public async Task Logical_library_filter_is_applied_to_every_structure_kind_before_paging()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var library = new MediaLibrary
        {
            Name = "Library",
            ItemKind = MediaItemKind.Music
        };
        var root = CreateRoot(library, "C:\\media\\all-structures");
        var album = new MusicAlbum { Name = "Album" };
        var audioBookSeries = new AudioBookSeries { Name = "Books" };
        var radio = new Radio { Name = "Radio" };
        var movieSeries = new MovieSeries { Name = "Movies" };
        var tvSeries = new TvSeries { Name = "TV" };
        var tvSeason = new TvSeason
        {
            Name = "Season 1",
            IndexNumber = 1
,Membership = Koukei.Data.Entities.MediaMembership.ForParent(tvSeries)        };
        context.AddRange(
            library,
            root,
            album,
            audioBookSeries,
            radio,
            movieSeries,
            tvSeries,
            tvSeason,
            new Music { Name = "Track",Membership = Koukei.Data.Entities.MediaMembership.ForParent(album)}.WithLibraryRoot(root),
            new AudioBook
            {
                Name = "Book"            ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(audioBookSeries)}.WithLibraryRoot(root),
            new RadioEpisode
            {
                Name = "Radio episode"            ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(radio)}.WithLibraryRoot(root),
            new Movie
            {
                Name = "Movie"            ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(movieSeries)}.WithLibraryRoot(root),
            new TvEpisode
            {
                Name = "TV episode"            ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(tvSeason)}.WithLibraryRoot(root));
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        // Library inclusion is explicit; a child file does not assign its ancestors to a library.
        context.LibraryMemberships.AddRange(new MediaItem[] { album, audioBookSeries, radio, movieSeries, tvSeries, tvSeason }
            .Select(collection => new LibraryMembership { ItemId = collection.Id, LibraryId = library.Id }));
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var service = new MediaCollectionService(context);
        var expected = new Dictionary<MediaItemKind, Guid>
        {
            [MediaItemKind.MusicAlbum] = album.Id,
            [MediaItemKind.AudioBookSeries] = audioBookSeries.Id,
            [MediaItemKind.Radio] = radio.Id,
            [MediaItemKind.MovieSeries] = movieSeries.Id,
            [MediaItemKind.TvSeries] = tvSeries.Id,
            [MediaItemKind.TvSeason] = tvSeason.Id
        };
        foreach (var (kind, id) in expected)
        {
            var page = await service.SearchAsync(new MediaCollectionQuery
            {
                Kind = kind,
                LibraryId = library.Id,
                Take = 1
            });
            Assert.Equal(1, page.TotalCount);
            Assert.Equal(id, Assert.Single(page.Items).Id);

            var unmanaged = await service.SearchAsync(new MediaCollectionQuery
            {
                Kind = kind,
                OnlyUnmanaged = true,
                Take = 1
            });
            Assert.Equal(0, unmanaged.TotalCount);
        }
    }

    [Fact]
    public async Task Remove_items_uses_the_specific_structure_and_preserves_tv_series_for_season_removal()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new MediaCollectionService(database.Context);
        var album = await service.CreateAsync(MediaItemKind.MusicAlbum, "Album");
        var series = await service.CreateAsync(MediaItemKind.TvSeries, "Series");
        var season = await service.CreateAsync(
            MediaItemKind.TvSeason,
            "Season 1",
            expectedParentRevision: (await service.GetAsync(series.Id))!.Revision, parentCollectionId: series.Id,
            indexNumber: 1);
        var track = new Music { Name = "Track" };
        var notInAlbum = new Music { Name = "Other track" };
        var episode = new TvEpisode { Name = "Episode" };
        database.Context.AddRange(track, notInAlbum, episode);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        await ApplyMembersAsync(
            service, MediaItemKind.MusicAlbum, MediaItemKind.Music, [track.Id], album.Id);
        await ApplyMembersAsync(
            service, MediaItemKind.TvSeries, MediaItemKind.TvEpisode,
            [episode.Id], series.Id, season.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DeletionTestActions.RemoveAsync(database.Context, album.Id, [track.Id, notInAlbum.Id]));
        Assert.Equal(
            album.Id,
            ((await database.Context.MusicTracks.AsNoTracking()
                .SingleAsync(item => item.Id == track.Id)).Membership == null ? (Guid?)null : (await database.Context.MusicTracks.AsNoTracking()
                .SingleAsync(item => item.Id == track.Id)).Membership.ParentId));

        Assert.Equal(1, await DeletionTestActions.RemoveAsync(database.Context, season.Id, [episode.Id]));
        var withoutSeason = await LoadEpisodeAsync(database.Context, episode.Id);
        AssertTvHierarchy(withoutSeason, series.Id, null, series.Id, series.Id);
        Assert.Null(withoutSeason.ParentIndexNumber);

        Assert.Equal(1, await DeletionTestActions.RemoveAsync(database.Context, series.Id, [episode.Id]));
        var withoutSeries = await LoadEpisodeAsync(database.Context, episode.Id);
        AssertTvHierarchy(withoutSeries, null, null, null, null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => DeletionTestActions.RemoveAsync(database.Context, album.Id, [track.Id]));
        Assert.Equal(album.Id, ((await database.Context.MusicTracks.AsNoTracking().SingleAsync(item => item.Id == track.Id)).Membership == null ? (Guid?)null : (await database.Context.MusicTracks.AsNoTracking().SingleAsync(item => item.Id == track.Id)).Membership.ParentId));
    }

    [Fact]
    public async Task Tv_seasons_are_number_ordered_unique_per_series_and_support_direct_members()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new MediaCollectionService(database.Context);
        var series = await service.CreateAsync(MediaItemKind.TvSeries, "Series");
        var seasonTen = await service.CreateAsync(
            MediaItemKind.TvSeason,
            "Season Ten",
            expectedParentRevision: (await service.GetAsync(series.Id))!.Revision, parentCollectionId: series.Id,
            indexNumber: 10);
        var unnumbered = await service.CreateAsync(
            MediaItemKind.TvSeason,
            "Special",
            expectedParentRevision: (await service.GetAsync(series.Id))!.Revision, parentCollectionId: series.Id);
        var seasonTwo = await service.CreateAsync(
            MediaItemKind.TvSeason,
            "Season Two",
            expectedParentRevision: (await service.GetAsync(series.Id))!.Revision, parentCollectionId: series.Id,
            indexNumber: 2);

        var seasons = await service.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaItemKind.TvSeason,
            ParentCollectionId = series.Id,
            Take = 20
        });
        Assert.Equal(
            ["Season Two", "Season Ten", "Special"],
            seasons.Items.Select(item => item.Name));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await service.CreateAsync(
            MediaItemKind.TvSeason,
            "Duplicate season two",
            expectedParentRevision: (await service.GetAsync(series.Id))!.Revision, parentCollectionId: series.Id,
            indexNumber: 2));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await service.CreateAsync(
            MediaItemKind.TvSeason,
            "Invalid negative season",
            expectedParentRevision: (await service.GetAsync(series.Id))!.Revision, parentCollectionId: series.Id,
            indexNumber: -1));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await service.CreateAsync(
            MediaItemKind.TvSeason,
            "Invalid large season",
            expectedParentRevision: (await service.GetAsync(series.Id))!.Revision, parentCollectionId: series.Id,
            indexNumber: 10000));

        var otherSeries = await service.CreateAsync(MediaItemKind.TvSeries, "Other series");
        var allowedSameNumber = await service.CreateAsync(
            MediaItemKind.TvSeason,
            "Other season two",
            expectedParentRevision: (await service.GetAsync(otherSeries.Id))!.Revision, parentCollectionId: otherSeries.Id,
            indexNumber: 2);
        Assert.Equal(otherSeries.Id, allowedSameNumber.ParentCollectionId);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ApplyMembersAsync(
                service, MediaItemKind.TvSeries, MediaItemKind.TvSeason,
                [seasonTwo.Id], otherSeries.Id));
        Assert.Equal(
            series.Id,
            ((await database.Context.TvSeasons.AsNoTracking()
                .SingleAsync(item => item.Id == seasonTwo.Id)).Membership == null ? (Guid?)null : (await database.Context.TvSeasons.AsNoTracking()
                .SingleAsync(item => item.Id == seasonTwo.Id)).Membership.ParentId));

        var invalidExistingSeason = new TvSeason
        {
            Name = "Invalid existing season",
            Membership =Koukei.Data.Entities.MediaMembership.Create(otherSeries.Id),
            IndexNumber = -1
        };
        database.Context.TvSeasons.Add(invalidExistingSeason);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ApplyMembersAsync(
                service, MediaItemKind.TvSeries, MediaItemKind.TvSeason,
                [invalidExistingSeason.Id], series.Id));

        var inSeason = new TvEpisode { Name = "In season" };
        var direct = new TvEpisode { Name = "Direct" };
        database.Context.AddRange(inSeason, direct);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        await ApplyMembersAsync(
            service, MediaItemKind.TvSeries, MediaItemKind.TvEpisode,
            [inSeason.Id], series.Id, seasonTwo.Id);
        await ApplyMembersAsync(
            service, MediaItemKind.TvSeries, MediaItemKind.TvEpisode,
            [direct.Id], series.Id);

        var directMembers = await service.GetItemsAsync(new MediaCollectionItemsQuery
        {
            CollectionId = series.Id,
            DirectMembersOnly = true,
            Take = 20
        });
        Assert.Equal(direct.Id, Assert.Single(directMembers.Items).Id);
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetItemsAsync(
            new MediaCollectionItemsQuery
            {
                CollectionId = seasonTen.Id,
                DirectMembersOnly = true
            }));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ApplyCurrentAsync(service, new MediaCollectionAssignment
            {
                CollectionKind = MediaItemKind.TvSeries,
                ItemIds = [direct.Id],
                ExistingCollectionId = series.Id,
                NewSeasonName = "Duplicate from assignment",
                NewSeasonIndexNumber = 2
            }));
        Assert.False(await database.Context.TvSeasons.AsNoTracking()
            .AnyAsync(item => item.Name == "Duplicate from assignment"));
    }

    [Fact]
    public async Task Collection_thumbnails_fall_back_to_four_most_recent_member_thumbnails()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new MediaCollectionService(database.Context);
        var album = await service.CreateAsync(MediaItemKind.MusicAlbum, "Album");
        var now = DateTimeOffset.UtcNow;
        var paths = new[]
        {
            "oldest.jpg",
            "older.jpg",
            "middle.jpg",
            "newer.jpg",
            "newest.jpg"
        };
        for (var index = 0; index < paths.Length; index++)
        {
            var track = new Music
            {
                Name = $"Track {index}",
                Membership =Koukei.Data.Entities.MediaMembership.Create(album.Id),
                DateCreated = now.AddMinutes(index)
            };
            track.Images.Add(MediaArtworkTestData.Create(paths[index]));
            database.Context.MusicTracks.Add(track);
        }

        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();

        var page = await service.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaItemKind.MusicAlbum,
            Take = 20
        });
        Assert.Equal(
            new[] { "newest.jpg", "newer.jpg", "middle.jpg", "older.jpg" }.Select(Path.GetFullPath),
            Assert.Single(page.Items).ThumbnailPaths);
        var detail = Assert.IsType<MediaCollectionDetail>(await service.GetAsync(album.Id));
        Assert.Equal(
            new[] { "newest.jpg", "newer.jpg", "middle.jpg", "older.jpg" }.Select(Path.GetFullPath),
            detail.ThumbnailPaths);

        var albumArtwork = MediaArtworkTestData.Create("album.jpg");
        albumArtwork.ItemId = album.Id;
        database.Context.LinkedImages.Add(albumArtwork);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        detail = Assert.IsType<MediaCollectionDetail>(await service.GetAsync(album.Id));
        Assert.Equal([Path.GetFullPath("album.jpg")], detail.ThumbnailPaths);
    }

    private static MediaLibraryRoot CreateRoot(MediaLibrary library, string path)
    {
        return new MediaLibraryRoot
        {
            MediaLibrary = library,
            Name = Path.GetFileName(path),
            Path = path
            
        };
    }

    private static async Task<CollectionGraph> SeedCollectionsAsync(KoukeiDbContext context)
    {
        var album = new MusicAlbum
        {
            Name = "Album",
            SortName = "ALBUM",
            Overview = "Album overview"
        };
        album.Images.Add(MediaArtworkTestData.Create("album-cover.jpg"));
        album.Genres.Add(new ItemGenre { Genre = new Genre { Name = "Rock" } });
        album.Tags.Add(new ItemTag { Tag = new Tag { Name = "Favorite" } });
        var trackTwo = new Music
        {
            Name = "Track Two",
            TrackNumber = 2        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(album)};
        var trackOne = new Music
        {
            Name = "Track One",
            TrackNumber = 1        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(album)};
        var parentOnlyTrack = new Music
        {
            Name = "Directly linked track",
            TrackNumber = 0,
            Membership =Koukei.Data.Entities.MediaMembership.Create(album.Id)
        };

        var audioBookSeries = new AudioBookSeries { Name = "Books" };
        var audioBook = new AudioBook
        {
            Name = "Book One",
            VolumeNumber = 1        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(audioBookSeries)};

        var radio = new Radio { Name = "Radio" };
        var radioEpisode = new RadioEpisode
        {
            Name = "Radio Episode",
            SeasonNumber = 1,
            EpisodeNumber = 1        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(radio)};

        var movieSeries = new MovieSeries { Name = "Movies" };
        var movie = new Movie
        {
            Name = "Movie One",
            PremiereDate = new DateOnly(2020, 1, 1)        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(movieSeries)};

        var tvSeries = new TvSeries { Name = "TV Series" };
        var firstSeason = new TvSeason
        {
            Name = "Season One",
            IndexNumber = 1        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(tvSeries)};
        var secondSeason = new TvSeason
        {
            Name = "Season Two",
            IndexNumber = 2        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(tvSeries)};
        var seasonOneEpisodeTwo = new TvEpisode
        {
            Name = "S1E2",
            ParentIndexNumber = 1,
            IndexNumber = 2        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(firstSeason)};
        var seasonOneEpisodeOne = new TvEpisode
        {
            Name = "S1E1",
            ParentIndexNumber = 1,
            IndexNumber = 1        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(firstSeason)};
        var seasonTwoEpisodeOne = new TvEpisode
        {
            Name = "S2E1",
            ParentIndexNumber = 2,
            IndexNumber = 1        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(secondSeason)};

        context.AddRange(
            album,
            trackOne,
            trackTwo,
            parentOnlyTrack,
            audioBookSeries,
            audioBook,
            radio,
            radioEpisode,
            movieSeries,
            movie,
            tvSeries,
            firstSeason,
            secondSeason,
            seasonOneEpisodeOne,
            seasonOneEpisodeTwo,
            seasonTwoEpisodeOne);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        return new CollectionGraph(
            album,
            audioBookSeries,
            radio,
            movieSeries,
            tvSeries,
            firstSeason);
    }

    private static async Task<int> ApplyMembersAsync(
        MediaCollectionService service,
        MediaItemKind collectionKind,
        MediaItemKind memberKind,
        IReadOnlyCollection<Guid> itemIds,
        Guid? collectionId,
        Guid? seasonId = null)
    {
        var result = await ApplyCurrentAsync(service, new MediaCollectionAssignment
        {
            CollectionKind = collectionKind,
            MemberKind = memberKind,
            ItemIds = itemIds,
            RemoveFromCollection = collectionId is null && seasonId is null,
            ExistingCollectionId = collectionId,
            ExistingSeasonId = seasonId
        });
        return result.AffectedCount;
    }

    private static Task<TvEpisode> LoadEpisodeAsync(KoukeiDbContext context, Guid id)
    {
        return context.TvEpisodes
            .AsNoTracking()
            .SingleAsync(item => item.Id == id);
    }

    private static void AssertTvHierarchy(
        TvEpisode episode,
        Guid? seriesId,
        Guid? seasonId,
        Guid? parentId,
        Guid? topParentId)
    {
        Assert.Equal(seriesId, (episode.Ancestry == null ? (Guid?)null : episode.Ancestry.RootId));
        Assert.Equal(seasonId, (episode.Membership == null ? (Guid?)null : episode.Membership.ParentId) == (episode.Ancestry == null ? (Guid?)null : episode.Ancestry.RootId) ? null : (episode.Membership == null ? (Guid?)null : episode.Membership.ParentId));
        Assert.Equal(parentId, (episode.Membership == null ? (Guid?)null : episode.Membership.ParentId));
        Assert.Equal(topParentId, (episode.Ancestry == null ? (Guid?)null : episode.Ancestry.RootId));
    }

    private static void AssertCollectionHierarchy(
        Guid? typedCollectionId,
        Guid? parentId,
        Guid? topParentId,
        Guid? expectedCollectionId)
    {
        Assert.Equal(expectedCollectionId, typedCollectionId);
        Assert.Equal(expectedCollectionId, parentId);
        Assert.Equal(expectedCollectionId, topParentId);
    }

    private sealed record CollectionGraph(
        MusicAlbum Album,
        AudioBookSeries AudioBookSeries,
        Radio Radio,
        MovieSeries MovieSeries,
        TvSeries TvSeries,
        TvSeason FirstSeason);
    private static async Task<MediaCollectionAssignmentResult> ApplyCurrentAsync(MediaCollectionService service, MediaCollectionAssignment request)
    {
        var seeds = request.ItemIds.Concat(new[] { request.ExistingCollectionId, request.ExistingSeasonId }.OfType<Guid>()).Distinct().ToArray();
        var revisions = await service.ReadAssignmentRevisionsAsync(seeds);
        return await service.ApplyAssignmentAsync(new MediaCollectionAssignment
        {
            ExpectedRevisions = revisions, CollectionKind = request.CollectionKind, MemberKind = request.MemberKind,
            ItemIds = request.ItemIds, RemoveFromCollection = request.RemoveFromCollection,
            ExistingCollectionId = request.ExistingCollectionId, NewCollectionName = request.NewCollectionName,
            ExistingSeasonId = request.ExistingSeasonId, NewSeasonName = request.NewSeasonName, NewSeasonIndexNumber = request.NewSeasonIndexNumber
        });
    }

}
