using System.Data.Common;
using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class BatchFileStateBoundaryTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task Failure_retry_and_noop_preserve_outer_work_and_file_identity(bool borrow, bool exclude)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken); var db = database.Context;
        var files = new[] { new MediaFile { Path = Path.GetFullPath("batch-first.mkv"), ProbeStatus = MediaFileProbeStatus.Failed, ProbeError = "Failed" },
            new MediaFile { Path = Path.GetFullPath("batch-second.mkv"), ProbeStatus = MediaFileProbeStatus.Failed, ProbeError = "Failed" } };
        db.AddRange(files); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var initial = await db.MediaFiles.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.StorageRootId, x.RelativePath, x.ContentRevision, x.Availability, x.ProbeStatus, x.ProbeError, x.MissingSince }).ToArrayAsync(token);
        var service = new MediaFileService(db); var ids = files.Select(x => x.Id).ToArray();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectBatchState BEFORE UPDATE ON MediaFiles WHEN (SELECT count(*) FROM MediaFiles WHERE ProbeStatus = 1 OR Availability = 3) > 0 BEGIN SELECT RAISE(ABORT, 'batch failure'); END", token);
        Task<bool> Save() => exclude ? service.SetAvailabilityAsync(ids, MediaFileAvailability.Excluded, token) : service.RetryProbesAsync(ids, token);
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => Save()); Assert.Contains("batch failure", failure.ToString());
        Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        Assert.Equal(initial, await db.MediaFiles.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.StorageRootId, x.RelativePath, x.ContentRevision, x.Availability, x.ProbeStatus, x.ProbeError, x.MissingSince }).ToArrayAsync(token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectBatchState", token);
        Assert.True(await Save()); Assert.False(await Save()); Assert.False(db.HasPendingChanges);
        Assert.All(await db.MediaFiles.AsNoTracking().ToArrayAsync(token), x =>
        {
            if (exclude) Assert.Equal(MediaFileAvailability.Excluded, x.Availability);
            else Assert.Equal(MediaFileProbeStatus.Pending, x.ProbeStatus);
        });
        Assert.Equal(files.Select(x => x.Id).Order(), (await db.MediaFiles.AsNoTracking().ToArrayAsync(token)).Select(x => x.Id).Order());
        Assert.All(await db.MediaFiles.AsNoTracking().ToArrayAsync(token), x => Assert.Equal(1, x.ContentRevision));
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
            Assert.Equal(initial, await db.MediaFiles.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.StorageRootId, x.RelativePath, x.ContentRevision, x.Availability, x.ProbeStatus, x.ProbeError, x.MissingSince }).ToArrayAsync(token));
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Batch_writers_reject_pending_drafts_before_clearing_tracking(bool exclude)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken); var db = database.Context;
        var file = new MediaFile { Path = Path.GetFullPath("draft-state.mkv") }; db.Add(file); await db.SaveChangesAsync(token);
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        var service = new MediaFileService(db);
        await Assert.ThrowsAsync<InvalidOperationException>(() => exclude
            ? service.SetAvailabilityAsync([file.Id], MediaFileAvailability.Excluded, token) : service.RetryProbesAsync([file.Id], token));
        Assert.Equal(EntityState.Added, db.Entry(draft).State);
        Assert.False(await db.MediaLibraries.AsNoTracking().AnyAsync(x => x.Id == draft.Id, token));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Every_file_read_chunk_shares_the_write_transaction(bool exclude)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken); var db = database.Context;
        var files = Enumerable.Range(0, 401).Select(i => new MediaFile { Path = Path.GetFullPath($"chunk-{i}.mkv"), ProbeStatus = MediaFileProbeStatus.Failed }).ToArray();
        db.AddRange(files); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var observer = new FileReads();
        await using var audited = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(db.Database.GetDbConnection()).AddInterceptors(observer).Options);
        var service = new MediaFileService(audited); var ids = files.Select(x => x.Id).ToArray();
        Assert.True(exclude ? await service.SetAvailabilityAsync(ids, MediaFileAvailability.Excluded, token) : await service.RetryProbesAsync(ids, token));
        Assert.Equal(2, observer.Reads); Assert.False(audited.HasPendingChanges);
    }

    private sealed class FileReads : DbCommandInterceptor
    {
        public int Reads { get; private set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT", StringComparison.Ordinal) && command.CommandText.Contains("FROM \"MediaFiles\"", StringComparison.Ordinal))
            { Assert.NotNull(command.Transaction); Reads++; }
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
