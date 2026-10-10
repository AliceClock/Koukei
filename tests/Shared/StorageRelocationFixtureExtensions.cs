using Koukei.Application.Models;
using Koukei.Application.Services;
namespace Koukei.Tests.Shared;
internal static class StorageRelocationFixtureExtensions
{
    internal static async Task<StorageLocation> RelocateFixtureAsync(this IStorageLocationBus bus, Guid id, long revision, string path, CancellationToken token)
    {
        StorageLocation? row = null; StorageLocationCursor? cursor = null;
        do { var page = await bus.GetAsync(cursor, token); row = page.Items.FirstOrDefault(x => x.Id == id); cursor = page.NextCursor; } while (row is null && cursor is not null);
        if (row is null || row.Revision != revision) throw new StorageLocationConflictException();
        return await bus.RelocateAsync(await bus.ConfirmRelocationAsync(row.Original!, path, token), token);
    }
}
