using Koukei.Core.Tests.Infrastructure;
using System.Data.Common;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class OrganizationUndoEvidenceBatchTests
{
    [Fact]
    public async Task Automatic_undo_batches_current_evidence_and_preserves_missing_evidence_and_atomic_retry()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var observer = new EvidenceObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection).EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var movies = Enumerable.Range(0, 401).Select(i => new Movie { Name = "Movie " + i }).ToArray();
        db.AddRange(movies);
        db.AddRange(movies.Select(movie => new MediaOrganizationEvidence
        { ItemId = movie.Id, Fingerprint = "original-" + movie.Id, PayloadJson = "{}" }));
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db);
        var automatic = await service.AutoResolveAsync(new() { ItemIds = movies.Select(x => x.Id).ToArray() });
        Assert.Equal(401, automatic.KeptIndependentCount);
        Assert.NotNull(automatic.OperationId);
        await db.MediaOrganizationEvidences.Where(x => x.ItemId == movies[0].Id).ExecuteDeleteAsync();
        await db.MediaOrganizationEvidences.ExecuteUpdateAsync(update => update.SetProperty(x => x.Fingerprint, "current-evidence"));
        observer.FailBatch = 2;
        await Assert.ThrowsAsync<InjectedFailure>(() => service.UndoPreparedAsync(new() { OperationId = automatic.OperationId.Value }));
        Assert.Equal(2, observer.Reads);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(1, await db.MediaOrganizationOperations.CountAsync());
        Assert.False(await db.MediaOrganizationResolutions.AnyAsync(x => x.Origin == MediaOrganizationResolutionOrigin.User));
        observer.Reads = 0; observer.FailBatch = null;
        var undone = await service.UndoPreparedAsync(new() { OperationId = automatic.OperationId.Value });
        Assert.Equal(401, undone.CommittedCount); Assert.Equal(0, undone.ExcludedCount);
        Assert.Equal(2, observer.Reads);
        var resolutions = await db.MediaOrganizationResolutions.AsNoTracking().ToDictionaryAsync(x => x.ItemId);
        foreach (var movie in movies)
        {
            var resolution = resolutions[movie.Id];
            Assert.Equal(MediaOrganizationResolutionKind.KeepCurrent, resolution.Kind);
            Assert.Equal(MediaOrganizationResolutionOrigin.User, resolution.Origin);
            Assert.Equal(movie.Id == movies[0].Id ? "" : "current-evidence", resolution.EvidenceFingerprint);
            Assert.Equal(undone.OperationId, resolution.OperationId);
        }
        Assert.Equal(400, await db.MediaOrganizationEvidences.CountAsync());
        // A subsequent automatic pass must respect the user KeepCurrent decisions.
        var repeated = await service.AutoResolveAsync(new() { ItemIds = movies.Select(x => x.Id).ToArray() });
        Assert.Null(repeated.OperationId);
        Assert.Equal(2, await db.MediaOrganizationOperations.CountAsync());
    }

    private sealed class InjectedFailure : Exception;
    private sealed class EvidenceObserver : DbCommandInterceptor
    {
        public int Reads;
        public int? FailBatch;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("Koukei organization: undo evidence batch", StringComparison.Ordinal))
            {
                Assert.DoesNotContain("PayloadJson", command.CommandText, StringComparison.Ordinal);
                Assert.DoesNotContain("JOIN", command.CommandText, StringComparison.Ordinal);
                if (++Reads == FailBatch) throw new InjectedFailure();
            }
            return ValueTask.FromResult(result);
        }
    }
}
