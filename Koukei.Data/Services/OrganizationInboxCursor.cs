using System.Security.Cryptography;
using System.Text.Json;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;

namespace Koukei.Data.Services;

internal sealed record OrganizationInboxKey(Guid Id, DateTimeOffset Created);
internal sealed record OrganizationInboxCursor(int Version, string Scope, Guid Id, DateTimeOffset Created, int Total, int Offset)
{
    internal static string ScopeFor(MediaOrganizationQuery query) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            Items = query.ItemIds?.Distinct().Order().ToArray(), Search = query.SearchText?.Trim(),
            query.PrimaryCategory, query.ContentForm, query.OnlyUnclassified, query.LibraryId, query.RootId, query.OnlyUnmanaged, query.Family,
            Kinds = query.Kinds?.Distinct().Order().ToArray(),
            Confidences = query.Confidences?.Distinct().Order().ToArray(),
            Issues = query.IssueKinds?.Distinct().Order().ToArray(), query.IncludeResolved, query.IncludeAllPlayable
        })));

    internal static OrganizationInboxCursor? Read(MediaOrganizationQuery query)
    {
        if (query.Cursor is null) return null;
        try
        {
            if (query.Cursor.Length > 8192) throw new FormatException();
            var value = JsonSerializer.Deserialize<OrganizationInboxCursor>(Convert.FromBase64String(query.Cursor));
            if (value is null || value.Version != 1 || value.Scope != ScopeFor(query) ||
                value.Id == Guid.Empty || value.Total < 0 || value.Offset < 1) throw new FormatException();
            return value;
        }
        catch (Exception error) when (error is FormatException or JsonException)
        { throw new ArgumentException("The organization cursor is invalid or belongs to another query.", nameof(query), error); }
    }

    internal static string Create(MediaOrganizationQuery query, OrganizationInboxKey key, int total, int offset) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new OrganizationInboxCursor(1, ScopeFor(query), key.Id, key.Created, total, offset)));

    internal IQueryable<MediaItem> Apply(IQueryable<MediaItem> items) => items.Where(item =>
        item.DateCreated < Created || item.DateCreated == Created && SqliteQueryFunctions.AfterId(item.Id, Id));
}
