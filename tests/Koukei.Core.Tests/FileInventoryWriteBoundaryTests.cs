using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class FileInventoryWriteBoundaryTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task Explicit_missing_file_id_never_recreates_or_takes_over_a_path(bool deleted, bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("identity.db"));
        await db.Database.MigrateAsync(token);
        var files = new MediaFileService(db);
        var path = temp.GetPath("same.mkv");
        await File.WriteAllBytesAsync(path, [1, 2, 3], token);
        var id = Guid.NewGuid();
        if (deleted)
        {
            id = (await files.UpsertAsync(new() { Path = path }, token)).Id;
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM MediaFiles WHERE Id = {id}", token);
        }
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" };
        db.Add(sentinel); await db.SaveChangesAsync(token);
        var request = new UpsertMediaFileRequest { Id = id, Path = path, FileSize = 999 };
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => files.UpsertAsync(request, token));
        Assert.Empty(await db.MediaFiles.ToArrayAsync(token));
        Assert.False(db.HasPendingChanges);
        Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        // Rediscovery creates a fresh inventory identity, and the stale request must not hijack it.
        var rediscovered = await files.UpsertAsync(new() { Path = path, FileSize = 3 }, token);
        Assert.NotEqual(id, rediscovered.Id);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => files.UpsertAsync(request, token));
        var persisted = Assert.Single(await db.MediaFiles.AsNoTracking().ToArrayAsync(token));
        Assert.Equal(rediscovered.Id, persisted.Id);
        Assert.Equal(3, persisted.FileSize);
        Assert.Equal(rediscovered.ContentRevision, persisted.ContentRevision);
        Assert.False(db.HasPendingChanges);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        if (outer is not null)
        {
            await outer.RollbackAsync(token);
            Assert.Empty(await db.MediaFiles.ToArrayAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(path, token));
    }

    public static IEnumerable<object[]> Actions() => new[] { "upsert", "artwork", "provisional", "probe", "availability" }
        .SelectMany(action => new[] { new object[] { action, false }, new object[] { action, true } });

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Inventory_writes_retry_fault_and_keep_prior_outer_work(string action, bool borrow)
    {
        using var temp = new TempDirectory(); await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("files.db"));
        await db.Database.MigrateAsync(); var files = new MediaFileService(db);
        var library = new MediaLibrary { Name = "Library", ItemKind = MediaItemKind.Movie }; db.Add(library); await db.SaveChangesAsync();
        var path = temp.GetPath(action == "artwork" ? "image.png" : "movie.mkv"); await File.WriteAllBytesAsync(path, [1, 2, 3]);
        var request = new UpsertMediaFileRequest { Path = path, MediaLibraryId = library.Id, Availability = MediaFileAvailability.Available };
        var fileId = Guid.Empty;
        if (action is "provisional" or "probe" or "availability") fileId = (await files.UpsertAsync(request)).Id;
        var before = fileId == Guid.Empty ? null : await db.MediaFiles.AsNoTracking().SingleAsync(x => x.Id == fileId);
        var preparedArtwork = action == "artwork" ? await files.PrepareArtworkAsync(path) : null;
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync();
        Task Write() => action switch
        {
            "upsert" => files.UpsertAsync(request), "artwork" => files.SavePreparedArtworkAsync(preparedArtwork!),
            "provisional" => files.EnsureProvisionalMediaAsync(fileId),
            "probe" => files.SetProbeStatusAsync(fileId, MediaFileProbeStatus.Failed, "Failure evidence"),
            "availability" => files.SetAvailabilityAsync(fileId, MediaFileAvailability.Missing), _ => throw new InvalidOperationException()
        };
        var table = action == "provisional" ? "MediaItems" : "MediaFiles"; var operation = action is "probe" or "availability" ? "UPDATE" : "INSERT";
        await db.Database.ExecuteSqlRawAsync($"CREATE TRIGGER RejectInventory BEFORE {operation} ON {table} BEGIN SELECT RAISE(ABORT, 'failure'); END");
        var error = await Assert.ThrowsAsync<DbUpdateException>(Write); Assert.Contains("failure", error.InnerException!.Message);
        Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id)); Assert.Empty(await db.MediaItems.ToArrayAsync());
        if (before is null) Assert.Empty(await db.MediaFiles.ToArrayAsync());
        else
        {
            var restored = await db.MediaFiles.AsNoTracking().SingleAsync(x => x.Id == fileId);
            Assert.Equal(before.ContentRevision, restored.ContentRevision); Assert.Equal(before.Availability, restored.Availability); Assert.Equal(before.ProbeStatus, restored.ProbeStatus);
        }
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectInventory"); await Write(); Assert.False(db.HasPendingChanges);
        if (action == "provisional") Assert.Single(await db.MediaItems.ToArrayAsync());
        else
        {
            var saved = await db.MediaFiles.AsNoTracking().SingleAsync();
            if (action == "probe") { Assert.Equal(MediaFileProbeStatus.Failed, saved.ProbeStatus); Assert.Equal("Failure evidence", saved.ProbeError); }
            if (action == "availability") { Assert.Equal(MediaFileAvailability.Missing, saved.Availability); Assert.NotNull(saved.MissingSince); }
        }
        if (outer is not null)
        {
            await outer.RollbackAsync(); Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id)); Assert.Empty(await db.MediaItems.ToArrayAsync());
            if (before is null) Assert.Empty(await db.MediaFiles.ToArrayAsync());
            else Assert.Equal(before.ContentRevision, await db.MediaFiles.AsNoTracking().Where(x => x.Id == fileId).Select(x => x.ContentRevision).SingleAsync());
        }
        Assert.True(File.Exists(path));
    }

    [Theory]
    [InlineData("upsert")] [InlineData("artwork")] [InlineData("provisional")] [InlineData("probe")] [InlineData("availability")]
    public async Task Dirty_context_is_not_committed_or_discarded_by_inventory(string action)
    {
        await using var database = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken); var db = database.Context; var files = new MediaFileService(db);
        var library = new MediaLibrary { Name = "Original" }; db.Add(library); await db.SaveChangesAsync(); library.Name = "Unsaved";
        Task Write() => action switch
        {
            "upsert" => files.UpsertAsync(new() { Path = Path.Combine(Path.GetTempPath(), "movie.mkv") }),
            "artwork" => files.UpsertArtworkAsync(Path.Combine(Path.GetTempPath(), "image.png")),
            "provisional" => files.EnsureProvisionalMediaAsync(Guid.NewGuid()), "probe" => files.SetProbeStatusAsync(Guid.NewGuid(), MediaFileProbeStatus.Failed),
            "availability" => files.SetAvailabilityAsync(Guid.NewGuid(), MediaFileAvailability.Missing), _ => throw new InvalidOperationException()
        };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(Write); Assert.Contains("pending edits", error.Message);
        Assert.True(db.HasPendingChanges); Assert.Equal("Unsaved", library.Name); Assert.Null(db.Database.CurrentTransaction);
        Assert.Equal("Original", await db.MediaLibraries.AsNoTracking().Select(x => x.Name).SingleAsync());
    }
}
