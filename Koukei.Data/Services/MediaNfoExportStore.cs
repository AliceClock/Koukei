using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed record PendingNfoExport(Guid Id, Guid ItemId);

internal sealed class MediaNfoExportStore(KoukeiDbContext context)
{
    internal bool HasTransaction => context.Database.CurrentTransaction is not null;
    internal string DatabaseKey => context.Database.GetDbConnection().DataSource is "" or ":memory:"
        ? context.ContextId.InstanceId.ToString() : Path.GetFullPath(context.Database.GetDbConnection().DataSource);

    internal void RequireCommittedContext()
    {
        if (HasTransaction || context.HasPendingChanges)
            throw new InvalidOperationException("NFO export requires a committed context without an active transaction or pending draft.");
    }

    public async Task<IReadOnlyList<PendingNfoExport>> ReadAsync(Guid? itemId, CancellationToken token)
    {
        RequireCommittedContext();
        return await context.MediaNfoExports.AsNoTracking().Where(x => itemId == null || x.ItemId == itemId)
            .OrderBy(x => x.LastAttemptAt).ThenBy(x => x.RequestedAt).ThenBy(x => x.Id)
            .Take(60).Select(x => new PendingNfoExport(x.Id, x.ItemId)).ToArrayAsync(token);
    }

    public async Task MarkAttemptAsync(Guid id, CancellationToken token)
    {
        RequireCommittedContext();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await context.MediaNfoExports.Where(x => x.Id == id).ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.LastAttemptAt, now).SetProperty(x => x.Attempts, x => x.Attempts + 1), token);
    }

    public async Task CompleteAsync(IReadOnlyCollection<Guid> ids, CancellationToken token)
    {
        RequireCommittedContext();
        // Delete only the immutable requests actually exported, never a later request for the same item.
        await context.MediaNfoExports.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync(token);
    }
}
