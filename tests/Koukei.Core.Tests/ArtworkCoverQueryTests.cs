using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class ArtworkCoverQueryTests
{
    [Fact]
    public async Task Collages_prefer_assets_deduplicate_before_limiting_and_resolve_again_after_restore()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("original/library.db");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var series = new MovieSeries { Name = "Collection" };
        var playlist = new Playlist { Name = "Playlist" };
        var assets = Enumerable.Range(0, 8).Select(index => new ArtworkAsset
        {
            ContentHash = index.ToString("x64"), RelativePath = $"Images/{index}.png",
            ContentType = "image/png", FileSize = 1
        }).ToArray();
        var date = DateTimeOffset.UtcNow;
        for (var index = 0; index < 8; index++)
        {
            var movie = new Movie
            {
                Name = $"Movie {index}", DateCreated = date.AddMinutes(-index),
                Membership = MediaMembership.ForParent(series)
            };
            movie.Artwork.Add(new MediaArtwork { Asset = assets[index == 1 ? 0 : index] });
            movie.Images.Add(MediaArtworkTestData.Create(temp.GetPath($"derived-{index}.png")));
            playlist.Items.Add(new PlaylistItem { Item = movie, SortOrder = index });
        }
        db.Add(playlist);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var expectedRelative = new[] { "Images/0.png", "Images/2.png", "Images/3.png", "Images/4.png" };
        var expected = expectedRelative.Select(new ArtworkAssetStore(db).ResolvePath).ToArray();
        Assert.Equal(expected, (await new PlaylistService(db).ListAsync()).Single().ThumbnailPaths);
        Assert.Equal(expected, (await new MediaLibraryService(db).GetKindSummariesAsync([MediaItemKind.Movie], 99)).Single().ThumbnailPaths);
        Assert.Equal(expected, (await new MediaCollectionService(db).GetAsync(series.Id))!.ThumbnailPaths);
        Assert.Empty((await new MediaLibraryService(db).GetKindSummariesAsync([MediaItemKind.Movie], 0)).Single().ThumbnailPaths);
        Assert.Equal(expected.Take(1), (await new MediaLibraryService(db).GetKindSummariesAsync([MediaItemKind.Movie], 1)).Single().ThumbnailPaths);
        // Missing files do not erase the selected asset or silently substitute a derived image.
        Assert.All(expected, file => Assert.False(File.Exists(file)));

        var restoredPath = temp.GetPath("restored/library.db");
        Directory.CreateDirectory(Path.GetDirectoryName(restoredPath)!);
        await db.Database.OpenConnectionAsync();
        await using (var target = new SqliteConnection($"Data Source={restoredPath}"))
        {
            await target.OpenAsync();
            ((SqliteConnection)db.Database.GetDbConnection()).BackupDatabase(target);
        }
        await using var restored = SqliteTestDatabase.CreateContext(restoredPath);
        var restoredExpected = expectedRelative.Select(new ArtworkAssetStore(restored).ResolvePath).ToArray();
        Assert.Equal(restoredExpected, (await new PlaylistService(restored).ListAsync()).Single().ThumbnailPaths);
        Assert.DoesNotContain(restoredExpected[0], expected);
    }

    [Fact]
    public async Task Categories_exclude_unavailable_items_and_keep_derived_fallback()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("library.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var visible = new Movie { Name = "Visible" };
        visible.Images.Add(MediaArtworkTestData.Create(temp.GetPath("derived.png")));
        var excluded = new Movie { Name = "Excluded", DateCreated = DateTimeOffset.UtcNow.AddHours(1) };
        var file = new MediaFile
        {
            Path = temp.GetPath("excluded.mp4"), 
            Availability = MediaFileAvailability.Excluded
        };
        excluded.Versions.Add(MediaVersion.ForFile(file.Id));
        excluded.Artwork.Add(new MediaArtwork { Asset = new ArtworkAsset
        {
            ContentHash = new string('a', 64), RelativePath = "Images/excluded.png",
            ContentType = "image/png", FileSize = 1
        } });
        db.AddRange(visible, excluded, file);
        await db.SaveChangesAsync();
        var summary = (await new MediaLibraryService(db).GetKindSummariesAsync([MediaItemKind.Movie])).Single();
        Assert.Equal(1, summary.ItemCount);
        Assert.Equal(new[] { temp.GetPath("derived.png") }, summary.ThumbnailPaths);
    }
}
