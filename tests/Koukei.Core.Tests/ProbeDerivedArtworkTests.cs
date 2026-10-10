using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class ProbeDerivedArtworkTests
{
    [Fact]
    public async Task Organized_import_preview_does_not_observe_cache_and_commit_shares_frozen_cache_inventory()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("organized-derived.db"));
        await db.Database.MigrateAsync(token);
        var cache = temp.GetPath("derived.png"); await File.WriteAllBytesAsync(cache, [1, 2, 3], token);
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var request = new MediaOrganizationImportPreviewRequest
        {
            Items = ids.Select((id, index) => new MediaProbeRequest
            {
                MediaItemId = id, Media = new() { Name = "Movie " + index, Kind = MediaItemKind.Movie },
                File = new() { Path = temp.GetPath(index + ".mkv") },
                ArtworkFiles = [new() { Path = cache, IsDerived = true, ImageType = LinkedImageType.Thumb }]
            }).ToArray(),
            Organization = new() { Assignments = ids.Select(id => new MediaOrganizationAssignment { ItemId = id, TargetKind = MediaItemKind.Movie }).ToArray() }
        };
        var organization = new MediaOrganizationService(db);
        var preview = await organization.PreviewImportAsync(request, token);
        Assert.All(request.Items, x => Assert.Null(x.ArtworkFiles[0].PreparedDerivedObservation));
        Assert.Empty(await db.MediaFiles.ToArrayAsync(token));
        ProbeDerivedArtworkPreparation.Prepare(db, request.Items, token);
        File.Delete(cache);
        var result = await organization.CommitImportAsync(new() { PreviewToken = preview.PreviewToken, PreviewRequest = request }, token);
        Assert.Equal(2, result.CommittedCount);
        var images = await db.LinkedImages.Include(x => x.MediaFile).ToArrayAsync(token);
        Assert.Equal(2, images.Length); Assert.Equal(images[0].MediaFileId, images[1].MediaFileId);
        Assert.Equal(3, images[0].MediaFile!.FileSize);
        Assert.Equal(3, await db.MediaFiles.CountAsync(token));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Reprobing_never_replaces_manual_thumbnail_even_when_its_file_is_missing(bool missing)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Curated", IdentificationStatus = MediaIdentificationStatus.Identified }.WithMediaFile(temp.GetPath("movie.mkv"));
        var selected = new LinkedImage { ImageType = LinkedImageType.Thumb, IsUserSelected = true, SourceKind = MetadataImageSourceKind.LocalFile };
        if (!missing) selected.MediaFile = ArtworkMediaFileInventory.Create(temp.GetPath("manual.png"));
        movie.Images.Add(selected); db.Add(movie); await db.SaveChangesAsync(token);
        var sourceId = movie.GetDefaultFileId()!.Value;
        var count = await db.MediaFiles.CountAsync(token);
        var files = new MediaFileService(db);
        await files.CompleteProbeFixtureAsync(sourceId, new()
        {
            MediaItemId = movie.Id, Media = new() { Name = "Observed", Kind = MediaItemKind.Movie },
            File = new() { Path = temp.GetPath("movie.mkv") },
            ArtworkFiles = [new() { IsDerived = true, Path = temp.GetPath("generated.png"), ImageType = LinkedImageType.Thumb }]
        }, token);
        db.ChangeTracker.Clear();
        var retained = await db.LinkedImages.SingleAsync(token);
        Assert.Equal(selected.Id, retained.Id); Assert.Equal(selected.MediaFileId, retained.MediaFileId); Assert.True(retained.IsUserSelected);
        Assert.Equal(count, await db.MediaFiles.CountAsync(token));
        Assert.Equal("Curated", await db.MediaItems.Select(x => x.Name).SingleAsync(token));
    }
}
