using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class MediaLibraryDetailBusTests
{
    [Fact]
    public async Task Newly_committed_local_movie_is_immediately_available_to_the_detail_bus()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("media-import-detail");
        await using var services = new ServiceCollection()
            .AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db"))
            .BuildServiceProvider();

        await using (var initializationScope = services.CreateAsyncScope())
        {
            await initializationScope.ServiceProvider
                .GetRequiredService<IKoukeiDataGateway>()
                .EnsureReadyAsync(cancellationToken);
        }

        MediaImportCommitResult imported;
        await using (var importScope = services.CreateAsyncScope())
        {
            imported = await importScope.ServiceProvider.GetRequiredService<IMediaImportBus>()
                .CommitPreparedAsync(new MediaImportCommitRequest
                {
                    DetectedKind = MediaLibraryItemKind.Video,
                    Category = MediaLibraryCategory.Movie,
                    Title = "Imported movie",
                    File = new MediaFileProbeResult
                    {
                        Path = Path.Combine(directory.Path, "imported.mkv"),
                        Extension = ".mkv",
                        Streams =
                        [
                            new MediaStreamProbeResult
                            {
                                Kind = MediaLibraryStreamKind.Video,
                                StreamIndex = 0
                            }
                        ]
                    }
                }, cancellationToken);
        }

        Assert.Equal(MediaImportCommitStatus.Imported, imported.Status);
        Assert.NotNull(imported.MediaItemId);
        await using var detailScope = services.CreateAsyncScope();
        var detail = await detailScope.ServiceProvider.GetRequiredService<IMediaLibraryBus>()
            .GetDetailAsync(imported.MediaItemId.Value, cancellationToken);
        Assert.NotNull(detail);
        Assert.Equal(imported.MediaItemId, detail.Id);
        Assert.Equal(MediaDetailKind.Movie, detail.DetailKind);
    }

    [Fact]
    public async Task Detail_bus_maps_movie_metadata_people_artwork_streams_and_user_state()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("media-detail-bus");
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
        var person = new Person { Name = "Lead Actor" };
        person.Images.Add(MediaArtworkTestData.Person("actor.jpg", LinkedImageType.Primary));
        var movie = new Movie
        {
            Name = "Example Movie",
            OriginalTitle = "Original Example",
            Overview = "A complete movie overview.",
            Tagline = "An example that matters.",
            OfficialRating = "PG-13",
            ProductionYear = 2026,
            PremiereDate = new DateOnly(2026, 8, 12)
        };
        var movieSeries = new MovieSeries
        {
            Name = "Example Movie Collection",
            Overview = "A collection whose members use the shared movie detail page."
        };
        movie.SetParentId(movieSeries.Id);
        var mediaFile = new MediaFile
        {
            
            
            
            Path = Path.Combine(directory.Path, "example.mkv"),
            
            FileName = "example.mkv",
            Extension = ".mkv",
            Container = "mkv",
            FileSize = 1_500_000_000,
            Availability = Koukei.Data.Enums.MediaFileAvailability.Unmanaged
        };
        movie.SetDefaultFileId(mediaFile.Id);
        movie.Versions.SelectMany(version => version.Parts).Single(part => part.FileId == mediaFile.Id).File = mediaFile;
        
        movie.SetDefaultFileId(mediaFile.Id);
        var trailer = new Koukei.Data.Entities.Video.Video
        {
            Name = "Example Movie Trailer"
        };
        var trailerFile = new MediaFile
        {
            
            Path = Path.Combine(directory.Path, "example-trailer.mkv"),
            
            FileName = "example-trailer.mkv",
            Extension = ".mkv",
            Availability = Koukei.Data.Enums.MediaFileAvailability.Unmanaged
        };
        context.MediaFiles.Add(trailerFile);
        
        trailer.SetDefaultFileId(trailerFile.Id);
        movie.RelatedVideos.Add(new MediaRelatedVideo
        {
            OwnerItem = movie,
            OwnerItemId = movie.Id,
            VideoItem = trailer,
            VideoItemId = trailer.Id,
            Kind = Koukei.Data.Enums.MediaRelatedVideoKind.Trailer,
            SortOrder = 0
        });
        movie.Genres.Add(new ItemGenre { Genre = new Genre { Name = "Drama" } });
        movie.Tags.Add(new ItemTag { Tag = new Tag { Name = "Featured" } });
        movie.Studios.Add(new ItemStudio
        {
            Studio = new Studio { Name = "Koukei Pictures" },
            SortOrder = 0
        });
        movie.RelatedPeople.Add(new ItemPerson
        {
            Person = person,
            Role = RoleKind.Actor,
            RoleName = "The lead",
            SortOrder = 0
        });
        movie.MetadataExternalIds.Add(new MediaMetadataExternalId
        {
            ProviderKey = "imdb",
            ExternalId = "tt1234567",
            CanonicalUri = "https://www.imdb.com/title/tt1234567/",
            IsPrimary = true
        });
        movie.Ratings.Add(new ItemRating
        {
            Rating = new Rating { Source = "TMDB" },
            Value = 8.6f
        });
        movie.Artwork.Add(MediaArtworkTestData.Media("poster.jpg", LinkedImageType.Primary));
        movie.Artwork.Add(MediaArtworkTestData.Media("backdrop.jpg", LinkedImageType.Backdrop));
        movie.Artwork.Add(MediaArtworkTestData.Media("banner.jpg", LinkedImageType.Banner));
        mediaFile.MediaStreams.Add(new VideoStreamInfo
        {
            MediaFile = mediaFile,
            MediaFileId = mediaFile.Id,
            StreamIndex = 0,
            Duration = 7_200,
            Codec = "hevc",
            Width = 3_840,
            Height = 2_160
        });
        mediaFile.MediaStreams.Add(new SubtitleStreamInfo
        {
            MediaFile = mediaFile,
            MediaFileId = mediaFile.Id,
            StreamIndex = 2,
            Codec = "subrip",
            Language = "en",
            IsDefault = true
        });
        context.MovieSeries.Add(movieSeries);
        movie.Versions.Single().UserState = new() { Part = movie.Versions.Single().Parts.Single(), PlaybackPositionTicks = TimeSpan.FromMinutes(20).Ticks };
        context.Movies.Add(movie);
        context.UserMediaStates.Add(new UserMediaState
        {
            Item = movie,
            IsFavorite = true,
            UserRating = 4,
            PlayCount = 3
        });
        context.UserMediaStates.Add(new UserMediaState
        {
            Item = trailer,
            IsFavorite = true
        });
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();

        var searchPage = await scope.ServiceProvider
            .GetRequiredService<IMediaLibraryBus>()
            .SearchAsync(new MediaLibraryQuery
            {
                Category = MediaLibraryCategory.Movie,
                Take = 10
            }, cancellationToken);
        Assert.Equal(2, searchPage.TotalCount);
        var searchItem = Assert.Single(searchPage.Items, item => item.Id == movie.Id);
        Assert.Equal(Path.Combine(directory.Path, "Assets", "Images", "poster.jpg"), searchItem.PosterPath);
        Assert.Equal(Path.Combine(directory.Path, "Assets", "Images", "backdrop.jpg"), searchItem.BackdropPath);
        Assert.Equal(Path.Combine(directory.Path, "Assets", "Images", "banner.jpg"), searchItem.BannerPath);
        Assert.Equal("A complete movie overview.", searchItem.Overview);
        Assert.Equal(2026, searchItem.ProductionYear);

        var seriesSearchItem = Assert.Single(searchPage.Items, item => item.Id == movieSeries.Id);
        Assert.Equal(MediaLibraryItemKind.Video, seriesSearchItem.Kind);
        Assert.Equal(MediaLibraryCategory.Movie, seriesSearchItem.Category);

        var detail = Assert.IsType<MediaItemDetail>(await scope.ServiceProvider
            .GetRequiredService<IMediaLibraryBus>()
            .GetDetailAsync(movie.Id, cancellationToken));

        Assert.Equal(MediaDetailKind.Movie, detail.DetailKind);
        Assert.Equal(MediaLibraryItemKind.Video, detail.Kind);
        Assert.Equal(MediaLibraryCategory.Movie, detail.Category);
        Assert.Equal("Original Example", detail.OriginalTitle);
        Assert.Equal("A complete movie overview.", detail.Overview);
        Assert.Equal("An example that matters.", detail.Tagline);
        Assert.Equal("PG-13", detail.OfficialRating);
        Assert.Equal(new DateOnly(2026, 8, 12), detail.PremiereDate);
        Assert.Equal(["Drama"], detail.GenreNames);
        Assert.Equal(["Featured"], detail.TagNames);
        Assert.Equal(["Koukei Pictures"], detail.StudioNames);
        var credit = Assert.Single(detail.People);
        Assert.Equal("Lead Actor", credit.Name);
        Assert.Equal(MediaCreditRole.Actor, credit.Role);
        Assert.Equal("The lead", credit.RoleName);
        Assert.Equal(Path.Combine(directory.Path, "Assets", "Images", "actor.jpg"), credit.ImagePath);
        Assert.Contains(detail.Artwork, image =>
            image.Kind == MediaArtworkKind.Poster && image.Path == Path.Combine(directory.Path, "Assets", "Images", "poster.jpg"));
        Assert.Contains(detail.Artwork, image =>
            image.Kind == MediaArtworkKind.Backdrop && image.Path == Path.Combine(directory.Path, "Assets", "Images", "backdrop.jpg"));
        Assert.Equal(8.6, Assert.Single(detail.Ratings).Value!.Value, precision: 1);
        Assert.Equal("hevc", Assert.Single(detail.Streams, stream =>
            stream.Kind == MediaLibraryStreamKind.Video).Codec);
        Assert.Contains(detail.Streams, stream =>
            stream.Kind == MediaLibraryStreamKind.Subtitle && stream.StreamIndex == 2);
        var externalId = Assert.Single(detail.ExternalIds);
        Assert.Equal("imdb", externalId.ProviderKey);
        Assert.Equal("https://www.imdb.com/title/tt1234567/", externalId.CanonicalUri);
        Assert.True(detail.IsFavorite);
        Assert.Equal(4, detail.UserRating);
        Assert.Equal(TimeSpan.FromMinutes(20), detail.PlaybackPosition);
        Assert.Equal(3, detail.PlayCount);
        var relatedVideo = Assert.Single(detail.RelatedVideos);
        Assert.Equal(trailer.Id, relatedVideo.VideoItemId);
        Assert.True(relatedVideo.IsFavorite);
        var relatedFile = Assert.Single(relatedVideo.Files);
        Assert.Equal(trailerFile.Id, relatedFile.Id);
        Assert.Equal(trailer.Id, relatedFile.MediaItemId);
        Assert.Equal(trailer.Versions.Single().Id, relatedFile.VersionId);
        Assert.Equal(Koukei.Application.Models.MediaFileRole.Playable, relatedFile.Role);

        var seriesDetail = Assert.IsType<MediaItemDetail>(await scope.ServiceProvider
            .GetRequiredService<IMediaLibraryBus>()
            .GetDetailAsync(movieSeries.Id, cancellationToken));
        Assert.Equal(MediaDetailKind.MovieSeries, seriesDetail.DetailKind);
        Assert.Equal(MediaLibraryItemKind.Video, seriesDetail.Kind);
        Assert.Equal(MediaLibraryCategory.Movie, seriesDetail.Category);
    }

    [Fact]
    public async Task Similar_results_stay_in_library_exclude_the_same_hierarchy_and_rank_shared_metadata()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("media-similar-bus");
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
        var library = new MediaLibrary { Name = "Movies", ItemKind = MediaItemKind.Movie };
        var otherLibrary = new MediaLibrary { Name = "Elsewhere", ItemKind = MediaItemKind.Movie };
        var sharedLibrary = new MediaLibrary { Name = "Shared", ItemKind = MediaItemKind.Movie };
        var scienceFiction = new Genre { Name = "Science Fiction" };
        var space = new Tag { Name = "space" };
        var drama = new Tag { Name = "drama" };
        var tmdb = new Rating { Source = "TMDB" };
        var franchise = new MovieSeries { Name = "Signal Collection", LibraryMemberships = [new() { Library = library }] };
        var source = CreateSimilarMovie("Signal Return", 2020, library, scienceFiction, space, tmdb, 7);
        source.SetParentId(franchise.Id);
        var sibling = CreateSimilarMovie("Signal Return 2", 2021, library, scienceFiction, space, tmdb, 10);
        sibling.SetParentId(franchise.Id);
        var strongest = CreateSimilarMovie("Signal Horizon", 2021, library, scienceFiction, space, tmdb, 8);
        var weaker = CreateSimilarMovie("Signal Drift", 2019, library, scienceFiction, drama, tmdb, 10);
        var outside = CreateSimilarMovie("Signal Elsewhere", 2021, otherLibrary, scienceFiction, space, tmdb, 10);
        source.LibraryMemberships.Add(new() { Library = sharedLibrary, LibraryId = sharedLibrary.Id });
        strongest.LibraryMemberships.Add(new() { Library = sharedLibrary, LibraryId = sharedLibrary.Id });
        var sharedCandidate = CreateSimilarMovie("Distant signal", 1990, sharedLibrary, scienceFiction, drama, tmdb, 1);
        context.AddRange(sharedLibrary, sharedCandidate);
        context.AddRange(library, otherLibrary, franchise, source, sibling, strongest, weaker, outside);
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();

        var similar = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>()
            .GetSimilarAsync(source.Id, 50, cancellationToken);

        Assert.True(similar.Count <= 12);
        Assert.Equal(strongest.Id, similar[0].Id);
        Assert.Contains(similar, item => item.Id == weaker.Id);
        Assert.DoesNotContain(similar, item => item.Id == sibling.Id);
        Assert.DoesNotContain(similar, item => item.Id == outside.Id);
        Assert.Contains(similar, item => item.Id == sharedCandidate.Id);
        var sharedResult = Assert.Single(similar, item => item.Id == strongest.Id);
        Assert.Equal(new[] { library.Id, sharedLibrary.Id }.Order(), sharedResult.LibraryIds);
        Assert.Null(sharedResult.LibraryId);
        var detail = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(strongest.Id, cancellationToken);
        Assert.Equal(sharedResult.LibraryIds, detail!.LibraryIds);
        Assert.Null(detail.LibraryId);
    }

    private static Movie CreateSimilarMovie(
        string name,
        int year,
        MediaLibrary library,
        Genre genre,
        Tag tag,
        Rating ratingSource,
        float rating)
    {
        var movie = new Movie
        {
            Name = name,
            ProductionYear = year,
            LibraryMemberships = [new() { Library = library, LibraryId = library.Id }]
        };
        movie.Genres.Add(new ItemGenre { Genre = genre });
        movie.Tags.Add(new ItemTag { Tag = tag });
        movie.Ratings.Add(new ItemRating { Rating = ratingSource, Value = rating });
        return movie;
    }
}
