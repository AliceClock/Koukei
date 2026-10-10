using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Audio.Radio;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Services;

namespace Koukei.Core.Tests;

public sealed class CollectionMemberOrderingTests
{
    [Theory]
    [InlineData(MediaItemKind.MusicAlbum)]
    [InlineData(MediaItemKind.AudioBookSeries)]
    [InlineData(MediaItemKind.Radio)]
    [InlineData(MediaItemKind.MovieSeries)]
    [InlineData(MediaItemKind.TvSeries)]
    [InlineData(MediaItemKind.TvSeason)]
    public async Task Semantic_keys_preserve_unknown_values_dates_and_identity_across_single_item_pages(MediaItemKind kind)
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("order.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        MediaItem collection = kind switch
        {
            MediaItemKind.MusicAlbum => new MusicAlbum(),
            MediaItemKind.AudioBookSeries => new AudioBookSeries(),
            MediaItemKind.Radio => new Radio(),
            MediaItemKind.MovieSeries => new MovieSeries(),
            MediaItemKind.TvSeries => new TvSeries(),
            _ => new TvSeason { Membership = MediaMembership.ForParent(new TvSeries { Name = "Series" }) }
        };
        collection.Name = "Collection";
        var instant = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset?[] times = [instant, null, instant.AddYears(-4), instant.ToOffset(TimeSpan.FromHours(-5))];
        int?[] numbers = [2, null, 1, 2];
        var items = new List<MediaItem>();
        for (var i = 0; i < 4; i++)
        {
            MediaItem item = kind switch
            {
                MediaItemKind.MusicAlbum => new Music { ParentIndexNumber = i == 3 ? 2 : i == 1 ? null : 1,
                    TrackNumber = i == 3 ? 1 : numbers[i] },
                MediaItemKind.AudioBookSeries => new AudioBook { VolumeNumber = numbers[i] },
                MediaItemKind.Radio => new RadioEpisode { SeasonNumber = 1, EpisodeNumber = 1, AirDate = times[i] },
                MediaItemKind.MovieSeries => new Movie { PremiereDate = i == 1 ? null : new DateOnly(i == 2 ? 2020 : 2024, 1, 1) },
                _ => new TvEpisode { ParentIndexNumber = 1, IndexNumber = 1, PremiereDate = times[i] }
            };
            item.Id = Guid.Parse($"00000000-0000-0000-0000-{i + 1:D12}");
            item.Name = "Same name";
            item.Membership = MediaMembership.ForParent(collection);
            items.Add(item);
        }
        db.AddRange(items.AsEnumerable().Reverse()); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        int[] order = kind switch
        {
            MediaItemKind.MusicAlbum => [2, 0, 1, 3],
            MediaItemKind.AudioBookSeries or MediaItemKind.MovieSeries => [2, 0, 3, 1],
            _ => [1, 2, 0, 3]
        };
        var expected = order.Select(index => items[index].Id).ToArray();
        var service = new MediaCollectionService(db);
        Assert.Equal(expected, (await service.GetItemsAsync(new() { CollectionId = collection.Id })).Items.Select(item => item.Id));
        string? cursor = null;
        foreach (var id in expected)
        {
            var page = await service.GetItemsAsync(new() { CollectionId = collection.Id, Cursor = cursor, Take = 1 });
            Assert.Equal(id, Assert.Single(page.Items).Id);
            cursor = page.NextCursor;
        }
        Assert.Null(cursor);
        Assert.Empty(db.ChangeTracker.Entries());
    }
}
