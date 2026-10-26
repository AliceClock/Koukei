using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data;

internal static class SchemaDefinitionVerifier
{
    public static async Task<IReadOnlyList<string>> CompareAsync(SqliteConnection actual, CancellationToken token)
    {
        SqliteQueryFunctions.Register(actual);
        await using var expected = new SqliteConnection("Data Source=:memory:");
        await expected.OpenAsync(token);
        await using var model = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(expected).Options);
        await model.Database.EnsureCreatedAsync(token);
        await model.Database.ExecuteSqlRawAsync(SqliteMediaRoots.CreateSql, token);
        await model.Database.ExecuteSqlRawAsync(SqliteHierarchyConstraints.CreateSql, token);
        await model.Database.ExecuteSqlRawAsync(SqliteArtworkLifecycle.CreateSql, token);
        await model.Database.ExecuteSqlRawAsync(SqliteFileAttachmentConstraints.CreateSql, token);
        await model.Database.ExecuteSqlRawAsync(SqliteSearchIndex.OrderingIndexesSql, token);
        await model.Database.ExecuteSqlRawAsync(SqliteSearchIndex.PersonIdentityIndexSql, token);
        await model.Database.ExecuteSqlRawAsync(SqliteAttentionIndexes.CreateSql, token);
        await model.Database.ExecuteSqlRawAsync(SqliteStorageLocations.CreateSql, token);
        foreach (var (source, fields) in SqliteSearchIndex.Sources)
            await model.Database.ExecuteSqlRawAsync(source == "MediaFiles" ? SqliteStorageLocations.SearchSql : SqliteSearchIndex.CreateSql(source, fields), token);
        await model.Database.ExecuteSqlRawAsync(SqliteAggregateInvariants.CreateSql, token);
        await model.Database.ExecuteSqlRawAsync(SqliteMediaSourceIdentity.CreateSql, token);
        await model.Database.ExecuteSqlRawAsync(SqliteSourceIdentityInvariants.CreateSql, token);
        await model.Database.ExecuteSqlRawAsync(SqliteCreditRoleInvariant.CreateSql, token);
        await model.Database.ExecuteSqlRawAsync(SqliteClassificationInvariants.CreateSql, token);
        await model.Database.ExecuteSqlRawAsync(SqliteEpisodeNumberingConstraints.CreateSql, token);
        var errors = new List<string>();
        await CompareRowsAsync("SELECT name,sql FROM sqlite_master WHERE type='trigger' AND name LIKE 'EpisodeNumbering_%' ORDER BY name", "Episode numbering invariants");
        await CompareRowsAsync("SELECT name,sql FROM sqlite_master WHERE type='trigger' AND name LIKE 'Classification_%' ORDER BY name", "Classification invariants");
        await CompareRowsAsync("SELECT name,sql FROM sqlite_master WHERE type='trigger' AND name LIKE 'CreditRole_Normalization_%' ORDER BY name", "Credit role normalization");
        await CompareRowsAsync("SELECT name,sql FROM sqlite_master WHERE type='trigger' AND name LIKE 'SourceIdentity_%' ORDER BY name", "Source identity invariants");
        await CompareRowsAsync("SELECT name,sql FROM sqlite_master WHERE type='trigger' AND name LIKE 'MediaSourceIdentity_Qualification_%' ORDER BY name", "Media source qualification");
        await CompareRowsAsync("SELECT name,sql FROM sqlite_master WHERE type='trigger' AND name LIKE 'AggregateInvariant_%' ORDER BY name", "Aggregate invariants");
        var actualTables = await RowsAsync(actual, "SELECT name FROM sqlite_master WHERE type='table'", token);
        if (actualTables.Contains("MediaItems"))
        {
            var columns = await RowsAsync(actual, "SELECT name FROM pragma_table_info('MediaItems')", token);
            if (new[] { "EpisodeNumberText", "EpisodeType", "AirsBeforeSeasonNumber", "AirsBeforeEpisodeNumber", "AirsAfterSeasonNumber", "AirsAfterEpisodeNumber" }.All(columns.Contains))
            {
                var invalid = await RowsAsync(actual, "SELECT COUNT(*) FROM MediaItems WHERE " + SqliteEpisodeNumberingConstraints.InvalidRule.Replace("NEW.", ""), token);
                if (invalid.SingleOrDefault() != "0") errors.Add("Invalid episode numbering values");
            }
        }
        if (actualTables.Contains("ItemPeople"))
        {
            var creditColumns = await RowsAsync(actual, "SELECT name FROM pragma_table_info('ItemPeople')", token);
            if (new[] { "RoleName", "RoleNameKey", "CreditedAs" }.All(creditColumns.Contains))
            {
                var invalidCredits = await RowsAsync(actual, $"SELECT COUNT(*) FROM ItemPeople WHERE {SqliteCreditRoleInvariant.InvalidRule("")}", token);
                if (invalidCredits.SingleOrDefault() != "0") errors.Add("Invalid credit role normalization values");
            }
        }
        foreach (var (table, field, rule) in SqliteAggregateInvariants.Rules)
        {
            if (!actualTables.Contains(table)) continue;
            var columns = await RowsAsync(actual, $"SELECT name FROM pragma_table_info('{table}')", token);
            if (!columns.Contains(field)) continue;
            var invalid = await RowsAsync(actual, $"SELECT COUNT(*) FROM {table} WHERE {rule.Replace("NEW.", "")}", token);
            if (invalid.SingleOrDefault() != "0") errors.Add("Invalid aggregate values: " + table + "." + field);
        }
        await CompareRowsAsync("SELECT name,sql FROM sqlite_master WHERE (type='trigger' AND name LIKE 'FileLocations_%') OR (type='view' AND name='MediaFileLocations') ORDER BY name", "File locations");
        await CompareRowsAsync("SELECT name,sql FROM sqlite_master WHERE type='trigger' AND name LIKE 'FileAttachments_Cycle%' ORDER BY name", "File attachment cycles");
        await CompareRowsAsync("SELECT name,sql FROM sqlite_master WHERE type='trigger' AND name LIKE '%_ReferenceState_%' ORDER BY name", "Artwork reference lifecycle");
        await CompareRowsAsync("SELECT name,sql FROM sqlite_master WHERE type='view' AND name='MediaRoots'", "Ancestor view definition");
        var tables = await RowsAsync(expected, "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'", token);
        foreach (var table in tables)
        {
            var quoted = "'" + table.Replace("'", "''") + "'";
            var expectedTableSql = string.Join("", await RowsAsync(expected, $"SELECT sql FROM sqlite_master WHERE type='table' AND name={quoted}", token));
            var actualTableSql = string.Join("", await RowsAsync(actual, $"SELECT sql FROM sqlite_master WHERE type='table' AND name={quoted}", token));
            if (!SqliteCheckDefinitions.Read(expectedTableSql).SequenceEqual(SqliteCheckDefinitions.Read(actualTableSql)))
                errors.Add("Check constraints: " + table);
            // Ignore physical column order and historical default clauses; compare the storage contract.
            await CompareRowsAsync($"SELECT name,type,\"notnull\",pk FROM pragma_table_info({quoted}) ORDER BY name", "Columns: " + table);
            await CompareRowsAsync($"SELECT \"table\",\"from\",\"to\",on_update,on_delete,match FROM pragma_foreign_key_list({quoted}) ORDER BY \"from\",\"to\"", "Foreign keys: " + table);
            // Additional uniqueness changes business identity even when every expected index still exists.
            // Non-unique tuning indexes are harmless; unexpected unique indexes/inline UNIQUE constraints are not.
            await CompareRowsAsync($"SELECT name FROM pragma_index_list({quoted}) WHERE \"unique\"=1 AND origin<>'pk' ORDER BY name", "Unique indexes: " + table);
            var indexes = await RowsAsync(expected, $"SELECT name FROM pragma_index_list({quoted}) WHERE origin='c' OR (\"unique\"=1 AND origin<>'pk') ORDER BY name", token);
            foreach (var index in indexes)
            {
                var quotedIndex = "'" + index.Replace("'", "''") + "'";
                await CompareRowsAsync($"SELECT \"unique\",partial FROM pragma_index_list({quoted}) WHERE name={quotedIndex}", "Index flags: " + index);
                await CompareRowsAsync($"SELECT name,desc,coll,\"key\" FROM pragma_index_xinfo({quotedIndex}) ORDER BY seqno", "Index columns: " + index);
                // Includes any partial-index predicate, not just its name.
                var expectedSql = await RowsAsync(expected, $"SELECT sql FROM sqlite_master WHERE type='index' AND name={quotedIndex}", token);
                var actualSql = await RowsAsync(actual, $"SELECT sql FROM sqlite_master WHERE type='index' AND name={quotedIndex}", token);
                if (!expectedSql.Select(Normalize).SequenceEqual(actualSql.Select(Normalize))) errors.Add("Index definition: " + index);
            }
        }
        foreach (var (source, _) in SqliteSearchIndex.Sources)
        {
            var pattern = source + "Search%";
            var expectedSql = await RowsAsync(expected, $"SELECT name,sql FROM sqlite_master WHERE (type='trigger' OR type='table') AND name LIKE '{pattern}' ORDER BY name", token);
            var actualSql = await RowsAsync(actual, $"SELECT name,sql FROM sqlite_master WHERE (type='trigger' OR type='table') AND name LIKE '{pattern}' ORDER BY name", token);
            if (!expectedSql.Select(Normalize).SequenceEqual(actualSql.Select(Normalize))) errors.Add("Search definition: " + source);
        }
        try { await Services.DatabaseArchiveService.VerifyAsync(actual, token); }
        catch (InvalidDataException error) { errors.Add(error.Message); }
        var triggerQuery = "SELECT name,sql FROM sqlite_master WHERE type='trigger' AND name LIKE 'MediaMembership_%' ORDER BY name";
        if (!(await RowsAsync(expected, triggerQuery, token)).Select(Normalize).SequenceEqual((await RowsAsync(actual, triggerQuery, token)).Select(Normalize)))
            errors.Add("Containment cycle constraints");
        return errors.Distinct().ToArray();

        async Task CompareRowsAsync(string query, string label)
        {
            if (!(await RowsAsync(expected, query, token)).SequenceEqual(await RowsAsync(actual, query, token))) errors.Add(label);
        }
    }

    private static string Normalize(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c != '"')).TrimEnd(';');

    private static async Task<List<string>> RowsAsync(SqliteConnection connection, string sql, CancellationToken token)
    {
        await using var command = connection.CreateCommand(); command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<string>();
        while (await reader.ReadAsync(token))
            rows.Add(string.Join("\u001f", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "<null>" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
        return rows;
    }
}

