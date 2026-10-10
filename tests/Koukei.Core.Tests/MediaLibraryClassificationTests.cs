using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Audio.Radio;
using Koukei.Data.Entities.Video;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

using AudioItem = Koukei.Data.Entities.Audio.Audio;
using VideoItem = Koukei.Data.Entities.Video.Video;

namespace Koukei.Core.Tests;

public sealed class MediaLibraryClassificationTests
{
    private static readonly MediaItemKind[] AudioKinds =
    [
        MediaItemKind.Music,
        MediaItemKind.AudioBook,
        MediaItemKind.RadioEpisode,
        MediaItemKind.AudioRecording,
        MediaItemKind.Audio
    ];

    private static readonly MediaItemKind[] VideoKinds =
    [
        MediaItemKind.Movie,
        MediaItemKind.TvEpisode,
        MediaItemKind.MusicVideo,
        MediaItemKind.VideoRecording,
        MediaItemKind.Video
    ];

    [Fact]
    public async Task Family_queries_include_all_playable_subtypes_and_exclude_collections()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var playable = new MediaItem[]
        {
            new Music { Name = "Music" },
            new AudioBook { Name = "Audio book" },
            new RadioEpisode { Name = "Radio episode" },
            new AudioRecording { Name = "Audio recording" },
            new AudioItem { Name = "Other audio" },
            new Movie { Name = "Movie" },
            new TvEpisode { Name = "TV episode" },
            new MusicVideo { Name = "Music video" },
            new VideoRecording { Name = "Video recording" },
            new VideoItem { Name = "Other video" }
        };
        foreach (var item in playable)
        {
            var path = Path.GetFullPath($"classification-{item.Id:N}.media");
            var file = new MediaFile
            {
                
                Path = path,
                
                FileName = Path.GetFileName(path),
                Availability = MediaFileAvailability.Available
            };
            context.MediaFiles.Add(file);
            item.SetDefaultFileId(file.Id);
        }
        context.MediaItems.AddRange(playable);
        context.MediaItems.AddRange(
            new MusicAlbum { Name = "Album collection" },
            new AudioBookSeries { Name = "Audio book collection" },
            new Radio { Name = "Radio collection" },
            new MovieSeries { Name = "Movie collection" },
            new TvSeason { Name = "Season collection" },
            new TvSeries { Name = "Series collection" });
        await context.SaveChangesAsync();

        var service = new MediaLibraryService(context);
        var audio = await service.SearchAsync(new MediaLibraryQuery
        {
            Kinds = AudioKinds,
            Take = 100
        });
        var video = await service.SearchAsync(new MediaLibraryQuery
        {
            Kinds = VideoKinds,
            Take = 100
        });
        var audioPlayback = await service.GetPlaybackItemsAsync(new MediaLibraryQuery
        {
            Kinds = AudioKinds
        });
        var videoPlayback = await service.GetPlaybackItemsAsync(new MediaLibraryQuery
        {
            Kinds = VideoKinds
        });

        Assert.Equal(5, audio.TotalCount);
        Assert.Equal(AudioKinds.Order(), audio.Items.Select(item => item.Kind).Order());
        Assert.Equal(AudioKinds.Order(), audioPlayback.Select(item => item.Kind).Order());
        Assert.Equal(5, video.TotalCount);
        Assert.Equal(VideoKinds.Order(), video.Items.Select(item => item.Kind).Order());
        Assert.Equal(VideoKinds.Order(), videoPlayback.Select(item => item.Kind).Order());
    }

    [Fact]
    public async Task Kind_summaries_use_the_full_database_and_return_four_latest_thumbnails()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (var index = 0; index < 7; index++)
        {
            var music = new Music
            {
                Name = $"Track {index}",
                DateCreated = start.AddDays(index)
            };
            music.Images.Add(MediaArtworkTestData.Create($"thumb-{index}.jpg"));
            context.MusicTracks.Add(music);
        }

        context.AudioBooks.Add(new AudioBook { Name = "Book" });
        await context.SaveChangesAsync();

        var service = new MediaLibraryService(context);
        var page = await service.SearchAsync(new MediaLibraryQuery
        {
            Kinds = AudioKinds,
            Take = 1
        });
        var summaries = await service.GetKindSummariesAsync(AudioKinds, thumbnailLimit: 99);

        Assert.Equal(8, page.TotalCount);
        Assert.Single(page.Items);
        Assert.Equal(AudioKinds, summaries.Select(summary => summary.Kind));
        var musicSummary = summaries[0];
        Assert.Equal(7, musicSummary.ItemCount);
        Assert.Equal(
            new[] { "thumb-6.jpg", "thumb-5.jpg", "thumb-4.jpg", "thumb-3.jpg" }
                .Select(Path.GetFullPath),
            musicSummary.ThumbnailPaths);
        Assert.Equal(1, summaries[1].ItemCount);
        Assert.All(summaries.Skip(2), summary => Assert.Equal(0, summary.ItemCount));
    }

    [Fact]
    public async Task Reclassification_preserves_relations_and_clears_old_subtype_fields()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var album = new MusicAlbum { Name = "Album" };
        var track = new Music
        {
            Name = "Track",
            RelatedPeople = [new() { Person = new() { Name = "Artist" }, Role = RoleKind.Artist }],
            AlbumTitle = "Album",
            Membership =Koukei.Data.Entities.MediaMembership.Create(album.Id),
            ParentIndexNumber = 4,
            ReleaseDate = new DateOnly(2025, 1, 2),
            TrackNumber = 7
        }.WithMediaFile(Path.GetFullPath("reclassification.flac"));
        track.WithStream(new AudioStreamInfo
        {
            StreamIndex = 0,
            Codec = "flac",
            Duration = 120
        });
        var playlist = new Playlist { Name = "Favorites" };
        playlist.Items.Add(new PlaylistItem
        {
            Item = track,
            SortOrder = 0
        });
        context.AddRange(album, track, playlist);
        context.UserMediaStates.Add(new UserMediaState
        {
            Item = track,
            IsFavorite = true,
            PlayCount = 3
        });
        await context.SaveChangesAsync();

        var service = new MediaLibraryService(context);
        await ApplyCurrentAsync(service,
        [
            new MediaLibraryKindAssignment
            {
                ItemId = track.Id,
                Kind = MediaItemKind.AudioBook
            }
        ]);

        var reclassified = await context.AudioBooks
            .AsNoTracking()
            .SingleAsync(item => item.Id == track.Id);
        var retainedCredit = await context.ItemPeople.AsNoTracking().Include(x => x.Person).SingleAsync(x => x.ItemId == track.Id);
        Assert.Equal("Artist", retainedCredit.Person.Name);
        Assert.Equal(RoleKind.Artist, retainedCredit.Role);
        Assert.Equal(track.RelatedPeople.Single().Person.Id, retainedCredit.PersonId);
        Assert.Null(reclassified.AlbumTitle);
        Assert.Null((reclassified.Membership == null ? (Guid?)null : reclassified.Membership.ParentId));
        Assert.Null((reclassified.Ancestry == null ? (Guid?)null : reclassified.Ancestry.RootId));
        Assert.Null(reclassified.ParentIndexNumber);
        Assert.Single(await context.MediaStreams.AsNoTracking()
            .Where(stream => stream.MediaFile.VersionParts.Any(part => part.Version.ItemId == track.Id))
            .ToListAsync());
        Assert.Single(await context.PlaylistItems.AsNoTracking()
            .Where(item => item.ItemId == track.Id)
            .ToListAsync());
        var state = await context.UserMediaStates.AsNoTracking()
            .SingleAsync(item => item.ItemId == track.Id);
        Assert.True(state.IsFavorite);
        Assert.Equal(3, state.PlayCount);

        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = """
            SELECT "MusicReleaseDate", "TrackNumber"
            FROM "MediaItems"
            WHERE "Id" = $id
            """;
        var idParameter = command.CreateParameter();
        idParameter.ParameterName = "$id";
        idParameter.Value = track.Id;
        command.Parameters.Add(idParameter);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.True(await reader.IsDBNullAsync(0));
        Assert.True(await reader.IsDBNullAsync(1));
        await reader.DisposeAsync();
        Assert.False(await context.MediaMemberships.AnyAsync(edge => edge.ChildId == track.Id));
    }

    [Fact]
    public async Task Invalid_assignment_prevents_every_reclassification_in_the_batch()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var first = new Music { Name = "First" };
        var second = new Movie { Name = "Second" };
        context.AddRange(first, second);
        await context.SaveChangesAsync();

        var service = new MediaLibraryService(context);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyCurrentAsync(service,
        [
            new MediaLibraryKindAssignment
            {
                ItemId = first.Id,
                Kind = MediaItemKind.AudioBook
            },
            new MediaLibraryKindAssignment
            {
                ItemId = second.Id,
                Kind = MediaItemKind.Music
            }
        ]));

        context.ChangeTracker.Clear();
        Assert.True(await context.MusicTracks.AsNoTracking().AnyAsync(item => item.Id == first.Id));
        Assert.False(await context.AudioBooks.AsNoTracking().AnyAsync(item => item.Id == first.Id));
        Assert.True(await context.Movies.AsNoTracking().AnyAsync(item => item.Id == second.Id));
    }

    [Fact]
    public async Task Missing_assignment_target_prevents_valid_items_from_being_changed()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var item = new Music { Name = "Existing" };
        context.Add(item);
        await context.SaveChangesAsync();

        var service = new MediaLibraryService(context);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyCurrentAsync(service,
        [
            new MediaLibraryKindAssignment
            {
                ItemId = item.Id,
                Kind = MediaItemKind.AudioBook
            },
            new MediaLibraryKindAssignment
            {
                ItemId = Guid.NewGuid(),
                Kind = MediaItemKind.AudioBook
            }
        ]));

        context.ChangeTracker.Clear();
        Assert.True(await context.MusicTracks.AsNoTracking().AnyAsync(track => track.Id == item.Id));
        Assert.False(await context.AudioBooks.AsNoTracking().AnyAsync(book => book.Id == item.Id));
    }

    [Fact]
    public async Task Top_level_movie_browse_keeps_series_and_standalone_movies_but_hides_series_members()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var standalone = new Movie { Name = "A standalone movie", SortName = "A standalone movie" };
        var nonLatin = new Movie { Name = "电影", SortName = "电影" };
        var series = new MovieSeries { Name = "A movie series", SortName = "A movie series" };
        var featuredTag = new Tag { Name = "Featured" };
        standalone.Tags.Add(new ItemTag { Tag = featuredTag });
        series.Tags.Add(new ItemTag { Tag = featuredTag });
        nonLatin.Tags.Add(new ItemTag { Tag = new Tag { Name = "International" } });
        var member = new Movie
        {
            Name = "A series member",
            SortName = "A series member",
            Membership =Koukei.Data.Entities.MediaMembership.Create(series.Id)        };
        context.AddRange(standalone, nonLatin, series, member);
        context.UserMediaStates.Add(new UserMediaState { Item = standalone, IsFavorite = true });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var service = new MediaLibraryService(context);
        var topLevel = await service.SearchAsync(new MediaLibraryQuery
        {
            Kinds = [MediaItemKind.Movie, MediaItemKind.MovieSeries],
            TopLevelOnly = true,
            SortField = MediaLibrarySortField.SortName,
            SortDirection = SortDirection.Ascending,
            Take = 50
        });
        var favorites = await service.SearchAsync(new MediaLibraryQuery
        {
            Kinds = [MediaItemKind.Movie, MediaItemKind.MovieSeries],
            TopLevelOnly = true,
            OnlyFavorite = true,
            Take = 50
        });
        var nonLatinInitial = await service.SearchAsync(new MediaLibraryQuery
        {
            Kinds = [MediaItemKind.Movie, MediaItemKind.MovieSeries],
            TopLevelOnly = true,
            NameInitial = "#",
            Take = 50
        });
        var featured = await service.SearchAsync(new MediaLibraryQuery
        {
            Kinds = [MediaItemKind.Movie, MediaItemKind.MovieSeries],
            TopLevelOnly = true,
            TagName = "Featured",
            Take = 50
        });
        var taggedWithEither = await service.SearchAsync(new MediaLibraryQuery
        {
            Kinds = [MediaItemKind.Movie, MediaItemKind.MovieSeries],
            TopLevelOnly = true,
            TagNames = ["Featured", "International"],
            Take = 50
        });
        var tagFacets = await service.GetTagFacetsAsync(new MediaLibraryQuery
        {
            Kinds = [MediaItemKind.Movie, MediaItemKind.MovieSeries],
            TopLevelOnly = true
        });

        Assert.Equal(new[] { standalone.Id, series.Id, nonLatin.Id }.Order(), topLevel.Items.Select(item => item.Id).Order());
        Assert.DoesNotContain(topLevel.Items, item => item.Id == member.Id);
        Assert.Equal(standalone.Id, Assert.Single(favorites.Items).Id);
        Assert.Equal(nonLatin.Id, Assert.Single(nonLatinInitial.Items).Id);
        Assert.Equal(new[] { standalone.Id, series.Id }.Order(), featured.Items.Select(item => item.Id).Order());
        Assert.Equal(
            new[] { standalone.Id, series.Id, nonLatin.Id }.Order(),
            taggedWithEither.Items.Select(item => item.Id).Order());
        Assert.Equal(
            [("Featured", 2), ("International", 1)],
            tagFacets.Select(facet => (facet.Name, facet.Count)));
    }
    private static async Task ApplyCurrentAsync(MediaLibraryService service, IReadOnlyList<MediaLibraryKindAssignment> assignments)
    {
        var revisions = await service.ReadReclassificationRevisionsAsync(assignments.Select(item => item.ItemId).ToArray());
        await service.ReclassifyAsync(assignments, revisions);
    }
}
