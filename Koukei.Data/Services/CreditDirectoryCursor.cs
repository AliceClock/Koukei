using System.Security.Cryptography;
using System.Text.Json;
using Koukei.Data.Dtos;

namespace Koukei.Data.Services;

internal sealed record CreditDirectoryCursor(int Version, string Scope, string Name, int WorkCount, Guid Id, int Total, int Offset)
{
    private static string ScopeFor(bool people, CreditDirectoryQuery query) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { people, Search = SqliteSearchIndex.Normalize(query.SearchText ?? ""),
            query.IncludeUnlinked, query.SortByWorkCount, query.Descending })));

    internal static CreditDirectoryCursor? Read(bool people, CreditDirectoryQuery query)
    {
        if (query.Cursor is null) return null;
        try
        {
            if (query.Cursor.Length > 8192) throw new FormatException();
            var value = JsonSerializer.Deserialize<CreditDirectoryCursor>(Convert.FromBase64String(query.Cursor));
            if (value is null || value.Version != 1 || value.Scope != ScopeFor(people, query) ||
                value.Name is null || value.Id == Guid.Empty || value.WorkCount < 0 || value.Total < 0 || value.Offset < 1)
                throw new FormatException();
            return value;
        }
        catch (Exception error) when (error is FormatException or JsonException)
        { throw new ArgumentException("The directory cursor is invalid or belongs to another query.", nameof(query), error); }
    }

    internal static string Create(bool people, CreditDirectoryQuery query, CreditIdentity last, int total, int offset) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new CreditDirectoryCursor(1, ScopeFor(people, query),
            last.SortName ?? last.Name, last.WorkCount, last.Id, total, offset)));

    internal IQueryable<CreditIdentity> Apply(IQueryable<CreditIdentity> items, CreditDirectoryQuery query)
    {
        var name = Name;
        var id = Id;
        var count = WorkCount;
        if (query.SortByWorkCount)
            return items.Where(item => (query.Descending ? item.WorkCount < count : item.WorkCount > count) ||
                item.WorkCount == count && (string.Compare(item.SortName ?? item.Name, name) > 0 ||
                    (item.SortName ?? item.Name) == name && item.Id.CompareTo(id) > 0));
        return query.Descending
            ? items.Where(item => string.Compare(item.SortName ?? item.Name, name) < 0 ||
                (item.SortName ?? item.Name) == name && item.Id.CompareTo(id) > 0)
            : items.Where(item => string.Compare(item.SortName ?? item.Name, name) > 0 ||
                (item.SortName ?? item.Name) == name && item.Id.CompareTo(id) > 0);
    }
}
