using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

/// <summary>Keep related queries on one snapshot without saving tracked drafts or owning a caller's transaction.</summary>
internal static class DataReadSnapshot
{
    public static async Task<T> RunAsync<T>(KoukeiDbContext context, Func<Task<T>> read, CancellationToken token)
    {
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(token) : null;
        var value = await read();
        if (owned is not null) await owned.CommitAsync(token);
        return value;
    }
}
