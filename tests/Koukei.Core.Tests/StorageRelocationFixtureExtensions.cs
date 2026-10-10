using Koukei.Data.Services;
namespace Koukei.Core.Tests;
internal static class StorageRelocationFixtureExtensions
{
    internal static async Task<StorageLocationState> RelocateFixtureAsync(this StorageLocationStore store, Guid id, long revision, string path, CancellationToken token)
    {
        var source = await store.ReadRelocationSourceAsync(id, revision, token);
        var original = await store.ConfirmRelocationAsync(source, path, token);
        return await store.RelocateAsync(original, token);
    }
}
