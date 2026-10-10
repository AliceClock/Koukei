using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Audio.Radio;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class MediaCollectionBusTests
{
    [Fact]
    public async Task Assignment_versions_round_trip_and_only_committed_changes_notify()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("collection-concurrency");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var old = new MovieSeries { Name = "Same" }; var target = new MovieSeries { Name = "Same" };
        var movie = new Movie { Name = "Movie", Membership = MediaMembership.ForParent(old) };
        db.AddRange(old, target, movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
        var notifier = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = notifier.Revision;
        var snapshot = await bus.ReadAssignmentRevisionsAsync([movie.Id, target.Id], token);
        Assert.Equal(3, snapshot.Count);
        var cards = await bus.SearchAsync(new() { Kind = MediaCollectionKind.MovieSeries }, token);
        foreach (var card in cards.Items) Assert.Equal(snapshot[card.Id], card.Revision);
        MediaCollectionAssignment Request(Guid parent, IReadOnlyDictionary<Guid, long> revisions) => new()
        { CollectionKind = MediaCollectionKind.MovieSeries, MemberKind = MediaCollectionMemberKind.Movie,
          ItemIds = [movie.Id], ExistingCollectionId = parent, ExpectedRevisions = revisions };
        await lifecycle.AssignCollectionAsync(Request(target.Id, snapshot), token);
        Assert.Equal(baseline + 1, notifier.Revision);
        await Assert.ThrowsAsync<MediaRelationConflictException>(() => bus.ApplyAssignmentAsync(Request(old.Id, snapshot), token));
        Assert.Equal(baseline + 1, notifier.Revision);
        var current = await bus.ReadAssignmentRevisionsAsync([movie.Id, old.Id], token);
        await using (var transaction = await db.Database.BeginTransactionAsync(token))
        {
            await lifecycle.AssignCollectionAsync(Request(old.Id, current), token);
            Assert.Equal(baseline + 1, notifier.Revision);
            await transaction.RollbackAsync(token);
        }
        Assert.Equal(target.Id, await db.MediaMemberships.Where(x => x.ChildId == movie.Id).Select(x => x.ParentId).SingleAsync(token));
        await bus.ApplyAssignmentAsync(Request(old.Id, current), token);
        Assert.Equal(baseline + 2, notifier.Revision);
    }

    [Fact]
    public async Task Collection_cursor_round_trips_through_bus_without_merging_namesakes()
    {
        using var directory = new TempDirectory("collection-cursor");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db"))
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync();
        var context = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        context.AddRange(Enumerable.Range(0, 65).Select(_ => new MovieSeries { Name = "Same title" }));
        await context.SaveChangesAsync(); context.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
        var first = await bus.SearchAsync(new() { Kind = MediaCollectionKind.MovieSeries, Take = 60 });
        Assert.Equal(60, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        var second = await bus.SearchAsync(new() { Kind = MediaCollectionKind.MovieSeries, Cursor = first.NextCursor, Take = 60 });
        Assert.Equal(5, second.Items.Count);
        Assert.Equal(60, second.Skip);
        Assert.Equal(65, second.TotalCount);
        Assert.Null(second.NextCursor);
        Assert.Equal(65, first.Items.Concat(second.Items).Select(item => item.Id).Distinct().Count());
    }

    [Fact]
    public void Collection_kind_values_are_stable_and_match_the_persisted_kinds()
    {
        Assert.Equal((int)MediaItemKind.MusicAlbum, (int)MediaCollectionKind.MusicAlbum);
        Assert.Equal((int)MediaItemKind.AudioBookSeries, (int)MediaCollectionKind.AudioBookSeries);
        Assert.Equal((int)MediaItemKind.Radio, (int)MediaCollectionKind.Radio);
        Assert.Equal((int)MediaItemKind.MovieSeries, (int)MediaCollectionKind.MovieSeries);
        Assert.Equal((int)MediaItemKind.TvSeason, (int)MediaCollectionKind.TvSeason);
        Assert.Equal((int)MediaItemKind.TvSeries, (int)MediaCollectionKind.TvSeries);
        Assert.Equal((int)MediaItemKind.Music, (int)MediaCollectionMemberKind.Music);
        Assert.Equal((int)MediaItemKind.AudioBook, (int)MediaCollectionMemberKind.AudioBook);
        Assert.Equal((int)MediaItemKind.RadioEpisode, (int)MediaCollectionMemberKind.RadioEpisode);
        Assert.Equal((int)MediaItemKind.Movie, (int)MediaCollectionMemberKind.Movie);
        Assert.Equal((int)MediaItemKind.TvEpisode, (int)MediaCollectionMemberKind.TvEpisode);
        Assert.Equal((int)MediaItemKind.TvSeason, (int)MediaCollectionMemberKind.TvSeason);
    }

    [Fact]
    public async Task Collection_bus_creates_writable_collections_and_assigns_media_hierarchy()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("collection-bus-write");
        await using var services = new ServiceCollection()
            .AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db"))
            .BuildServiceProvider();

        await using (var initializationScope = services.CreateAsyncScope())
        {
            await initializationScope.ServiceProvider
                .GetRequiredService<IKoukeiDataGateway>()
                .EnsureReadyAsync(cancellationToken);
        }

        await using var scope = services.CreateAsyncScope();
        var collections = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
        var context = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var album = await collections.CreateAsync(
            MediaCollectionKind.MusicAlbum,
            "Album",
            cancellationToken: cancellationToken);
        var audioBookSeries = await collections.CreateAsync(
            MediaCollectionKind.AudioBookSeries,
            "Audio books",
            cancellationToken: cancellationToken);
        var radio = await collections.CreateAsync(
            MediaCollectionKind.Radio,
            "Radio",
            cancellationToken: cancellationToken);
        var movieSeries = await collections.CreateAsync(
            MediaCollectionKind.MovieSeries,
            "Movies",
            cancellationToken: cancellationToken);
        var series = await collections.CreateAsync(
            MediaCollectionKind.TvSeries,
            "Series",
            cancellationToken: cancellationToken);
        var season = await collections.CreateAsync(
            MediaCollectionKind.TvSeason,
            "Season 1",
            expectedParentRevision: (await collections.GetAsync(series.Id))!.Revision, parentCollectionId: series.Id,
            indexNumber: 1,
            cancellationToken: cancellationToken);
        var secondSeries = await collections.CreateAsync(
            MediaCollectionKind.TvSeries,
            "Second series",
            cancellationToken: cancellationToken);
        var movableSeason = await collections.CreateAsync(
            MediaCollectionKind.TvSeason,
            "Season 2",
            expectedParentRevision: (await collections.GetAsync(series.Id))!.Revision, parentCollectionId: series.Id,
            indexNumber: 2,
            cancellationToken: cancellationToken);
        Assert.Equal(MediaCollectionKind.MusicAlbum, album.Kind);
        Assert.Equal(MediaCollectionKind.AudioBookSeries, audioBookSeries.Kind);
        Assert.Equal(MediaCollectionKind.Radio, radio.Kind);
        Assert.Equal(MediaCollectionKind.MovieSeries, movieSeries.Kind);
        Assert.Equal(MediaCollectionKind.TvSeries, series.Kind);
        Assert.Equal(MediaCollectionKind.TvSeason, season.Kind);
        Assert.Equal(series.Id, season.ParentCollectionId);

        var track = new Music { Name = "Track" };
        var audioBook = new AudioBook { Name = "Book" };
        var radioEpisode = new RadioEpisode { Name = "Radio episode" };
        var movie = new Movie { Name = "Movie" };
        var episode = new TvEpisode { Name = "Episode" };
        context.AddRange(track, audioBook, radioEpisode, movie, episode);
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();

        Assert.Equal(1, (await ApplyCurrentAsync(collections, new MediaCollectionAssignment
        {
            CollectionKind = MediaCollectionKind.MusicAlbum,
            MemberKind = MediaCollectionMemberKind.Music,
            ItemIds = [track.Id],
            ExistingCollectionId = album.Id
        }, cancellationToken)).AffectedCount);
        Assert.Equal(1, (await ApplyCurrentAsync(collections, new MediaCollectionAssignment
        {
            CollectionKind = MediaCollectionKind.AudioBookSeries,
            MemberKind = MediaCollectionMemberKind.AudioBook,
            ItemIds = [audioBook.Id],
            ExistingCollectionId = audioBookSeries.Id
        }, cancellationToken)).AffectedCount);
        Assert.Equal(1, (await ApplyCurrentAsync(collections, new MediaCollectionAssignment
        {
            CollectionKind = MediaCollectionKind.Radio,
            MemberKind = MediaCollectionMemberKind.RadioEpisode,
            ItemIds = [radioEpisode.Id],
            ExistingCollectionId = radio.Id
        }, cancellationToken)).AffectedCount);
        Assert.Equal(1, (await ApplyCurrentAsync(collections, new MediaCollectionAssignment
        {
            CollectionKind = MediaCollectionKind.MovieSeries,
            MemberKind = MediaCollectionMemberKind.Movie,
            ItemIds = [movie.Id],
            ExistingCollectionId = movieSeries.Id
        }, cancellationToken)).AffectedCount);
        Assert.Equal(1, (await ApplyCurrentAsync(collections, new MediaCollectionAssignment
        {
            CollectionKind = MediaCollectionKind.TvSeries,
            MemberKind = MediaCollectionMemberKind.TvEpisode,
            ItemIds = [episode.Id],
            ExistingCollectionId = series.Id,
            ExistingSeasonId = season.Id
        }, cancellationToken)).AffectedCount);
        Assert.Equal(1, (await ApplyCurrentAsync(collections, new MediaCollectionAssignment
        {
            CollectionKind = MediaCollectionKind.TvSeries,
            MemberKind = MediaCollectionMemberKind.TvSeason,
            ItemIds = [movableSeason.Id],
            ExistingCollectionId = secondSeries.Id
        }, cancellationToken)).AffectedCount);
        Assert.Equal(secondSeries.Id, ((await context.TvSeasons
            .AsNoTracking()
            .SingleAsync(item => item.Id == movableSeason.Id, cancellationToken)).Membership == null ? (Guid?)null : (await context.TvSeasons
            .AsNoTracking()
            .SingleAsync(item => item.Id == movableSeason.Id, cancellationToken)).Membership.ParentId));

        var atomicTrack = new Music { Name = "Atomic track" };
        context.MusicTracks.Add(atomicTrack);
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();
        var atomicResult = await ApplyCurrentAsync(collections, 
            new MediaCollectionAssignment
            {
                CollectionKind = MediaCollectionKind.MusicAlbum,
                ItemIds = [atomicTrack.Id],
                NewCollectionName = "Atomic album"
            },
            cancellationToken);
        Assert.Equal(1, atomicResult.AffectedCount);
        Assert.NotNull(atomicResult.CollectionId);
        Assert.Equal(
            atomicResult.CollectionId,
            ((await context.MusicTracks
                .AsNoTracking()
                .SingleAsync(item => item.Id == atomicTrack.Id, cancellationToken)).Membership == null ? (Guid?)null : (await context.MusicTracks
                .AsNoTracking()
                .SingleAsync(item => item.Id == atomicTrack.Id, cancellationToken)).Membership.ParentId));

        var storedTrack = await context.MusicTracks
            .AsNoTracking()
            .SingleAsync(item => item.Id == track.Id, cancellationToken);
        Assert.Equal(album.Id, (storedTrack.Membership == null ? (Guid?)null : storedTrack.Membership.ParentId));
        Assert.Equal("Album", storedTrack.AlbumTitle);
        Assert.Equal(album.Id, (storedTrack.Membership == null ? (Guid?)null : storedTrack.Membership.ParentId));
        Assert.Equal(album.Id, (storedTrack.Ancestry == null ? (Guid?)null : storedTrack.Ancestry.RootId));
        var storedAudioBook = await context.AudioBooks
            .AsNoTracking()
            .SingleAsync(item => item.Id == audioBook.Id, cancellationToken);
        Assert.Equal(audioBookSeries.Id, (storedAudioBook.Membership == null ? (Guid?)null : storedAudioBook.Membership.ParentId));
        Assert.Equal(audioBookSeries.Id, (storedAudioBook.Membership == null ? (Guid?)null : storedAudioBook.Membership.ParentId));
        Assert.Equal(audioBookSeries.Id, (storedAudioBook.Ancestry == null ? (Guid?)null : storedAudioBook.Ancestry.RootId));
        var storedRadioEpisode = await context.RadioEpisodes
            .AsNoTracking()
            .SingleAsync(item => item.Id == radioEpisode.Id, cancellationToken);
        Assert.Equal(radio.Id, (storedRadioEpisode.Membership == null ? (Guid?)null : storedRadioEpisode.Membership.ParentId));
        Assert.Equal(radio.Id, (storedRadioEpisode.Membership == null ? (Guid?)null : storedRadioEpisode.Membership.ParentId));
        Assert.Equal(radio.Id, (storedRadioEpisode.Ancestry == null ? (Guid?)null : storedRadioEpisode.Ancestry.RootId));
        var storedMovie = await context.Movies
            .AsNoTracking()
            .SingleAsync(item => item.Id == movie.Id, cancellationToken);
        Assert.Equal(movieSeries.Id, (storedMovie.Membership == null ? (Guid?)null : storedMovie.Membership.ParentId));
        Assert.Equal(movieSeries.Id, (storedMovie.Membership == null ? (Guid?)null : storedMovie.Membership.ParentId));
        Assert.Equal(movieSeries.Id, (storedMovie.Ancestry == null ? (Guid?)null : storedMovie.Ancestry.RootId));
        var storedEpisode = await context.TvEpisodes
            .AsNoTracking()
            .SingleAsync(item => item.Id == episode.Id, cancellationToken);
        Assert.Equal(season.Id, (storedEpisode.Membership == null ? (Guid?)null : storedEpisode.Membership.ParentId));
        Assert.Equal(series.Id, (storedEpisode.Ancestry == null ? (Guid?)null : storedEpisode.Ancestry.RootId));
        var seasonMembers = await collections.GetItemsAsync(new MediaCollectionItemsQuery { CollectionId = season.Id }, cancellationToken);
        Assert.Equal(season.Id, Assert.Single(seasonMembers.Items).SeasonId);

        var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
        var removeRequest = new MediaDeletionRequest { Operation = MediaDeletionOperation.CollectionMembership, OwnerId = season.Id, Ids = [episode.Id] };
        var removePreview = await lifecycle.PreviewDeleteAsync(removeRequest, cancellationToken);
        Assert.Equal(1, (await lifecycle.DeleteAsync(removeRequest, removePreview.Token, cancellationToken)).AffectedCount);
        storedEpisode = await context.TvEpisodes
            .AsNoTracking()
            .SingleAsync(item => item.Id == episode.Id, cancellationToken);
        Assert.Equal(series.Id, (storedEpisode.Membership == null ? (Guid?)null : storedEpisode.Membership.ParentId));
        Assert.Equal(series.Id, (storedEpisode.Ancestry == null ? (Guid?)null : storedEpisode.Ancestry.RootId));
        var directMembers = await collections.GetItemsAsync(new MediaCollectionItemsQuery { CollectionId = series.Id, DirectMembersOnly = true }, cancellationToken);
        Assert.Null(Assert.Single(directMembers.Items).SeasonId);
    }

    [Fact]
    public async Task Collection_bus_maps_search_detail_hierarchy_and_member_media()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("collection-bus");
        await using var services = new ServiceCollection()
            .AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db"))
            .BuildServiceProvider();

        await using (var initializationScope = services.CreateAsyncScope())
        {
            await initializationScope.ServiceProvider
                .GetRequiredService<IKoukeiDataGateway>()
                .EnsureReadyAsync(cancellationToken);
        }

        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var album = new MusicAlbum
        {
            Name = "Album",
            Overview = "Album overview"
        };
        album.Images.Add(MediaArtworkTestData.Create("album-cover.jpg"));
        var track = new Music
        {
            Name = "Track",
            TrackNumber = 1,
            AlbumTitle = "Album"
,Membership = Koukei.Data.Entities.MediaMembership.ForParent(album)        };
        track.RelatedPeople.Add(new ItemPerson
        {
            Person = new Person { Name = "Artist identity" }, Role = RoleKind.Artist, CreditedAs = "Artist"
        });
        var trackFile = new MediaFile
        {
            
            Path = Path.GetFullPath("collection-track.flac"),
            
            FileName = "collection-track.flac",
            Extension = ".flac",
            Availability = Koukei.Data.Enums.MediaFileAvailability.Unmanaged
        };
        track.SetDefaultFileId(trackFile.Id);
        track.Versions.SelectMany(version => version.Parts).Single(part => part.FileId == trackFile.Id).File = trackFile;
        
        track.SetDefaultFileId(trackFile.Id);
        track.Images.Add(MediaArtworkTestData.Create("track-cover.jpg"));
        trackFile.MediaStreams.Add(new AudioStreamInfo
        {
            MediaFile = trackFile,
            MediaFileId = trackFile.Id,
            StreamIndex = 0,
            Duration = 90,
            Codec = "flac"
        });

        var audioBookSeries = new AudioBookSeries { Name = "Books" };
        var audioBook = new AudioBook
        {
            Name = "Book"        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(audioBookSeries)};
        var radio = new Radio { Name = "Radio" };
        var radioEpisode = new RadioEpisode
        {
            Name = "Episode"        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(radio)};
        var movieSeries = new MovieSeries { Name = "Movies" };
        var movie = new Movie
        {
            Name = "Movie"        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(movieSeries)};
        var tvSeries = new TvSeries { Name = "TV" };
        tvSeries.Artwork.Add(MediaArtworkTestData.Media("tv-poster.jpg", LinkedImageType.Primary));
        tvSeries.Artwork.Add(MediaArtworkTestData.Media("tv-backdrop.jpg", LinkedImageType.Backdrop));
        tvSeries.Artwork.Add(MediaArtworkTestData.Media("tv-banner.jpg", LinkedImageType.Banner));
        var season = new TvSeason
        {
            Name = "Season 1",
            IndexNumber = 1        ,Membership = Koukei.Data.Entities.MediaMembership.ForParent(tvSeries)};
        var tvEpisode = new TvEpisode
        {
            Name = "S1E1",
            ParentIndexNumber = 1,
            IndexNumber = 1
,Membership = Koukei.Data.Entities.MediaMembership.ForParent(season)        };
        context.AddRange(
            album,
            track,
            audioBookSeries,
            audioBook,
            radio,
            radioEpisode,
            movieSeries,
            movie,
            tvSeries,
            season,
            tvEpisode);
        context.UserMediaStates.Add(new UserMediaState
        {
            Item = track,
            IsFavorite = true,
            UserRating = 5,
            PlayCount = 2
        });
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();

        var collections = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => collections.SearchAsync(
            new MediaCollectionQuery { Kind = MediaCollectionKind.Unknown }, cancellationToken));
        var expected = new Dictionary<MediaCollectionKind, (Guid Id, int Items, int Children)>
        {
            [MediaCollectionKind.MusicAlbum] = (album.Id, 1, 0),
            [MediaCollectionKind.AudioBookSeries] = (audioBookSeries.Id, 1, 0),
            [MediaCollectionKind.Radio] = (radio.Id, 1, 0),
            [MediaCollectionKind.MovieSeries] = (movieSeries.Id, 1, 0),
            [MediaCollectionKind.TvSeries] = (tvSeries.Id, 1, 1)
        };
        foreach (var (kind, value) in expected)
        {
            var page = await collections.SearchAsync(new MediaCollectionQuery
            {
                Kind = kind,
                Take = 10
            }, cancellationToken);
            var summary = Assert.Single(page.Items);
            Assert.Equal(value.Id, summary.Id);
            Assert.Equal(kind, summary.Kind);
            Assert.Equal(value.Items, summary.ItemCount);
            Assert.Equal(value.Children, summary.ChildCollectionCount);
            if (kind == MediaCollectionKind.TvSeries)
            {
                Assert.Equal(Path.Combine(directory.Path, "Assets", "Images", "tv-poster.jpg"), summary.PosterPath);
                Assert.Equal(Path.Combine(directory.Path, "Assets", "Images", "tv-backdrop.jpg"), summary.BackdropPath);
                Assert.Equal(Path.Combine(directory.Path, "Assets", "Images", "tv-banner.jpg"), summary.BannerPath);
            }
        }

        var seasons = await collections.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaCollectionKind.TvSeason,
            ParentCollectionId = tvSeries.Id,
            Take = 10
        }, cancellationToken);
        var seasonSummary = Assert.Single(seasons.Items);
        Assert.Equal(season.Id, seasonSummary.Id);
        Assert.Equal(tvSeries.Id, seasonSummary.ParentCollectionId);
        Assert.Equal(1, seasonSummary.IndexNumber);

        var detail = Assert.IsType<MediaCollectionDetail>(
            await collections.GetAsync(album.Id, cancellationToken));
        Assert.Equal(MediaCollectionKind.MusicAlbum, detail.Kind);
        Assert.Equal("Album overview", detail.Overview);
        Assert.Equal([Path.GetFullPath("album-cover.jpg")], detail.ThumbnailPaths);

        var members = await collections.GetItemsAsync(new MediaCollectionItemsQuery
        {
            CollectionId = album.Id,
            Take = 10
        }, cancellationToken);
        var member = Assert.Single(members.Items);
        Assert.Equal(MediaLibraryItemKind.Audio, member.Kind);
        Assert.Equal(MediaLibraryCategory.Music, member.Category);
        Assert.Equal(album.Id, member.CollectionId);
        Assert.Null(member.SeasonId);
        Assert.Equal("Artist", member.Artist);
        Assert.Equal("Album", member.Album);
        Assert.Equal(TimeSpan.FromSeconds(90), member.Duration);
        Assert.Equal(Path.GetFullPath("track-cover.jpg"), member.ThumbnailPath);
        Assert.True(member.IsFavorite);
        Assert.Equal(5, member.UserRating);
        Assert.Equal(2, member.PlayCount);

        var seasonMembers = await collections.GetItemsAsync(new MediaCollectionItemsQuery
        {
            CollectionId = season.Id,
            Take = 10
        }, cancellationToken);
        var seasonMember = Assert.Single(seasonMembers.Items);
        Assert.Equal(tvSeries.Id, seasonMember.CollectionId);
        Assert.Equal(season.Id, seasonMember.SeasonId);

        var directSeriesMembers = await collections.GetItemsAsync(
            new MediaCollectionItemsQuery
            {
                CollectionId = tvSeries.Id,
                DirectMembersOnly = true,
                Take = 10
            },
            cancellationToken);
        Assert.Equal(0, directSeriesMembers.TotalCount);

        var unmanagedAlbums = await collections.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaCollectionKind.MusicAlbum,
            OnlyUnmanaged = true,
            Take = 10
        }, cancellationToken);
        Assert.Equal(album.Id, Assert.Single(unmanagedAlbums.Items).Id);
        var wrongLibraryAlbums = await collections.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaCollectionKind.MusicAlbum,
            LibraryId = Guid.NewGuid(),
            Take = 10
        }, cancellationToken);
        Assert.Equal(0, wrongLibraryAlbums.TotalCount);
    }

    private static async Task<MediaCollectionAssignmentResult> ApplyCurrentAsync(IMediaCollectionBus service, MediaCollectionAssignment request, CancellationToken cancellationToken = default)
    {
        var seeds = request.ItemIds.Concat(new[] { request.ExistingCollectionId, request.ExistingSeasonId }.OfType<Guid>()).Distinct().ToArray();
        var revisions = await service.ReadAssignmentRevisionsAsync(seeds, cancellationToken);
        return await service.ApplyAssignmentAsync(new MediaCollectionAssignment
        {
            ExpectedRevisions = revisions, CollectionKind = request.CollectionKind, MemberKind = request.MemberKind,
            ItemIds = request.ItemIds, RemoveFromCollection = request.RemoveFromCollection,
            ExistingCollectionId = request.ExistingCollectionId, NewCollectionName = request.NewCollectionName,
            ExistingSeasonId = request.ExistingSeasonId, NewSeasonName = request.NewSeasonName, NewSeasonIndexNumber = request.NewSeasonIndexNumber
        }, cancellationToken);
    }

}
