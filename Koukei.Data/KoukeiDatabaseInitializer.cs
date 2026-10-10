using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;

namespace Koukei.Data;

internal sealed class KoukeiDatabaseInitializer(
    KoukeiDbContext context,
    KoukeiDataOptions options)
{
    public async Task EnsureReadyAsync(CancellationToken cancellationToken = default)
    {
        // This schema changes identity and relationship semantics. Never apply it to an
        // existing library implicitly; the archive-and-rebuild workflow owns that step.
        if (File.Exists(options.DatabasePath))
        {
            var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken)).ToArray();
            if (!applied.Any(x => x.EndsWith("_RebuiltDatabaseBaseline", StringComparison.Ordinal)))
            {
                await using var inspection = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = options.DatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false
                }.ToString());
                await inspection.OpenAsync(cancellationToken);
                SqliteQueryFunctions.Register(inspection);
                await using var command = inspection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory'";
                var tableCount = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
                if (applied.Length > 0 || tableCount > 0)
                    throw new DatabaseRebuildRequiredException(options.DatabasePath);
            }
        }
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
