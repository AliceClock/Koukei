using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data;

internal static class SqliteSearchIndex
{
    internal const string PersonIdentityIndexSql = "CREATE INDEX IF NOT EXISTS \"IX_People_NormalizedName_Id\" ON \"People\" (koukei_search_key(\"Name\"), \"Id\");";
    internal const string OrderingIndexesSql = """
        CREATE INDEX "IX_MediaItems_EffectiveSort_Id" ON "MediaItems" (COALESCE("ForcedSortName", "SortName", "Name"), "Id");
        CREATE INDEX "IX_MediaItems_Kind_EffectiveSort_Id" ON "MediaItems" ("ItemKind", COALESCE("ForcedSortName", "SortName", "Name"), "Id");
        CREATE INDEX "IX_People_EffectiveSort_Id" ON "People" (COALESCE("SortName", "Name"), "Id");
        CREATE INDEX "IX_Studios_EffectiveSort_Id" ON "Studios" (COALESCE("SortName", "Name"), "Id");
        CREATE UNIQUE INDEX "IX_Tags_NormalizedName" ON "Tags" (koukei_search_key("Name"));
        CREATE UNIQUE INDEX "IX_Genres_NormalizedName" ON "Genres" (koukei_search_key("Name"));
        """;
    internal static readonly string[] OrderingIndexNames = ["IX_MediaItems_EffectiveSort_Id", "IX_MediaItems_Kind_EffectiveSort_Id",
        "IX_People_EffectiveSort_Id", "IX_Studios_EffectiveSort_Id", "IX_Tags_NormalizedName", "IX_Genres_NormalizedName"];
    internal static readonly (string Source, string Fields)[] Sources =
    [
        ("MediaItems", "coalesce(Name,'') || ' ' || coalesce(SortName,'') || ' ' || coalesce(OriginalTitle,'') || ' ' || coalesce(Disambiguation,'')"),
        ("People", "coalesce(Name,'') || ' ' || coalesce(SortName,'') || ' ' || coalesce(Disambiguation,'')"),
        ("Studios", "coalesce(Name,'') || ' ' || coalesce(SortName,'') || ' ' || coalesce(Disambiguation,'')"),
        ("MediaFiles", "coalesce(Path,'')")
    ];
    public static string Normalize(string text) => text.Normalize(NormalizationForm.FormKC).Trim().ToUpperInvariant();

    public static string CreateSql(string source, string fields)
    {
        var value = fields;
        var columns = new List<string>();
        foreach (var field in new[] { "Name", "SortName", "OriginalTitle", "Disambiguation", "Path" })
        {
            if (fields.Contains("coalesce(" + field + ",", StringComparison.Ordinal)) columns.Add(field);
            value = value.Replace("coalesce(" + field + ",", "coalesce(new." + field + ",", StringComparison.Ordinal);
        }
        return $"""
            CREATE VIRTUAL TABLE "{source}Search" USING fts5(SearchText, tokenize='trigram');
            INSERT INTO "{source}Search"(rowid, SearchText) SELECT rowid, koukei_search_key({fields}) FROM "{source}";
            CREATE TRIGGER "{source}Search_Insert" AFTER INSERT ON "{source}" BEGIN
                INSERT INTO "{source}Search"(rowid, SearchText) VALUES(new.rowid, koukei_search_key({value}));
            END;
            CREATE TRIGGER "{source}Search_Update" AFTER UPDATE OF {string.Join(",", columns)} ON "{source}" BEGIN
                DELETE FROM "{source}Search" WHERE rowid=old.rowid;
                INSERT INTO "{source}Search"(rowid, SearchText) VALUES(new.rowid, koukei_search_key({value}));
            END;
            CREATE TRIGGER "{source}Search_Delete" AFTER DELETE ON "{source}" BEGIN
                DELETE FROM "{source}Search" WHERE rowid=old.rowid;
            END;
            """;
    }

    public static IQueryable<Guid> Match(KoukeiDbContext context, string source, string text)
    {
        if (!Sources.Any(x => x.Source == source)) throw new ArgumentException("Unknown search source.", nameof(source));
        var normalized = Normalize(text);
        var useTrigram = normalized.EnumerateRunes().Count() >= 3 && normalized.IndexOfAny(['%', '_']) < 0;
        // The source names come only from the fixed allowlist above; all user text is parameterized.
        // Keep FTS as the outer loop. Starting with the source table makes SQLite
        // probe the virtual table by rowid once for every entity, defeating trigram filtering.
        var sql = $"SELECT source.Id AS Value FROM \"{source}Search\" search CROSS JOIN \"{source}\" source WHERE source.rowid=search.rowid AND " +
            (useTrigram ? "search.SearchText LIKE {0}" : "instr(search.SearchText, {0}) > 0");
        return context.Database.SqlQueryRaw<Guid>(sql, useTrigram ? "%" + normalized + "%" : normalized);
    }

    public static IQueryable<Guid> MatchMedia(KoukeiDbContext context, string text)
    {
        var mediaIds = Match(context, "MediaItems", text);
        var fileIds = Match(context, "MediaFiles", text);
        return mediaIds.Union(context.VersionParts.Where(part => fileIds.Contains(part.FileId)).Select(part => part.Version.ItemId))
            .Union(context.MediaMetadataDocuments.Where(document => fileIds.Contains(document.FileId)).Select(document => document.ItemId));
    }
}
