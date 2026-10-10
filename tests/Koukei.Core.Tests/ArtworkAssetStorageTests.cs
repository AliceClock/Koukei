using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Core.Tests;

public sealed class ArtworkAssetStorageTests
{
    [Theory]
    [InlineData("20260927060726_VersionOnlyPlaybackPosition", 0)]
    [InlineData("20260927065251_PersistentArtworkAssets", 1)]
    [InlineData("20260927070638_CreditArtworkRelationships", 1)]
    [InlineData("20260927071756_MediaArtworkRelationships", 1)]
    [InlineData("20260927075230_ArtworkReferenceLifecycle", 1)]
    public async Task Previous_image_schema_requires_rebuild_and_retains_old_references(string migration, int assetTables)
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("previous.db");
        await using var db = SqliteTestDatabase.CreateContext(path);
        await LegacyDatabaseFixture.CreateAsync(db, migration,
            "CREATE TABLE MediaFiles (Id TEXT PRIMARY KEY, Path TEXT); CREATE TABLE LinkedImages (Id TEXT PRIMARY KEY, MediaFileId TEXT REFERENCES MediaFiles(Id));" +
            (assetTables == 1 ? "CREATE TABLE ArtworkAssets (Id TEXT PRIMARY KEY);" : ""));
        var imageId = Guid.NewGuid(); var fileId = Guid.NewGuid(); var imagePath = temp.GetPath("original.png");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO MediaFiles VALUES ({fileId}, {imagePath})");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO LinkedImages VALUES ({imageId}, {fileId})");
        var history = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
        await Assert.ThrowsAsync<Koukei.Data.DatabaseRebuildRequiredException>(() =>
            SqliteTestDatabase.EnsureReadyAsync(path));
        Assert.Equal(history, (await db.Database.GetAppliedMigrationsAsync()).ToArray());
        Assert.Equal(imageId, await db.Database.SqlQueryRaw<Guid>("SELECT Id AS Value FROM LinkedImages").SingleAsync());
        Assert.Equal(fileId, await db.Database.SqlQueryRaw<Guid>("SELECT MediaFileId AS Value FROM LinkedImages").SingleAsync());
        Assert.Equal(assetTables, await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS Value FROM sqlite_master WHERE type='table' AND name='ArtworkAssets'").SingleAsync());
    }

    [Fact]
    public async Task Prepared_assets_use_relative_paths_and_reuse_bytes_without_committing_the_draft()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("prepare.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var store = new Koukei.Data.Services.ArtworkAssetStore(db);
        var image = store.ResolvePath("Images/cover.png");
        Directory.CreateDirectory(Path.GetDirectoryName(image)!);
        await File.WriteAllBytesAsync(image, [137, 80, 78, 71, 13, 10, 26, 10]);
        using var prepared = await store.PrepareAsync(image, "image/png", null, null);
        Assert.Equal("Images/cover.png", prepared.RelativePath);
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.PrepareAsync(image, "image/png", null, null));
            var first = await store.ResolveAsync(prepared);
            Assert.Same(first, await store.ResolveAsync(prepared));
            db.Add(new PersonArtwork { Person = new Person { Name = "Person" }, Asset = first });
            await db.SaveChangesAsync();
            await transaction.RollbackAsync();
        }
        db.ChangeTracker.Clear();
        Assert.Empty(await db.ArtworkAssets.ToListAsync());
        Assert.Empty(await db.People.ToListAsync());
        Assert.True(File.Exists(image)); // Files are reclaimed after a grace period, never by failed saves.
        var outside = temp.GetPath("outside.png");
        await File.WriteAllBytesAsync(outside, [1, 2]);
        await Assert.ThrowsAsync<ArgumentException>(() => store.PrepareAsync(outside, "image/png", null, null));
        Assert.Throws<ArgumentException>(() => store.ResolvePath("Images/.. /escape.png"));
    }

    private static ArtworkAsset Asset(char hash = 'a') => new()
    {
        ContentHash = new string(hash, 64), RelativePath = $"Images/{new string(hash, 64)}.png",
        ContentType = "image/png", FileSize = 128, Width = 32, Height = 32
    };

    [Fact]
    public async Task Shared_bytes_keep_independent_owners_and_survive_owner_removal()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("assets.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var asset = Asset();
        var movie = new Movie { Name = "Same" };
        var person = new Person { Name = "Same" };
        var studio = new Studio { Name = "Same" };
        db.AddRange(new MediaArtwork { Item = movie, Asset = asset, IsUserSelected = true },
            new PersonArtwork { Person = person, Asset = asset, ProviderKey = "tmdb" },
            new StudioArtwork { Studio = studio, Asset = asset, ImageType = LinkedImageType.Logo });
        await db.SaveChangesAsync();
        Assert.Empty(await db.MediaFiles.ToListAsync());
        Assert.Single(await db.ArtworkAssets.ToListAsync());
        db.ChangeTracker.Clear();
        db.Remove(await db.Movies.SingleAsync());
        await db.SaveChangesAsync();
        Assert.Empty(await db.MediaArtwork.ToListAsync());
        Assert.Single(await db.PersonArtwork.ToListAsync());
        Assert.Single(await db.StudioArtwork.ToListAsync());
        Assert.Single(await db.ArtworkAssets.ToListAsync());
        // Raw SQL verifies the physical FK, independent of EF relationship fixup.
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM ArtworkAssets WHERE Id = {asset.Id}"));
    }

    [Theory]
    [InlineData("../escape.png")]
    [InlineData("Images/../escape.png")]
    [InlineData("/absolute.png")]
    [InlineData("C:/absolute.png")]
    [InlineData("Images\\file.png")]
    [InlineData("Images/./file.png")]
    [InlineData("Images//file.png")]
    public async Task Database_rejects_noncanonical_or_escaping_asset_paths(string relativePath)
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("paths.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var asset = Asset(); asset.RelativePath = relativePath;
        db.Add(asset);
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Hash_and_position_are_unique_and_invalid_links_roll_back_new_assets()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("constraints.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var person = new Person { Name = "Name" };
        var original = new PersonArtwork { Person = person, Asset = Asset() };
        db.Add(original); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        db.Add(new PersonArtwork { PersonId = person.Id, Asset = Asset('b') });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        Assert.Single(await db.ArtworkAssets.ToListAsync());
        var duplicate = Asset(); duplicate.RelativePath = "Images/copy.png";
        db.Add(duplicate);
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        db.Add(new StudioArtwork { StudioId = Guid.NewGuid(), Asset = Asset('c') });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        Assert.Single(await db.ArtworkAssets.ToListAsync());
        db.Add(new PersonArtwork { PersonId = person.Id, Asset = Asset('d'), ImageIndex = -1 });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Changing_media_placement_updates_owner_revision_but_preserves_asset_identity()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("revision.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Name" };
        var placement = new MediaArtwork { Item = movie, Asset = Asset() };
        db.Add(placement); await db.SaveChangesAsync();
        var revision = movie.Revision; var assetId = placement.AssetId;
        db.ChangeTracker.Clear();
        placement = await db.MediaArtwork.SingleAsync();
        placement.IsUserSelected = true;
        await db.SaveChangesAsync();
        Assert.Equal(revision + 1, (await db.Movies.SingleAsync()).Revision);
        Assert.Equal(assetId, placement.AssetId);
        Assert.Single(await db.ArtworkAssets.ToListAsync());
    }
}
