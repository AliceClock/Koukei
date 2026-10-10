using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests.Infrastructure;

internal sealed class TestDatabase : IAsyncDisposable
{
    private readonly SqliteConnection _connection;

    private TestDatabase(SqliteConnection connection, KoukeiDbContext context)
    {
        _connection = connection;
        Context = context;
    }

    public KoukeiDbContext Context { get; }

    public static async Task<TestDatabase> CreateAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection)
            .EnableDetailedErrors()
            .Options;
        var context = new KoukeiDbContext(options);

        try
        {
            await context.Database.MigrateAsync();
            return new TestDatabase(connection, context);
        }
        catch
        {
            await context.DisposeAsync();
            await connection.DisposeAsync();
            throw;
        }
    }

    private static readonly Lazy<Task<TestDatabase>> Template = new(CreateAsync);
    private static readonly SemaphoreSlim TemplateGate = new(1, 1);

    /// <summary>For behavior tests only. Migration and database identity tests use CreateAsync.</summary>
    public static async Task<TestDatabase> CreateFromTemplateAsync(CancellationToken token = default)
    {
        var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync(token);
        var context = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection).EnableDetailedErrors().Options);
        try {
            await CopyTemplateIntoAsync(connection, token);
            return new TestDatabase(connection, context);
        } catch {
            await context.DisposeAsync();
            await connection.DisposeAsync();
            throw;
        }
    }

    public static async Task CopyTemplateIntoAsync(SqliteConnection connection, CancellationToken token = default)
    {
        var template = await Template.Value.WaitAsync(token);
        await TemplateGate.WaitAsync(token);
        try { template._connection.BackupDatabase(connection); }
        finally { TemplateGate.Release(); }
        // Do not share a library identity across independently owned databases.
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE DatabaseIdentities SET OriginId = $origin";
        command.Parameters.AddWithValue("$origin", Guid.NewGuid());
        await command.ExecuteNonQueryAsync(token);
    }

    public async ValueTask DisposeAsync()
    {
        await Context.DisposeAsync();
        await _connection.DisposeAsync();
    }
}

