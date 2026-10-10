using System.Security.Cryptography;
using System.Text.Json;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;

namespace Koukei.Data.Services;

internal sealed record OrganizationSuggestionCursor(int Version, string Scope, Guid Id, DateTimeOffset Created, int Total, int Offset)
{
    private static string ScopeFor(MediaOrganizationSuggestionInputQuery query) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { Kind = "suggestion-input", Items = query.ItemIds?.Distinct().Order().ToArray(),
            Inbox = query.ItemIds is null ? OrganizationInboxCursor.ScopeFor(query.InboxQuery ?? new() { IncludeResolved = true }) : null })));

    internal static OrganizationSuggestionCursor? Read(MediaOrganizationSuggestionInputQuery query)
    {
        if (query.Cursor is null) return null;
        try
        {
            if (query.Cursor.Length > 8192) throw new FormatException();
            var value = JsonSerializer.Deserialize<OrganizationSuggestionCursor>(Convert.FromBase64String(query.Cursor));
            if (value is null || value.Version != 1 || value.Scope != ScopeFor(query) || value.Id == Guid.Empty ||
                value.Total < 0 || value.Offset < 1) throw new FormatException();
            return value;
        }
        catch (Exception error) when (error is FormatException or JsonException)
        { throw new ArgumentException("The suggestion input cursor is invalid or belongs to another query.", nameof(query), error); }
    }

    internal static string Create(MediaOrganizationSuggestionInputQuery query, OrganizationInboxKey last, int total, int offset) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new OrganizationSuggestionCursor(1, ScopeFor(query), last.Id, last.Created, total, offset)));

    internal IQueryable<MediaItem> Apply(IQueryable<MediaItem> items) => items.Where(item =>
        item.DateCreated < Created || item.DateCreated == Created && SqliteQueryFunctions.AfterId(item.Id, Id));
}
