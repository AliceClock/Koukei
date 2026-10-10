using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class SchemaCheckBoundaryTests
{
    [Fact]
    public async Task Additional_check_is_rejected_even_with_all_expected_definitions_preserved()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        await RebuildAsync(db, "Playlists", original => original.Insert(original.LastIndexOf(')'), ", CHECK(length(Name)<=10)"), token);
        var errors = await SchemaDefinitionVerifier.CompareAsync(connection, token);
        Assert.Contains("Check constraints: Playlists", errors);
        Assert.DoesNotContain(errors, error => error.StartsWith("Index ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Equivalent_required_checks_with_comments_and_quoted_identifiers_are_accepted()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        await RebuildAsync(db, "StorageRoots", original =>
        {
            Assert.Contains("CHECK (Revision > 0)", original);
            return original.Replace("CHECK (Revision > 0)", "check ([Revision] > 0 /* equivalent */)", StringComparison.Ordinal);
        }, token);
        Assert.Empty(await SchemaDefinitionVerifier.CompareAsync((SqliteConnection)db.Database.GetDbConnection(), token));
    }

    private static async Task RebuildAsync(KoukeiDbContext db, string name, Func<string, string> transform, CancellationToken token)
    {
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        await using var table = connection.CreateCommand();
        table.CommandText = "SELECT sql FROM sqlite_master WHERE type='table' AND name=$name";
        table.Parameters.AddWithValue("$name", name);
        var original = (string)(await table.ExecuteScalarAsync(token))!;
        var replacement = transform(original);
        var definitions = new List<string>();
        await using (var query = connection.CreateCommand())
        {
            query.CommandText = "SELECT sql FROM sqlite_master WHERE tbl_name=$name AND type IN ('index','trigger') AND sql IS NOT NULL ORDER BY name";
            query.Parameters.AddWithValue("$name", name);
            await using var reader = await query.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) definitions.Add(reader.GetString(0));
        }
        await using var drop = connection.CreateCommand();
        drop.CommandText = "DROP TABLE \"" + name.Replace("\"", "\"\"") + "\"";
        await drop.ExecuteNonQueryAsync(token);
        await db.Database.ExecuteSqlRawAsync(replacement, token);
        foreach (var definition in definitions) await db.Database.ExecuteSqlRawAsync(definition, token);
    }

    [Fact]
    public void Expressions_ignore_comments_quotation_style_case_and_order_but_preserve_literals()
    {
        var first = SqliteCheckDefinitions.Read("CREATE TABLE t (Name TEXT DEFAULT 'CHECK (fake)', CHECK(instr(Name, 'x) y')>0), CHECK(Name <> 'a  b'))");
        var same = SqliteCheckDefinitions.Read("CREATE TABLE t ([Name] TEXT, /*CHECK (0)*/ check([Name] <> 'a  b'), CHECK (INSTR(\"Name\",'x) y') > 0)) -- CHECK (1)");
        Assert.Equal(2, first.Count); Assert.Equal(first, same);
        Assert.NotEqual(first, SqliteCheckDefinitions.Read("CREATE TABLE t (Name TEXT, CHECK(instr(Name, 'x) y')>0), CHECK(Name <> 'a b'))"));
    }

    [Fact]
    public void Quoted_identifiers_and_escaped_quotes_do_not_introduce_phantom_checks()
    {
        Assert.Empty(SqliteCheckDefinitions.Read("CREATE TABLE t (\"CHECK\" TEXT DEFAULT 'a''CHECK (x)', note TEXT /* CHECK (1) */)"));
        Assert.Single(SqliteCheckDefinitions.Read("CREATE TABLE t (n TEXT, CHECK(n<> 'a''b) CHECK (x)'))"));
    }

    [Theory]
    [InlineData("CREATE TABLE t (CHECK ((1))")] // This expression is balanced even though the outer table is not.
    public void Balanced_expression_is_independent_of_outer_ddl(string sql) => Assert.Single(SqliteCheckDefinitions.Read(sql));

    [Theory]
    [InlineData("CREATE TABLE t (CHECK ((1)")]
    [InlineData("CREATE TABLE t (CHECK (n <> 'unterminated)")]
    [InlineData("CREATE TABLE t (/* unterminated")]
    public void Malformed_definitions_fail_validation(string sql) => Assert.Throws<InvalidDataException>(() => SqliteCheckDefinitions.Read(sql));
}
