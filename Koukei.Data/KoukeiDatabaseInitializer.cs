using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;

namespace Koukei.Data;

internal sealed class KoukeiDatabaseInitializer(
    KoukeiDbContext context,
    KoukeiDataOptions options)
{
    public async Task EnsureReadyAsync(CancellationToken cancellationToken = default)
    {
        await DatabaseSchemaCompatibility.EnsureAsync(options.DatabasePath, cancellationToken);
        var migrations = context.Database.GetMigrations();

        if (migrations.Any())
        {
            await context.Database.MigrateAsync(cancellationToken);
            await KoukeiDatabase.ApplySqlitePragmasAsync(context, options, cancellationToken);
            await MarkInterruptedMetadataRefreshesAsync(cancellationToken);
            await InitializeMediaOrganizationAsync(cancellationToken);
            return;
        }

        await context.Database.EnsureCreatedAsync(cancellationToken);
        await KoukeiDatabase.ApplySqlitePragmasAsync(context, options, cancellationToken);
        await MarkInterruptedMetadataRefreshesAsync(cancellationToken);
        await InitializeMediaOrganizationAsync(cancellationToken);
    }

    public Task<bool> CanConnectAsync(CancellationToken cancellationToken = default)
    {
        return context.Database.CanConnectAsync(cancellationToken);
    }

    public Task<KoukeiSchemaVerificationResult> VerifySchemaAsync(CancellationToken cancellationToken = default)
    {
        return KoukeiSchemaVerifier.VerifySqliteAsync(options.DatabasePath, cancellationToken);
    }

    private async Task MarkInterruptedMetadataRefreshesAsync(CancellationToken cancellationToken)
    {
        var store = new Services.MetadataStore(context);
        await store.InterruptActiveRefreshJobsAsync(cancellationToken);
    }

    private async Task InitializeMediaOrganizationAsync(CancellationToken cancellationToken)
    {
        var queue = new Services.MediaOrganizationSuggestionTaskQueue(context);
        await queue.InterruptActiveAsync(cancellationToken);
        await queue.RequeueInterruptedAsync(cancellationToken);
    }
}
