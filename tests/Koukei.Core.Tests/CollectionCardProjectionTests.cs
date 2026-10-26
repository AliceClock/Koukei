using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class CollectionCardProjectionTests
{
    [Fact]
    public async Task Ordinary_cards_project_all_data_without_materializing_any_database_entities()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("ordinary-projection.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        var observer = new EntityObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(SqliteTestDatabase.CreateConnectionString(path)).EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        var file = new MediaFile { Path = temp.GetPath("movie.mkv"),
            MediaStreams = [new VideoStreamInfo { Width = 1920, Height = 1080, Codec = "h264" }] };
        file.AttachmentLinks.Add(new() { Role = MediaFileRole.Subtitle,
            AttachmentFile = new() { Path = temp.GetPath("movie.srt") } });
        var movie = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Projection",
            Membership = MediaMembership.ForParent(new Koukei.Data.Entities.Video.Movie.MovieSeries { Name = "Series" }),
            Versions = [MediaVersion.ForFile(file.Id)], RelatedPeople = [new() { Person = new() { Name = "Artist" }, Role = RoleKind.Artist }],
            LibraryMemberships = [new() { Library = new() { Name = "Library" } }] };
        movie.Images.Add(new() { ImageType = LinkedImageType.Thumb, MediaFile = new() { Path = temp.GetPath("thumb.jpg") } });
        movie.Artwork.Add(new() { ImageType = LinkedImageType.Primary, Asset = new()
            { ContentHash = new string('a', 64), RelativePath = "Images/cover.png", ContentType = "image/png", FileSize = 10 } });
        db.Add(file); db.Add(movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); observer.AllMaterialized = 0;
        var card = Assert.Single((await new MediaLibraryService(db).SearchAsync(new() { Kind = MediaItemKind.Movie })).Items);
        Assert.Equal("Artist", card.Artist);
        Assert.Single(card.Artwork); Assert.Single(card.LibraryIds);
        Assert.Equal(1920, Assert.Single(card.PrimaryFile!.Streams).Width);
        Assert.Single(card.PrimaryFile.Attachments);
        Assert.Equal("Series", card.RootAncestorName);
        Assert.NotNull(card.DerivedThumbnailPath);
        Assert.True(observer.AllMaterialized == 0, string.Join(", ", observer.MaterializedTypes));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Summary_preserves_selected_artwork_without_materializing_media_or_asset_entities()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("projection.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        var observer = new EntityObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(SqliteTestDatabase.CreateConnectionString(path)).EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        var album = new MusicAlbum { Name = "Album", Overview = "Overview", ProductionYear = 2024 };
        album.Versions.Add(new MediaVersion { MediaClass = MediaType.Audio, Name = "Not needed by collection details", IsDefault = true });
        foreach (var type in new[] { LinkedImageType.Primary, LinkedImageType.Thumb, LinkedImageType.Backdrop, LinkedImageType.Banner })
            for (var index = 0; index < 2; index++)
            {
                var hash = ((int)type * 2 + index + 1).ToString("x64");
                album.Artwork.Add(new() { ImageType = type, ImageIndex = index, IsUserSelected = index == 1,
                    Asset = new() { ContentHash = hash, RelativePath = $"Images/{hash}.png", ContentType = "image/png", FileSize = 10 } });
            }
        db.Add(album); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaCollectionService(db);
        var detail = await service.GetAsync(album.Id);
        Assert.Equal(0, observer.VersionMaterialized);
        observer.Materialized = 0;
        var summary = Assert.Single((await service.SearchAsync(new() { Kind = MediaItemKind.MusicAlbum })).Items);
        Assert.NotNull(detail);
        Assert.Equal(detail.ThumbnailPaths, summary.ThumbnailPaths);
        Assert.Equal(detail.PosterPath, summary.PosterPath);
        Assert.Equal(detail.BackdropPath, summary.BackdropPath);
        Assert.Equal(detail.BannerPath, summary.BannerPath);
        Assert.Equal(detail.Overview, summary.Overview);
        Assert.Equal(detail.ProductionYear, summary.ProductionYear);
        Assert.Equal(0, observer.Materialized);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    private sealed class EntityObserver : IMaterializationInterceptor
    {
        public int Materialized;
        public int VersionMaterialized;
        public int AllMaterialized;
        public List<string> MaterializedTypes = [];
        public object InitializedInstance(MaterializationInterceptionData data, object entity)
        {
            AllMaterialized++;
            MaterializedTypes.Add(entity.GetType().FullName!);
            if (entity is MediaVersion or VersionPart or UserMediaVersionState) VersionMaterialized++;
            if (entity is MediaItem or MediaFile or ArtworkAsset or MediaArtwork or LinkedImage or Person)
                Materialized++;
            return entity;
        }
    }
}
