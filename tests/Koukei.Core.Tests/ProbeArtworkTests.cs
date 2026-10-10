using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class ProbeArtworkTests
{
    [Theory]
    [InlineData("work")] [InlineData("deleted")] [InlineData("selection")] [InlineData("cache")] [InlineData("inventory")]
    public async Task Prepared_thumbnail_rejects_changed_target_or_selection(string change)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("stale-thumbnail.db"));
        await db.Database.MigrateAsync(token);
        var movie = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Movie" };
        db.Add(movie); await db.SaveChangesAsync(token);
        var service = new MediaLibraryService(db);
        await service.RegisterThumbnailAsync(movie.Id, temp.GetPath("original.png"), token);
        var prepared = await service.PrepareThumbnailAsync(movie.Id, temp.GetPath("prepared.png"), token);
        switch (change)
        {
            case "work":
                var tracked = await db.Movies.SingleAsync(token); tracked.Name = "Edited"; await db.SaveChangesAsync(token); break;
            case "deleted":
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM MediaItems WHERE Id = {movie.Id}", token); break;
            case "selection":
                var link = await db.LinkedImages.SingleAsync(token); link.IsUserSelected = true; await db.SaveChangesAsync(token); break;
            case "cache":
                await service.RegisterThumbnailAsync(movie.Id, temp.GetPath("newer.png"), token); break;
            case "inventory":
                await new MediaFileService(db).UpsertArtworkAsync(temp.GetPath("prepared.png"), token); break;
        }
        db.ChangeTracker.Clear();
        var filesBefore = await db.MediaFiles.Select(x => x.Id).ToArrayAsync(token);
        var before = await db.LinkedImages.AsNoTracking().SingleOrDefaultAsync(token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.SavePreparedThumbnailAsync(prepared, token));
        Assert.False(db.HasPendingChanges);
        Assert.Equal(filesBefore.Order(), (await db.MediaFiles.Select(x => x.Id).ToArrayAsync(token)).Order());
        var retained = await db.LinkedImages.AsNoTracking().SingleOrDefaultAsync(token);
        Assert.Equal(before?.Id, retained?.Id);
        Assert.Equal(before?.MediaFileId, retained?.MediaFileId);
        Assert.Equal(before?.IsUserSelected, retained?.IsUserSelected);
        Assert.Null(db.Database.CurrentTransaction);
    }

    [Theory]
    [InlineData("INSERT", false)] [InlineData("INSERT", true)]
    [InlineData("UPDATE", false)] [InlineData("UPDATE", true)]
    [InlineData("DELETE", false)] [InlineData("DELETE", true)]
    public async Task Thumbnail_writes_retry_without_partial_inventory_or_committing_outer_work(string operation, bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("thumbnail-boundary.db"));
        await db.Database.MigrateAsync(token);
        var movie = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Movie" };
        db.Add(movie); await db.SaveChangesAsync(token);
        var service = new MediaLibraryService(db);
        if (operation != "INSERT") await service.RegisterThumbnailAsync(movie.Id, temp.GetPath("before.png"), token);
        var previous = await db.LinkedImages.AsNoTracking().SingleOrDefaultAsync(token);
        var originalFiles = await db.MediaFiles.Select(x => x.Id).ToArrayAsync(token);
        var revision = movie.Revision;
        var nextPath = operation == "DELETE" ? null : temp.GetPath("after.png");
        var preparedThumbnail = await service.PrepareThumbnailAsync(movie.Id, nextPath, token);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" };
        db.Add(sentinel); await db.SaveChangesAsync(token);
        // Operation comes only from the fixed theory inputs, never from application data.
        await db.Database.ExecuteSqlRawAsync($"CREATE TRIGGER RejectThumbnailWrite BEFORE {operation} ON LinkedImages BEGIN SELECT RAISE(ABORT, 'thumbnail failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => service.SavePreparedThumbnailAsync(preparedThumbnail, token));
        Assert.False(db.HasPendingChanges);
        Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        Assert.Equal(originalFiles.Order(), (await db.MediaFiles.Select(x => x.Id).ToArrayAsync(token)).Order());
        var restored = await db.LinkedImages.AsNoTracking().SingleOrDefaultAsync(token);
        Assert.Equal(previous?.Id, restored?.Id);
        Assert.Equal(previous?.MediaFileId, restored?.MediaFileId);
        Assert.Equal(revision, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectThumbnailWrite", token);
        var saved = await service.SavePreparedThumbnailAsync(preparedThumbnail, token);
        Assert.False(db.HasPendingChanges);
        if (operation == "DELETE") Assert.Empty(await db.LinkedImages.ToArrayAsync(token));
        else
        {
            Assert.NotNull(saved);
            var link = await db.LinkedImages.AsNoTracking().SingleAsync(token);
            Assert.Equal(saved.Id, link.MediaFileId);
            if (previous is not null) Assert.Equal(previous.Id, link.Id);
        }
        Assert.Equal(revision, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token));
        if (outer is not null)
        {
            await outer.RollbackAsync(token);
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
            Assert.Equal(originalFiles.Order(), (await db.MediaFiles.Select(x => x.Id).ToArrayAsync(token)).Order());
            restored = await db.LinkedImages.AsNoTracking().SingleOrDefaultAsync(token);
            Assert.Equal(previous?.Id, restored?.Id);
            Assert.Equal(previous?.MediaFileId, restored?.MediaFileId);
            if (operation == "INSERT")
            {
                await outer.DisposeAsync();
                await using var retry = await db.Database.BeginTransactionAsync(token);
                var committed = await service.SavePreparedThumbnailAsync(preparedThumbnail, token);
                await retry.CommitAsync(token);
                await using var persisted = SqliteTestDatabase.CreateContext(temp.GetPath("thumbnail-boundary.db"));
                Assert.Equal(committed!.Id, (await persisted.LinkedImages.SingleAsync(token)).MediaFileId);
                Assert.Single(await persisted.MediaFiles.ToArrayAsync(token));
                Assert.False(await persisted.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
            }
        }
    }

    [Fact]
    public async Task Thumbnail_registration_preserves_unsaved_business_draft()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var movie = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Original" };
        db.Add(movie); await db.SaveChangesAsync(token);
        movie.Name = "Unsaved";
        await Assert.ThrowsAsync<InvalidOperationException>(() => new MediaLibraryService(db).RegisterThumbnailAsync(movie.Id, "thumbnail.png", token));
        Assert.True(db.HasPendingChanges);
        Assert.Equal("Unsaved", movie.Name);
        Assert.Equal("Original", await db.MediaItems.AsNoTracking().Select(x => x.Name).SingleAsync(token));
        Assert.Empty(await db.MediaFiles.ToArrayAsync(token));
        Assert.Empty(await db.LinkedImages.ToArrayAsync(token));
    }

    private sealed class ObservedEntities : Microsoft.EntityFrameworkCore.Diagnostics.IMaterializationInterceptor
    {
        public List<Type> Types { get; } = [];
        public object InitializedInstance(Microsoft.EntityFrameworkCore.Diagnostics.MaterializationInterceptionData data, object entity)
        {
            Types.Add(entity.GetType());
            return entity;
        }
    }

    [Fact]
    public async Task Thumbnail_registration_does_not_materialize_media_versions_or_parts()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("bounded-thumbnail.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        var movie = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Movie" };
        await using (var seed = SqliteTestDatabase.CreateContext(path))
        {
            for (var index = 0; index < 80; index++)
            {
                var file = new MediaFile { Path = temp.GetPath($"{index}.mkv")
                     };
                seed.Add(file);
                movie.Versions.Add(MediaVersion.ForFile(file.Id, index == 0));
            }
            seed.Add(movie); await seed.SaveChangesAsync();
        }
        var observed = new ObservedEntities();
        var options = new DbContextOptionsBuilder<Koukei.Data.KoukeiDbContext>()
            .UseSqlite(SqliteTestDatabase.CreateConnectionString(path)).AddInterceptors(observed).Options;
        await using var db = new Koukei.Data.KoukeiDbContext(options);
        await new MediaLibraryService(db).RegisterThumbnailAsync(movie.Id, temp.GetPath("generated.png"));
        Assert.DoesNotContain(observed.Types, type => typeof(MediaItem).IsAssignableFrom(type));
        Assert.DoesNotContain(typeof(MediaVersion), observed.Types);
        Assert.DoesNotContain(typeof(VersionPart), observed.Types);
        Assert.Single(await db.LinkedImages.ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generated_thumbnail_does_not_replace_or_clear_manual_selection(bool missingFile)
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("manual-thumbnail.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Movie" };
        var manual = new LinkedImage { ImageType = LinkedImageType.Thumb, IsUserSelected = true };
        if (!missingFile) manual.MediaFile = ArtworkMediaFileInventory.Create(temp.GetPath("manual.png"));
        movie.Images.Add(manual);
        db.Add(movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var revision = movie.Revision;
        var fileCount = await db.MediaFiles.CountAsync();
        var service = new MediaLibraryService(db);
        await service.RegisterThumbnailAsync(movie.Id, temp.GetPath("generated.png"));
        await service.RegisterThumbnailAsync(movie.Id, null);
        db.ChangeTracker.Clear();
        var saved = await db.LinkedImages.SingleAsync();
        Assert.Equal(manual.Id, saved.Id);
        Assert.Equal(manual.MediaFileId, saved.MediaFileId);
        Assert.True(saved.IsUserSelected);
        Assert.Equal(fileCount, await db.MediaFiles.CountAsync());
        Assert.Equal(revision, (await db.Movies.SingleAsync()).Revision);
    }

    [Fact]
    public async Task Derived_cache_changes_do_not_invalidate_import_preview()
    {
        using var temp = new TempDirectory(); var database = temp.GetPath("cache-preview.db");
        await SqliteTestDatabase.EnsureReadyAsync(database);
        await using var db = SqliteTestDatabase.CreateContext(database);
        var id = Guid.NewGuid();
        MediaOrganizationImportPreviewRequest Request(string? cachePath) => new()
        {
            Items = [new()
            {
                MediaItemId = id, Media = new() { Kind = MediaItemKind.Video, Name = "Film", DateCreated = DateTimeOffset.UnixEpoch },
                File = new() { Path = temp.GetPath("film.mkv") },
                ArtworkFiles = cachePath is null ? [] : [new() { Path = cachePath, ImageType = LinkedImageType.Thumb, IsDerived = true }]
            }],
            Organization = new() { Assignments = [new() { ItemId = id, TargetKind = MediaItemKind.Movie }] }
        };
        var service = new MediaOrganizationService(db);
        var before = await service.PreviewImportAsync(Request(null));
        Assert.Equal(1, before.ValidCount);
        var first = await service.PreviewImportAsync(Request(temp.GetPath("cache-a.png")));
        var updated = Request(temp.GetPath("cache-b.png"));
        Assert.Equal(before.PreviewToken, first.PreviewToken);
        Assert.Equal(before.PreviewToken, (await service.PreviewImportAsync(updated)).PreviewToken);
        Assert.Empty(await db.MediaItems.ToListAsync());
        var result = await service.CommitImportAsync(new() { PreviewToken = before.PreviewToken, PreviewRequest = updated });
        Assert.Equal(1, result.CommittedCount);
    }

    [Fact]
    public async Task Organized_import_preview_is_stable_and_registers_assets_only_on_commit()
    {
        using var temp = new TempDirectory(); var dbPath = temp.GetPath("organized.db");
        await SqliteTestDatabase.EnsureReadyAsync(dbPath);
        await using var db = SqliteTestDatabase.CreateContext(dbPath);
        var assets = new ArtworkAssetStore(db);
        var imagePath = assets.ResolvePath("Images/cover.png");
        Directory.CreateDirectory(Path.GetDirectoryName(imagePath)!);
        await File.WriteAllBytesAsync(imagePath, [137, 80, 78, 71, 13, 10, 26, 10]);
        using var prepared = await assets.PrepareAsync(imagePath, "image/png", null, null);
        var id = Guid.NewGuid();
        var request = new MediaOrganizationImportPreviewRequest
        {
            Items = [new()
            {
                MediaItemId = id, Media = new() { Kind = MediaItemKind.Video, Name = "Film" },
                File = new() { Path = temp.GetPath("film.mkv") },
                ArtworkFiles = [new() { Path = imagePath, ImageType = LinkedImageType.Primary, PreparedAsset = prepared }]
            }],
            Organization = new() { Assignments = [new() { ItemId = id, TargetKind = MediaItemKind.Movie }] }
        };
        var service = new MediaOrganizationService(db);
        var preview = await service.PreviewImportAsync(request);
        Assert.Equal(1, preview.ValidCount);
        Assert.Equal(preview.PreviewToken, (await service.PreviewImportAsync(request)).PreviewToken);
        Assert.Empty(await db.ArtworkAssets.ToListAsync());
        Assert.Empty(await db.MediaItems.ToListAsync());
        var result = await service.CommitImportAsync(new() { PreviewToken = preview.PreviewToken, PreviewRequest = request });
        Assert.Equal(1, result.CommittedCount);
        db.ChangeTracker.Clear();
        var item = await db.MediaItems.Include(item => item.Artwork).ThenInclude(image => image.Asset).SingleAsync();
        Assert.Equal(id, item.Id);
        Assert.Equal(imagePath, Assert.Single(item.Artwork).Asset.Path);
        Assert.Single(await db.ArtworkAssets.ToListAsync());
        Assert.Empty(await db.LinkedImages.ToListAsync());
    }

    [Fact]
    public async Task Probed_formal_artwork_uses_assets_and_preserves_manual_selection_and_clear()
    {
        using var temp = new TempDirectory(); var dbPath = temp.GetPath("probe.db");
        await SqliteTestDatabase.EnsureReadyAsync(dbPath);
        await using var db = SqliteTestDatabase.CreateContext(dbPath);
        var files = new MediaFileService(db); var assets = new ArtworkAssetStore(db);
        var imagePath = assets.ResolvePath("Images/cover.png");
        Directory.CreateDirectory(Path.GetDirectoryName(imagePath)!);
        await File.WriteAllBytesAsync(imagePath, [137, 80, 78, 71, 13, 10, 26, 10]);
        using var prepared = await assets.PrepareAsync(imagePath, "image/png", null, null);
        var file = await files.UpsertAsync(new() { Path = temp.GetPath("movie.mkv"), });
        MediaProbeRequest Probe(PreparedArtworkAsset image, string filePath) => new()
        {
            Media = new() { Kind = MediaItemKind.Movie, Name = "Movie" },
            File = new() { Path = filePath },
            ArtworkFiles = [new() { Path = imagePath, ImageType = LinkedImageType.Primary, PreparedAsset = image }]
        };
        var item = await files.CompleteProbeFixtureAsync(file.Id, Probe(prepared, file.Path));
        Assert.Equal(imagePath, item.GetThumbnailPath());
        var placement = Assert.Single(item.Artwork);
        var assetId = placement.AssetId;
        Assert.Single(await db.ArtworkAssets.ToListAsync());
        Assert.Single(await db.MediaFiles.ToListAsync());
        Assert.Empty(await db.LinkedImages.ToListAsync());

        placement = await db.MediaArtwork.SingleAsync(x => x.ItemId == item.Id);
        placement.IsUserSelected = true; await db.SaveChangesAsync();
        var replacementPath = assets.ResolvePath("Images/replacement.png");
        await File.WriteAllBytesAsync(replacementPath, [137, 80, 78, 71, 13, 10, 26, 10, 9]);
        using var replacement = await assets.PrepareAsync(replacementPath, "image/png", null, null);
        item = await files.CompleteProbeFixtureAsync(file.Id, Probe(replacement, file.Path));
        Assert.Equal(assetId, Assert.Single(item.Artwork).AssetId);
        Assert.Single(await db.ArtworkAssets.ToListAsync());

        item = await db.MediaItems.Include(x => x.Artwork).Include(x => x.MetadataFieldSources).SingleAsync(x => x.Id == item.Id);
        item.Artwork.Clear();
        var source = new MediaMetadataFieldSource { ItemId = item.Id, Field = MetadataField.Images, SourceKind = MetadataSourceKind.User };
        db.Add(source); item.MetadataFieldSources.Add(source);
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var refreshed = await files.CompleteProbeFixtureAsync(file.Id, Probe(replacement, file.Path));
        Assert.Empty(refreshed.Artwork);
        Assert.Null(refreshed.GetThumbnailPath());
        Assert.Single(await db.ArtworkAssets.ToListAsync());

        var secondFile = await files.UpsertAsync(new() { Path = temp.GetPath("other.mkv"), });
        var second = await files.CompleteProbeFixtureAsync(secondFile.Id, Probe(prepared, secondFile.Path));
        Assert.NotEqual(item.Id, second.Id);
        Assert.Equal(assetId, Assert.Single(second.Artwork).AssetId);
        Assert.Single(await db.ArtworkAssets.ToListAsync());
    }

    [Fact]
    public void Factory_rejects_unprepared_formal_artwork_and_derived_posters()
    {
        MediaProbeRequest Probe(bool derived) => new()
        {
            Media = new() { Kind = MediaItemKind.Movie }, File = new() { Path = "movie.mkv" },
            ArtworkFiles = [new() { Path = "poster.png", ImageType = LinkedImageType.Primary, IsDerived = derived }]
        };
        Assert.Throws<InvalidOperationException>(() => MediaItemFactory.CreateFromProbe(Probe(false)));
        Assert.Throws<ArgumentException>(() => MediaItemFactory.CreateFromProbe(Probe(true)));
    }
}
