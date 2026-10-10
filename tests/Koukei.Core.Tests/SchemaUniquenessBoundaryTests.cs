using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class SchemaUniquenessBoundaryTests
{
    [Theory]
    [InlineData("People")] [InlineData("Studios")] [InlineData("MediaItems")]
    [InlineData("Playlists")] [InlineData("MediaLibraries")]
    public async Task Additional_name_uniqueness_is_rejected_without_altering_the_database(string table)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        // Table names are a fixed test allowlist, never input from a user or a file.
        await db.Database.ExecuteSqlRawAsync($"CREATE UNIQUE INDEX UnexpectedNameIdentity ON \"{table}\"(Name)", token);
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        var errors = await SchemaDefinitionVerifier.CompareAsync(connection, token);
        Assert.Contains("Unique indexes: " + table, errors);
        await using var index = connection.CreateCommand();
        index.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name='UnexpectedNameIdentity'";
        Assert.Equal(1L, await index.ExecuteScalarAsync(token));
    }

    [Fact]
    public async Task Extra_nonunique_query_index_is_allowed()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        await db.Database.ExecuteSqlRawAsync("CREATE INDEX QueryTuning ON People(Name, Id)", token);
        Assert.Empty(await SchemaDefinitionVerifier.CompareAsync((SqliteConnection)db.Database.GetDbConnection(), token));
    }

    [Fact]
    public async Task Additional_inline_unique_constraint_is_detected_with_expected_indexes_restored()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        await using var table = connection.CreateCommand();
        table.CommandText = "SELECT sql FROM sqlite_master WHERE type='table' AND name='Playlists'";
        var original = (string)(await table.ExecuteScalarAsync(token))!;
        var definitions = new List<string>();
        await using (var query = connection.CreateCommand())
        {
            query.CommandText = "SELECT sql FROM sqlite_master WHERE tbl_name='Playlists' AND type IN ('index','trigger') AND sql IS NOT NULL ORDER BY name";
            await using var reader = await query.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) definitions.Add(reader.GetString(0));
        }
        await db.Database.ExecuteSqlRawAsync("DROP TABLE Playlists", token);
        var end = original.LastIndexOf(')');
        await db.Database.ExecuteSqlRawAsync(original.Insert(end, ", UNIQUE(Name)"), token);
        foreach (var definition in definitions) await db.Database.ExecuteSqlRawAsync(definition, token);
        Assert.Contains("Unique indexes: Playlists", await SchemaDefinitionVerifier.CompareAsync(connection, token));
    }
}
