using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MediaPreparedMetadataTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Frozen_metadata_and_artwork_retry_atomically_inside_owned_or_outer_transaction(bool borrow)
    {
        using var temp = new TempDirectory(); await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("prepared.db"));
        await db.Database.MigrateAsync(); var movie = new Movie { Name = "Original" }; db.Add(movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var assets = new ArtworkAssetStore(db); var path = assets.ResolvePath("Images/cover.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllBytesAsync(path, [137, 80, 78, 71, 13, 10, 26, 10]);
        var tags = new List<string> { "Frozen tag" }; var images = new List<MetadataImageWrite>
        { new(LinkedImageType.Primary, 0, path, MetadataImageSourceKind.User, IsUserSelected: true, ContentType: "image/png") };
        var locks = new List<MetadataField> { MetadataField.Images };
        var update = new MetadataItemUpdate { ItemId = movie.Id, ExpectedRevision = movie.Revision,
            Name = MetadataValue<string?>.From("Saved"), Tags = MetadataValue<IReadOnlyList<string>>.From(tags),
            ImagesToUpsert = images, FieldsToLock = locks, RequestNfoExport = true };
        var store = new MetadataStore(db); using var prepared = await store.PrepareItemMetadataAsync(update);
        tags.Clear(); images.Clear(); locks.Clear(); Assert.Empty(await db.ArtworkAssets.ToArrayAsync()); Assert.Null(db.Database.CurrentTransaction);
        if (OperatingSystem.IsWindows()) Assert.Throws<IOException>(() => File.WriteAllBytes(path, [1, 2]));
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectPreparedMetadata BEFORE INSERT ON MediaNfoExports BEGIN SELECT RAISE(ABORT, 'failure'); END");
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => store.ApplyPreparedItemMetadataAsync(prepared));
        Assert.Contains("failure", failure.InnerException!.Message);
        Assert.Equal("Original", (await store.GetItemSnapshotAsync(movie.Id))!.Name);
        Assert.Empty(await db.ArtworkAssets.ToArrayAsync()); Assert.Empty(await db.MediaArtwork.ToArrayAsync()); Assert.Empty(await db.Tags.ToArrayAsync());
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id)); Assert.Same(outer, db.Database.CurrentTransaction);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectPreparedMetadata");
        await store.ApplyPreparedItemMetadataAsync(prepared);
        var snapshot = (await store.GetItemSnapshotAsync(movie.Id))!;
        Assert.Equal("Saved", snapshot.Name); Assert.Equal("Frozen tag", Assert.Single(snapshot.Tags));
        Assert.Single(snapshot.Images); Assert.Single(snapshot.FieldLocks, x => x.Field == MetadataField.Images);
        Assert.Single(await db.ArtworkAssets.ToArrayAsync()); Assert.Single(await db.MediaNfoExports.ToArrayAsync());
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => store.ApplyPreparedItemMetadataAsync(prepared));
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.Equal("Original", (await store.GetItemSnapshotAsync(movie.Id))!.Name);
            Assert.Empty(await db.ArtworkAssets.ToArrayAsync()); Assert.Empty(await db.MediaNfoExports.ToArrayAsync());
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        }
        prepared.Dispose(); prepared.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.ApplyPreparedItemMetadataAsync(prepared));
        await File.WriteAllBytesAsync(path, [1, 2]);
    }

    [Fact]
    public async Task Cross_database_request_and_unsaved_draft_are_rejected_without_mutating_either_context()
    {
        using var temp = new TempDirectory(); await using var first = SqliteTestDatabase.CreateContext(temp.GetPath("first.db"));
        await using var second = SqliteTestDatabase.CreateContext(temp.GetPath("second.db"));
        await first.Database.MigrateAsync(); await second.Database.MigrateAsync();
        var id = Guid.NewGuid(); first.Add(new Movie { Id = id, Name = "First" }); second.Add(new Movie { Id = id, Name = "Second" });
        await first.SaveChangesAsync(); await second.SaveChangesAsync(); first.ChangeTracker.Clear(); second.ChangeTracker.Clear();
        var store = new MetadataStore(first); var other = new MetadataStore(second);
        using var prepared = await store.PrepareItemMetadataAsync(new() { ItemId = id, ExpectedRevision = 1, Name = MetadataValue<string?>.From("Rejected") });
        await Assert.ThrowsAsync<InvalidOperationException>(() => other.ApplyPreparedItemMetadataAsync(prepared));
        var draft = await first.Movies.SingleAsync(); draft.Name = "Unsaved";
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ApplyPreparedItemMetadataAsync(prepared));
        Assert.True(first.HasPendingChanges); Assert.Equal("Unsaved", draft.Name);
        Assert.Equal("First", await first.Movies.AsNoTracking().Select(x => x.Name).SingleAsync());
        Assert.Equal("Second", await second.Movies.AsNoTracking().Select(x => x.Name).SingleAsync());
    }
}
