using System.Security.Cryptography;
using System.Text.Json;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;

namespace Koukei.Data.Services;

internal sealed record CreditWorkPageKey(Guid Id, int? Year, string Name);

internal sealed record CreditWorksCursor(int Version, string Scope, Guid Id, int? Year, string Name, int Total, int Offset)
{
    private static string ScopeFor(bool people, Guid id, CreditWorksQuery query) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        { people, id, Search = SqliteSearchIndex.Normalize(query.SearchText ?? ""), query.Family, query.Section })));

    internal static CreditWorksCursor? Read(bool people, Guid id, CreditWorksQuery query)
    {
        if (query.Cursor is null) return null;
        try
        {
            if (query.Cursor.Length > 8192) throw new FormatException();
            var cursor = JsonSerializer.Deserialize<CreditWorksCursor>(Convert.FromBase64String(query.Cursor));
            if (cursor is null || cursor.Version != 1 || cursor.Scope != ScopeFor(people, id, query) ||
                cursor.Id == Guid.Empty || cursor.Name is null || cursor.Total < 0 || cursor.Offset < 1)
                throw new FormatException();
            return cursor;
        }
        catch (Exception error) when (error is FormatException or JsonException)
        { throw new ArgumentException("The works cursor is invalid or belongs to another query.", nameof(query), error); }
    }

    internal static string Create(bool people, Guid id, CreditWorksQuery query, CreditWorkPageKey last, int total, int offset) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new CreditWorksCursor(1,
            ScopeFor(people, id, query), last.Id, last.Year, last.Name, total, offset)));

    internal IQueryable<MediaItem> Apply(IQueryable<MediaItem> items) => items.Where(item =>
        Year.HasValue && (item.ProductionYear == null || item.ProductionYear < Year) ||
        item.ProductionYear == Year &&
        (SqliteQueryFunctions.AfterText(item.ForcedSortName ?? item.SortName ?? item.Name, Name) ||
         (item.ForcedSortName ?? item.SortName ?? item.Name) == Name && SqliteQueryFunctions.AfterId(item.Id, Id)));
}
