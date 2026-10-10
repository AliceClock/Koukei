using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class FileAvailabilityStoreTests
{
    [Fact]
    public async Task File_state_changes_preserve_media_versions_relations_and_content_revision()
    {
        using var temp = new TempDirectory(); await using var database = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken); var db = database.Context;
        var root = await new StorageLocationStore(db).RegisterAsync(temp.Path, default);
        var first = new MediaFile { Path = temp.GetPath("first.avi"), Availability = MediaFileAvailability.Available };
        var excluded = new MediaFile { Path = temp.GetPath("excluded.srt"), Availability = MediaFileAvailability.Excluded };
        first.AttachmentLinks.Add(new() { AttachmentFile = excluded, Role = MediaFileRole.Subtitle });
        var movie = new Movie { Name = "Curated", Overview = "Keep", Versions = [MediaVersion.ForFile(first.Id)] };
        db.AddRange(first, movie); await db.SaveChangesAsync(); var revision = movie.Revision; db.ChangeTracker.Clear();
        var store = new FileAvailabilityStore(db); var snapshot = await store.ReadAsync(root.Id, root.Revision, default);
        var observations = snapshot.Files.Select(f => new FileAvailabilityObservation(f.Id, false)).ToArray();
        Assert.Equal(new FileAvailabilityChanges(1, 0), await store.ApplyAsync(snapshot, observations, default));
        var missing = await db.MediaFiles.IgnoreAutoIncludes().AsNoTracking().SingleAsync(f => f.Id == first.Id);
        Assert.NotNull(missing.MissingSince); Assert.Equal(1, missing.ContentRevision);
        Assert.Equal(MediaFileAvailability.Excluded, (await db.MediaFiles.IgnoreAutoIncludes().AsNoTracking().SingleAsync(f => f.Id == excluded.Id)).Availability);
        var repeat = await store.ReadAsync(root.Id, root.Revision, default);
        Assert.Equal(new FileAvailabilityChanges(0, 0), await store.ApplyAsync(repeat, observations, default));
        Assert.Equal(missing.MissingSince, (await db.MediaFiles.IgnoreAutoIncludes().AsNoTracking().SingleAsync(f => f.Id == first.Id)).MissingSince);
        var again = await store.ReadAsync(root.Id, root.Revision, default);
        Assert.Equal(new FileAvailabilityChanges(0, 1), await store.ApplyAsync(again, again.Files.Select(f => new FileAvailabilityObservation(f.Id, true)).ToArray(), default));
        var restored = await db.MediaFiles.IgnoreAutoIncludes().AsNoTracking().SingleAsync(f => f.Id == first.Id);
        Assert.Equal(MediaFileAvailability.Available, restored.Availability); Assert.Null(restored.MissingSince); Assert.Equal(1, restored.ContentRevision);
        Assert.Equal(revision, await db.MediaItems.IgnoreAutoIncludes().Where(m => m.Id == movie.Id).Select(m => m.Revision).SingleAsync());
        Assert.Single(await db.VersionParts.ToListAsync()); Assert.Single(await db.FileAttachments.ToListAsync());
    }

    [Theory]
    [InlineData("rebase")]
    [InlineData("exclude")]
    [InlineData("new-file")]
    [InlineData("new-root")]
    public async Task Coordinate_or_manual_state_changes_reject_the_entire_snapshot(string change)
    {
        using var temp = new TempDirectory(); await using var database = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken); var db = database.Context;
        var root = await new StorageLocationStore(db).RegisterAsync(temp.Path, default);
        var file = new MediaFile { Path = temp.GetPath("first.avi"), Availability = MediaFileAvailability.Available };
        db.Add(file); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var store = new FileAvailabilityStore(db); var snapshot = await store.ReadAsync(root.Id, root.Revision, default);
        if (change == "rebase") { var loaded = await db.MediaFiles.SingleAsync(f => f.Id == file.Id); loaded.Path = temp.GetPath("moved.avi"); await db.SaveChangesAsync(); }
        if (change == "exclude") await db.MediaFiles.Where(f => f.Id == file.Id).ExecuteUpdateAsync(set => set.SetProperty(f => f.Availability, MediaFileAvailability.Excluded));
        if (change == "new-file") { db.Add(new MediaFile { Path = temp.GetPath("second.avi") }); await db.SaveChangesAsync(); }
        if (change == "new-root") await new StorageLocationStore(db).RegisterAsync(temp.GetPath("nested"), default);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.ApplyAsync(snapshot, [new(file.Id, false)], default));
        Assert.NotEqual(MediaFileAvailability.Missing, await db.MediaFiles.IgnoreAutoIncludes().AsNoTracking().Where(f => f.Id == file.Id).Select(f => f.Availability).SingleAsync());
    }

    [Fact]
    public async Task Unknown_observations_preserve_state_and_database_failure_rolls_back_all_updates()
    {
        using var temp = new TempDirectory(); await using var database = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken); var db = database.Context;
        var root = await new StorageLocationStore(db).RegisterAsync(temp.Path, default);
        var files = new[] { new MediaFile { Path = temp.GetPath("a.avi"), Availability = MediaFileAvailability.Available }, new MediaFile { Path = temp.GetPath("b.avi"), Availability = MediaFileAvailability.Available } };
        db.AddRange(files); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var store = new FileAvailabilityStore(db); var snapshot = await store.ReadAsync(root.Id, root.Revision, default);
        Assert.Equal(new FileAvailabilityChanges(0, 0), await store.ApplyAsync(snapshot, snapshot.Files.Select(f => new FileAvailabilityObservation(f.Id, null)).ToArray(), default));
        var blocked = snapshot.Files[^1].Id.ToString().ToUpperInvariant();
        await db.Database.ExecuteSqlRawAsync($"CREATE TRIGGER FailAvailability BEFORE UPDATE OF Availability ON MediaFiles WHEN OLD.Id = '{blocked}' BEGIN SELECT RAISE(ABORT,'injected'); END;");
        await Assert.ThrowsAnyAsync<Exception>(() => store.ApplyAsync(snapshot, snapshot.Files.Select(f => new FileAvailabilityObservation(f.Id, false)).ToArray(), default));
        Assert.All(await db.MediaFiles.IgnoreAutoIncludes().AsNoTracking().ToListAsync(), f => { Assert.Equal(MediaFileAvailability.Available, f.Availability); Assert.Null(f.MissingSince); });
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailAvailability;");
        Assert.Equal(new FileAvailabilityChanges(2, 0), await store.ApplyAsync(snapshot, snapshot.Files.Select(f => new FileAvailabilityObservation(f.Id, false)).ToArray(), default));
    }
}
