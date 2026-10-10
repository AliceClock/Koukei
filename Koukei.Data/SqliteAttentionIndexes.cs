namespace Koukei.Data;

internal static class SqliteAttentionIndexes
{
    internal const string CreateSql = """
        CREATE INDEX "IX_MediaFiles_AttentionOrder" ON "MediaFiles"
        (COALESCE("LastProbeAt", "DateDiscovered") DESC, koukei_search_key("FileName"), "Id")
        WHERE "Availability" <> 3 AND "ProbeStatus" <> 1;
        """;
}
