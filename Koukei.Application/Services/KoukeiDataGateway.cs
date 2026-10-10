using Koukei.Application.Models;
using Koukei.Data;

namespace Koukei.Application.Services;

internal sealed class KoukeiDataGateway(KoukeiDatabaseInitializer initializer, LocalMetadataExportBus exports) : IKoukeiDataGateway
{
    public async Task EnsureReadyAsync(CancellationToken cancellationToken = default)
    {
        await initializer.EnsureReadyAsync(cancellationToken);
        await exports.FlushAsync(cancellationToken);
    }

    public Task<bool> CanConnectAsync(CancellationToken cancellationToken = default)
    {
        return initializer.CanConnectAsync(cancellationToken);
    }

    public async Task<KoukeiSchemaStatus> VerifySchemaAsync(CancellationToken cancellationToken = default)
    {
        var result = await initializer.VerifySchemaAsync(cancellationToken);
        return new KoukeiSchemaStatus
        {
            MissingTables = result.MissingTables,
            MissingIndexes = result.MissingIndexes,
            MissingUniqueIndexes = result.MissingUniqueIndexes,
            InvalidDefinitions = result.InvalidDefinitions
        };
    }
}
