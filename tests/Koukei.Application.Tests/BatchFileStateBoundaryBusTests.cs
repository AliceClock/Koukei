using Koukei.Application;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Availability = Koukei.Data.Enums.MediaFileAvailability;
using ProbeStatus = Koukei.Data.Enums.MediaFileProbeStatus;

namespace Koukei.Application.Tests;

public sealed class BatchFileStateBoundaryBusTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task Notifications_follow_actual_own_commit_and_retries_preserve_outer_work(bool borrow, bool exclude)
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory("batch-file-state-boundary");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var files = new[] { new MediaFile { Path = Path.Combine(temp.Path, "first.mkv"), ProbeStatus = ProbeStatus.Failed, ProbeError = "Failed" },
            new MediaFile { Path = Path.Combine(temp.Path, "second.mkv"), ProbeStatus = ProbeStatus.Failed, ProbeError = "Failed" } };
        db.AddRange(files); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var ids = files.Select(x => x.Id).ToArray(); var bus = scope.ServiceProvider.GetRequiredService<IMediaAttentionBus>();
        var changes = provider.GetRequiredService<MediaContentChangeNotifier>(); var before = changes.Revision;
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectAttentionState BEFORE UPDATE ON MediaFiles WHEN (SELECT count(*) FROM MediaFiles WHERE ProbeStatus = 1 OR Availability = 3) > 0 BEGIN SELECT RAISE(ABORT, 'attention failure'); END", token);
        Task Save() => exclude ? bus.ExcludeFilesAsync(ids, token) : bus.RetryProbeAsync(ids, token);
        var failure = await Assert.ThrowsAsync<DbUpdateException>(Save); Assert.Contains("attention failure", failure.ToString());
        Assert.Equal(before, changes.Revision); Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        Assert.All(await db.MediaFiles.AsNoTracking().ToArrayAsync(token), x => { Assert.Equal(ProbeStatus.Failed, x.ProbeStatus); Assert.NotEqual(Availability.Excluded, x.Availability); });
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectAttentionState", token); await Save();
        Assert.Equal(before + (borrow ? 0 : 1), changes.Revision);
        await Save(); Assert.Equal(before + (borrow ? 0 : 1), changes.Revision);
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
            Assert.All(await db.MediaFiles.AsNoTracking().ToArrayAsync(token), x => { Assert.Equal(ProbeStatus.Failed, x.ProbeStatus); Assert.NotEqual(Availability.Excluded, x.Availability); });
            Assert.Equal(before, changes.Revision);
        }
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        await Assert.ThrowsAsync<InvalidOperationException>(Save);
        Assert.Equal(EntityState.Added, db.Entry(draft).State); Assert.Equal(before + (borrow ? 0 : 1), changes.Revision);
        Assert.False(await db.MediaLibraries.AsNoTracking().AnyAsync(x => x.Id == draft.Id, token));
    }
}
