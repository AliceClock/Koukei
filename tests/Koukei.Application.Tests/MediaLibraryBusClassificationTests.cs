using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Application.Tests;

public sealed class MediaLibraryBusClassificationTests
{
    private static readonly MediaLibraryCategory[] AudioCategories =
    [
        MediaLibraryCategory.Music,
        MediaLibraryCategory.AudioBook,
        MediaLibraryCategory.RadioEpisode,
        MediaLibraryCategory.AudioRecording,
        MediaLibraryCategory.OtherAudio
    ];

    private static readonly MediaLibraryCategory[] VideoCategories =
    [
        MediaLibraryCategory.Movie,
        MediaLibraryCategory.TvEpisode,
        MediaLibraryCategory.MusicVideo,
        MediaLibraryCategory.VideoRecording,
        MediaLibraryCategory.OtherVideo
    ];

    [Fact]
    public async Task Tag_and_style_facets_round_trip_through_movie_and_collection_bus_contracts()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("bus-tag-facets");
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
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var collections = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
        var movie = await files.ImportFileFixtureAsync(
            CreateItem(directory.Path, MediaLibraryCategory.Movie),
            cancellationToken: cancellationToken);
        var series = await collections.CreateAsync(
            MediaCollectionKind.TvSeries,
            "Tagged series",
            cancellationToken: cancellationToken);

        var context = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var taggedItemIds = await context.MediaItems
            .Where(item => item.Id == movie.Id || item.Id == series.Id)
            .Select(item => item.Id)
            .ToListAsync(cancellationToken);
        var featured = new Tag { Name = "Featured" };
        var drama = new Genre { Name = "Drama" };
        context.Tags.Add(featured);
        context.Genres.Add(drama);
        await context.SaveChangesAsync(cancellationToken);
        context.ItemTags.AddRange(taggedItemIds.Select(itemId => new ItemTag
        {
            ItemId = itemId,
            TagId = featured.Id
        }));
        context.ItemGenres.AddRange(taggedItemIds.Select(itemId => new ItemGenre
        {
            ItemId = itemId,
            GenreId = drama.Id
        }));
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();

        var movieFacets = await library.GetTagFacetsAsync(new MediaLibraryQuery
        {
            Category = MediaLibraryCategory.Movie,
            TopLevelOnly = true
        }, cancellationToken);
        var taggedMovies = await library.SearchAsync(new MediaLibraryQuery
        {
            Category = MediaLibraryCategory.Movie,
            TopLevelOnly = true,
            TagNames = [" Featured ", "Missing"],
            Take = 20
        }, cancellationToken);
        var seriesFacets = await collections.GetTagFacetsAsync(new MediaCollectionQuery
        {
            Kind = MediaCollectionKind.TvSeries
        }, cancellationToken);
        var taggedSeries = await collections.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaCollectionKind.TvSeries,
            TagNames = [" Featured ", "Missing"],
            Take = 20
        }, cancellationToken);
        var movieStyles = await library.GetGenreFacetsAsync(new MediaLibraryQuery
        {
            Category = MediaLibraryCategory.Movie,
            TopLevelOnly = true
        }, cancellationToken);
        var styledMovies = await library.SearchAsync(new MediaLibraryQuery
        {
            Category = MediaLibraryCategory.Movie,
            TopLevelOnly = true,
            GenreName = "Drama",
            Take = 20
        }, cancellationToken);
        var seriesStyles = await collections.GetGenreFacetsAsync(new MediaCollectionQuery
        {
            Kind = MediaCollectionKind.TvSeries
        }, cancellationToken);
        var styledSeries = await collections.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaCollectionKind.TvSeries,
            GenreName = "Drama",
            Take = 20
        }, cancellationToken);

        Assert.Equal(("Featured", 1), movieFacets.Select(facet => (facet.Name, facet.Count)).Single());
        Assert.Equal(movie.Id, Assert.Single(taggedMovies.Items).Id);
        Assert.Equal(("Featured", 1), seriesFacets.Select(facet => (facet.Name, facet.Count)).Single());
        Assert.Equal(series.Id, Assert.Single(taggedSeries.Items).Id);
        Assert.Equal(("Drama", 1), movieStyles.Select(facet => (facet.Name, facet.Count)).Single());
        Assert.Equal(movie.Id, Assert.Single(styledMovies.Items).Id);
        Assert.Equal(("Drama", 1), seriesStyles.Select(facet => (facet.Name, facet.Count)).Single());
        Assert.Equal(series.Id, Assert.Single(styledSeries.Items).Id);
    }

    [Fact]
    public async Task Import_query_summary_and_playback_round_trip_all_playable_categories()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("bus-classification");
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
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var categories = AudioCategories.Concat(VideoCategories).ToArray();
        var imported = await files.ImportFilesFixtureAsync(categories
            .Select(category => CreateItem(directory.Path, category))
            .ToArray(),
            cancellationToken);

        Assert.Equal(categories.Length, imported.AddedItems.Count);
        Assert.Equal(
            categories.Order(),
            imported.AddedItems.Select(item => item.Category).Order());

        var context = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var importedIds = imported.AddedItems.Select(item => item.Id).ToArray();
        var persistedKinds = await context.MediaItems
            .AsNoTracking()
            .Where(item => importedIds.Contains(item.Id))
            .Select(item => new
            {
                item.Id,
                Kind = EF.Property<MediaItemKind>(item, "ItemKind")
            })
            .ToDictionaryAsync(item => item.Id, item => item.Kind, cancellationToken);
        foreach (var item in imported.AddedItems)
        {
            Assert.Equal(ToMediaItemKind(item.Category), persistedKinds[item.Id]);
        }
        var importedFiles = await context.MediaFiles
            .AsNoTracking()
            .Where(file => file.VersionParts.Any(part => importedIds.Contains(part.Version.ItemId)))
            .ToListAsync(cancellationToken);
        Assert.Equal(categories.Length, importedFiles.Count);
        Assert.All(importedFiles, file =>
        {
            Assert.Equal(Koukei.Data.Enums.MediaFileProbeStatus.Succeeded, file.ProbeStatus);

        });

        context.MovieSeries.Add(new Koukei.Data.Entities.Video.Movie.MovieSeries
        {
            Name = "Example movie series",
            SortName = "Example movie series"
        });
        context.TvSeries.Add(new Koukei.Data.Entities.Video.TV.TvSeries
        {
            Name = "Example television series",
            SortName = "Example television series"
        });
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();

        var audio = await library.SearchAsync(
            new MediaLibraryQuery
            {
                Kind = MediaLibraryItemKind.Audio,
                Take = 100
            },
            cancellationToken);
        var video = await library.SearchAsync(
            new MediaLibraryQuery
            {
                Kind = MediaLibraryItemKind.Video,
                Take = 100
            },
            cancellationToken);
        Assert.Equal(AudioCategories.Order(), audio.Items.Select(item => item.Category).Order());
        Assert.Equal(VideoCategories.Order(), video.Items.Select(item => item.Category).Order());

        var movie = await library.SearchAsync(
            new MediaLibraryQuery
            {
                Kind = MediaLibraryItemKind.Video,
                Category = MediaLibraryCategory.Movie,
                Take = 100
            },
            cancellationToken);
        Assert.Equal(2, movie.TotalCount);
        Assert.All(movie.Items, item =>
        {
            Assert.Equal(MediaLibraryItemKind.Video, item.Kind);
            Assert.Equal(MediaLibraryCategory.Movie, item.Category);
        });

        var television = await library.SearchAsync(
            new MediaLibraryQuery
            {
                Kind = MediaLibraryItemKind.Video,
                Category = MediaLibraryCategory.TvEpisode,
                Take = 100
            },
            cancellationToken);
        Assert.Equal(2, television.TotalCount);
        Assert.All(television.Items, item =>
        {
            Assert.Equal(MediaLibraryItemKind.Video, item.Kind);
            Assert.Equal(MediaLibraryCategory.TvEpisode, item.Category);
        });

        var audioSummaries = await library.GetCategorySummariesAsync(
            MediaLibraryItemKind.Audio,
            cancellationToken);
        var videoSummaries = await library.GetCategorySummariesAsync(
            MediaLibraryItemKind.Video,
            cancellationToken);
        Assert.Equal(AudioCategories, audioSummaries.Select(summary => summary.Category));
        Assert.Equal(VideoCategories, videoSummaries.Select(summary => summary.Category));
        Assert.All(audioSummaries, summary => Assert.Equal(1, summary.ItemCount));
        Assert.Equal(
            2,
            Assert.Single(videoSummaries, summary =>
                summary.Category == MediaLibraryCategory.Movie).ItemCount);
        Assert.All(
            videoSummaries.Where(summary => summary.Category != MediaLibraryCategory.Movie),
            summary => Assert.Equal(
                summary.Category == MediaLibraryCategory.TvEpisode ? 2 : 1,
                summary.ItemCount));

        var audioPlayback = await library.GetPlaybackItemsAsync(
            new MediaLibraryPlaybackQuery
            {
                Kind = MediaLibraryItemKind.Audio
            },
            cancellationToken);
        var videoPlayback = await library.GetPlaybackItemsAsync(
            new MediaLibraryPlaybackQuery
            {
                Kind = MediaLibraryItemKind.Video
            },
            cancellationToken);
        Assert.Equal(5, audioPlayback.Count);
        Assert.All(audioPlayback, item => Assert.Equal(MediaLibraryItemKind.Audio, item.Kind));
        Assert.Equal(5, videoPlayback.Count);
        Assert.All(videoPlayback, item => Assert.Equal(MediaLibraryItemKind.Video, item.Kind));
    }

    [Fact]
    public async Task Read_models_round_trip_all_attachments_instead_of_one_linked_path()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("bus-attachments");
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
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var playlists = scope.ServiceProvider.GetRequiredService<IPlaylistBus>();
        var mediaPath = Path.Combine(directory.Path, "movie.mkv");
        var subtitlePath = Path.Combine(directory.Path, "movie.zh-CN.srt");
        var metadataPath = Path.Combine(directory.Path, "movie.nfo");
        var imported = await files.ImportFileFixtureAsync(MediaImportRequestFactory.Create(
            "Movie",
            mediaPath,
            MediaLibraryItemKind.Video,
            MediaLibraryCategory.Movie,
            attachments:
            [
                new MediaAttachmentFileProbeResult
                {
                    Path = subtitlePath,
                    Role = Koukei.Application.Models.MediaFileRole.Subtitle
                },
                new MediaAttachmentFileProbeResult
                {
                    Path = metadataPath,
                    Role = Koukei.Application.Models.MediaFileRole.Metadata
                }
            ]), cancellationToken: cancellationToken);

        Assert.Equal([metadataPath, subtitlePath], imported.Attachments.Select(item => item.Path).Order());
        var playback = Assert.Single(await files.GetPlaybackItemsByPathsAsync(
            [mediaPath],
            cancellationToken));
        Assert.Equal([metadataPath, subtitlePath], playback.Attachments.Select(item => item.Path).Order());

        var searchItem = Assert.Single((await library.SearchAsync(new MediaLibraryQuery
        {
            Category = MediaLibraryCategory.Movie,
            Take = 10
        }, cancellationToken)).Items);
        Assert.Equal([metadataPath, subtitlePath], searchItem.Attachments.Select(item => item.Path).Order());

        var playlist = await playlists.CreateAsync("Attachments", cancellationToken: cancellationToken);
        await playlists.AddItemsAsync(playlist.Id, [imported.Id], playlist.Revision, cancellationToken);
        var playlistItem = Assert.Single((await playlists.GetAsync(playlist.Id, cancellationToken))!.Items);
        Assert.Equal([metadataPath, subtitlePath], playlistItem.Attachments.Select(item => item.Path).Order());
    }

    [Theory]
    [InlineData(MediaLibraryItemKind.Audio, MediaLibraryCategory.Movie)]
    [InlineData(MediaLibraryItemKind.Video, MediaLibraryCategory.Music)]
    [InlineData(MediaLibraryItemKind.Audio, MediaLibraryCategory.Unknown)]
    public async Task Import_rejects_unknown_and_cross_family_categories(
        MediaLibraryItemKind family,
        MediaLibraryCategory category)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("bus-category-validation");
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
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var item = MediaImportRequestFactory.Create(
            "Invalid",
            Path.Combine(directory.Path, "invalid.media"),
            family,
            category);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => files.ImportFileFixtureAsync(
            item,
            cancellationToken: cancellationToken));
        var page = await library.SearchAsync(
            new MediaLibraryQuery
            {
                Kind = family,
                Take = 10
            },
            cancellationToken);
        Assert.Equal(0, page.TotalCount);
    }

    [Fact]
    public async Task Reclassify_batch_with_unknown_category_writes_nothing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("bus-reclassify-unknown");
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
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var imported = await files.ImportFilesFixtureAsync(
        [
            MediaImportRequestFactory.Create(
                "First", Path.Combine(directory.Path, "first.media"),
                MediaLibraryItemKind.Audio, MediaLibraryCategory.Music),
            MediaImportRequestFactory.Create(
                "Second", Path.Combine(directory.Path, "second.media"),
                MediaLibraryItemKind.Audio, MediaLibraryCategory.Music)
        ], cancellationToken);
        var firstId = imported.AddedItems[0].Id;
        var secondId = imported.AddedItems[1].Id;

        var context = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var firstTrack = await context.MusicTracks.SingleAsync(
            item => item.Id == firstId,
            cancellationToken);
        firstTrack.TrackNumber = 7;
        firstTrack.ReleaseDate = new DateOnly(2026, 1, 2);
        await context.SaveChangesAsync(cancellationToken);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => library.ReclassifyAsync(
        [
            new MediaCategoryAssignment
            {
                ItemId = firstId,
                Category = MediaLibraryCategory.AudioBook
            },
            new MediaCategoryAssignment
            {
                ItemId = secondId,
                Category = MediaLibraryCategory.Unknown
            }
        ], new Dictionary<Guid, long>(), cancellationToken));

        context.ChangeTracker.Clear();
        var persisted = await context.MediaItems
            .AsNoTracking()
            .Where(item => item.Id == firstId || item.Id == secondId)
            .Select(item => new
            {
                item.Id,
                Kind = EF.Property<MediaItemKind>(item, "ItemKind")
            })
            .ToDictionaryAsync(item => item.Id, item => item.Kind, cancellationToken);
        Assert.Equal(MediaItemKind.Music, persisted[firstId]);
        Assert.Equal(MediaItemKind.Music, persisted[secondId]);

        var unchangedFirst = await context.MusicTracks
            .AsNoTracking()
            .SingleAsync(item => item.Id == firstId, cancellationToken);
        Assert.Equal(7, unchangedFirst.TrackNumber);
        Assert.Equal(new DateOnly(2026, 1, 2), unchangedFirst.ReleaseDate);
    }

    private static MediaImportRequest CreateItem(
        string directory,
        MediaLibraryCategory category)
    {
        var family = category is
            MediaLibraryCategory.Music or
            MediaLibraryCategory.AudioBook or
            MediaLibraryCategory.RadioEpisode or
            MediaLibraryCategory.AudioRecording or
            MediaLibraryCategory.OtherAudio
                ? MediaLibraryItemKind.Audio
                : MediaLibraryItemKind.Video;
        return MediaImportRequestFactory.Create(
            category.ToString(),
            Path.Combine(directory, $"{category}.media"),
            family,
            category);
    }

    private static MediaItemKind ToMediaItemKind(MediaLibraryCategory category) => category switch
    {
        MediaLibraryCategory.Music => MediaItemKind.Music,
        MediaLibraryCategory.AudioBook => MediaItemKind.AudioBook,
        MediaLibraryCategory.RadioEpisode => MediaItemKind.RadioEpisode,
        MediaLibraryCategory.AudioRecording => MediaItemKind.AudioRecording,
        MediaLibraryCategory.OtherAudio => MediaItemKind.Audio,
        MediaLibraryCategory.Movie => MediaItemKind.Movie,
        MediaLibraryCategory.TvEpisode => MediaItemKind.TvEpisode,
        MediaLibraryCategory.MusicVideo => MediaItemKind.MusicVideo,
        MediaLibraryCategory.VideoRecording => MediaItemKind.VideoRecording,
        MediaLibraryCategory.OtherVideo => MediaItemKind.Video,
        _ => MediaItemKind.Unknown
    };
}
