using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class DerivedCacheKeyTests
{
    [Fact]
    public void Keys_separate_identity_revision_generator_purpose_size_and_time()
    {
        var key = new DerivedCacheKey("file", Guid.NewGuid(), "1", "ffmpeg", 1, "library-video", 512, 512, null);
        var variants = new[]
        {
            key, key with { SourceKind = "asset" }, key with { SourceId = Guid.NewGuid() }, key with { ContentRevision = "2" },
            key with { Generator = "mpv" }, key with { GeneratorVersion = 2 }, key with { Purpose = "seek-preview" },
            key with { Width = 320 }, key with { Height = 0 }, key with { PositionTicks = 0 }, key with { PositionTicks = 1 }
        };
        Assert.Equal(variants.Length, variants.Select(value => value.FileStem()).Distinct().Count());
        Assert.Equal(key.FileStem(), (key with { }).FileStem());
        Assert.Throws<ArgumentException>(() => (key with { SourceId = Guid.Empty }).FileStem());
        Assert.Throws<ArgumentException>(() => (key with { PositionTicks = -1 }).FileStem());
    }

    [Fact]
    public async Task File_identity_survives_relocation_and_only_physical_changes_advance_content_revision()
    {
        using var temp = new TempDirectory(); var database = temp.GetPath("keys.db");
        await SqliteTestDatabase.EnsureReadyAsync(database);
        await using var db = SqliteTestDatabase.CreateContext(database);
        var source = temp.GetPath("first.mkv"); await File.WriteAllBytesAsync(source, [1]);
        var store = new DerivedCacheSourceStore(db);
        var first = await store.ResolveFileAsync(source);
        Assert.Equal(first, await store.ResolveFileAsync(source));
        await using (var reopened = SqliteTestDatabase.CreateContext(database))
            Assert.Equal(first, await new DerivedCacheSourceStore(reopened).ResolveFileAsync(source));
        var file = await db.MediaFiles.SingleAsync();

        Assert.Empty(await new MediaFileService(db).GetImportedPathsAsync([source]));
        file.ProbeStatus = MediaFileProbeStatus.Pending; await db.SaveChangesAsync();
        Assert.Equal(first.ContentRevision, file.ContentRevision);
        var relocated = temp.GetPath("renamed.mkv"); File.Move(source, relocated);
        file.Path = relocated; await db.SaveChangesAsync();
        Assert.Equal(first, await store.ResolveFileAsync(relocated));
        await File.WriteAllBytesAsync(relocated, [1, 2]);
        var changed = await store.ResolveFileAsync(relocated);
        Assert.Equal(first.Id, changed.Id); Assert.Equal(first.ContentRevision + 1, changed.ContentRevision);
        var other = temp.GetPath("same-bytes.mkv"); File.Copy(relocated, other);
        Assert.NotEqual(first.Id, (await store.ResolveFileAsync(other)).Id);
    }

    [Fact]
    public async Task Stale_physical_fact_update_cannot_reuse_a_content_revision()
    {
        using var temp = new TempDirectory(); var database = temp.GetPath("concurrent.db");
        await SqliteTestDatabase.EnsureReadyAsync(database);
        var path = temp.GetPath("movie.mkv"); await File.WriteAllBytesAsync(path, [1]);
        await using var first = SqliteTestDatabase.CreateContext(database);
        await new DerivedCacheSourceStore(first).ResolveFileAsync(path);
        await using var second = SqliteTestDatabase.CreateContext(database);
        var saved = await first.MediaFiles.SingleAsync();
        var stale = await second.MediaFiles.SingleAsync();
        saved.Hash = "known-content"; await first.SaveChangesAsync();
        stale.FileSize = 3;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        Assert.Equal(2, (await first.MediaFiles.AsNoTracking().SingleAsync()).ContentRevision);
    }

    [Fact]
    public async Task Organized_import_adopts_the_discovered_file_identity_and_its_default_part()
    {
        using var temp = new TempDirectory(); var database = temp.GetPath("import.db");
        await SqliteTestDatabase.EnsureReadyAsync(database);
        await using var db = SqliteTestDatabase.CreateContext(database);
        var path = temp.GetPath("movie.mkv"); await File.WriteAllBytesAsync(path, [1, 2]);
        var source = await new DerivedCacheSourceStore(db).ResolveFileAsync(path);
        var itemId = Guid.NewGuid();
        var request = new MediaOrganizationImportPreviewRequest
        {
            Items = [new() { MediaItemId = itemId, Media = new() { Name = "Movie", Kind = MediaItemKind.Video }, File = new() { Path = path } }],
            Organization = new() { Assignments = [new() { ItemId = itemId, TargetKind = MediaItemKind.Movie }] }
        };
        var service = new MediaOrganizationService(db);
        var preview = await service.PreviewImportAsync(request);
        Assert.Equal(1, preview.ValidCount);
        var result = await service.CommitImportAsync(new() { PreviewToken = preview.PreviewToken, PreviewRequest = request });
        Assert.Equal(1, result.CommittedCount);
        Assert.Equal(source.Id, (await db.MediaFiles.SingleAsync()).Id);
        Assert.Equal(source.Id, (await db.VersionParts.SingleAsync()).FileId);
        Assert.Single(await new MediaFileService(db).GetImportedPathsAsync([path]));
    }
}
