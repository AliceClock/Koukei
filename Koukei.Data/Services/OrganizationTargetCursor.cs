using System.Security.Cryptography;
using System.Text.Json;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;

namespace Koukei.Data.Services;

internal sealed record OrganizationTargetKey(Guid Id, string SortName);
internal sealed record OrganizationTargetCursor(int Version, string Scope, Guid Id, string SortName, int Total, int Offset)
{
    private static string ScopeFor(MediaOrganizationTargetQuery query) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { query.Kind, query.LibraryId, query.OnlyUnmanaged,
            query.ParentCollectionId, Search = query.SearchText?.Trim() })));

    internal static OrganizationTargetCursor? Read(MediaOrganizationTargetQuery query)
    {
        if (query.Cursor is null) return null;
        try
        {
            if (query.Cursor.Length > 8192) throw new FormatException();
            var value = JsonSerializer.Deserialize<OrganizationTargetCursor>(Convert.FromBase64String(query.Cursor));
            if (value is null || value.Version != 1 || value.Scope != ScopeFor(query) || value.SortName is null ||
                value.Id == Guid.Empty || value.Total < 0 || value.Offset < 1) throw new FormatException();
            return value;
        }
        catch (Exception error) when (error is FormatException or JsonException)
        { throw new ArgumentException("The organization target cursor is invalid or belongs to another query.", nameof(query), error); }
    }

    internal static string Create(MediaOrganizationTargetQuery query, OrganizationTargetKey last, int total, int offset) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new OrganizationTargetCursor(1, ScopeFor(query), last.Id, last.SortName, total, offset)));

    internal IQueryable<MediaItem> Apply(IQueryable<MediaItem> items) => items.Where(item =>
        SqliteQueryFunctions.AfterText(item.ForcedSortName ?? item.SortName ?? item.Name, SortName) ||
        (item.ForcedSortName ?? item.SortName ?? item.Name) == SortName && SqliteQueryFunctions.AfterId(item.Id, Id));
}
