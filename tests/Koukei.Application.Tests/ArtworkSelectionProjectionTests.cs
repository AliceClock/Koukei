using Koukei.Application.Services;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;

namespace Koukei.Application.Tests;

public sealed class ArtworkSelectionProjectionTests
{
    [Fact]
    public void Card_mapping_prefers_manual_artwork_then_order_and_identity()
    {
        var movie = new Movie { Name = "Selection" };
        foreach (var type in new[] { LinkedImageType.Primary, LinkedImageType.Thumb, LinkedImageType.Backdrop, LinkedImageType.Banner })
        {
            movie.Artwork.Add(new() { ImageType = type, ImageIndex = 0,
                Asset = new() { Path = $"automatic-{type}.png" } });
            movie.Artwork.Add(new() { ImageType = type, ImageIndex = 2, IsUserSelected = true,
                Asset = new() { Path = $"later-{type}.png" } });
            movie.Artwork.Add(new() { ImageType = type, ImageIndex = 1, IsUserSelected = true,
                Asset = new() { Path = $"selected-{type}.png" } });
        }
        var card = MediaBusMapper.ToBusItem(movie, null);
        Assert.Equal("selected-Primary.png", card.PosterPath);
        Assert.Equal("selected-Thumb.png", card.ThumbnailPath);
        Assert.Equal("selected-Backdrop.png", card.BackdropPath);
        Assert.Equal("selected-Banner.png", card.BannerPath);
        foreach (var type in new[] { LinkedImageType.Primary, LinkedImageType.Thumb, LinkedImageType.Backdrop, LinkedImageType.Banner })
            Assert.Equal(movie.GetArtworkPath(type), MediaBusMapper.FindImagePath(movie.Artwork, type));
    }
}
