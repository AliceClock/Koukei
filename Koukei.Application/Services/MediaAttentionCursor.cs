using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Koukei.Application.Models;
using Koukei.Data;
using Koukei.Data.Dtos;

namespace Koukei.Application.Services;

internal sealed record MediaAttentionCursor(string Scope, MediaAttentionAnchor Anchor, int Files, int Organization, int Offset)
{
    internal static readonly IComparer<string> NameComparer = Comparer<string>.Create((left, right) =>
    {
        // SQLite BINARY orders valid UTF-8 by scalar value, unlike UTF-16 Ordinal.
        var first = left.EnumerateRunes(); var second = right.EnumerateRunes();
        while (first.MoveNext())
        {
            if (!second.MoveNext()) return 1;
            var comparison = first.Current.Value.CompareTo(second.Current.Value);
            if (comparison != 0) return comparison;
        }
        return second.MoveNext() ? -1 : 0;
    });

    private static string ScopeFor(MediaAttentionQuery query) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { query.Group, Search = SqliteSearchIndex.Normalize(query.SearchText ?? string.Empty) })));

    public static MediaAttentionCursor? Read(MediaAttentionQuery query)
    {
        if (query.Cursor is null) return null;
        try
        {
            if (query.Cursor.Length > 8192) throw new FormatException();
            var cursor = JsonSerializer.Deserialize<MediaAttentionCursor>(Convert.FromBase64String(query.Cursor));
            if (cursor is null || cursor.Scope != ScopeFor(query) || cursor.Anchor is null || cursor.Anchor.Id == Guid.Empty ||
                cursor.Anchor.NameKey is null || cursor.Anchor.Group is < 1 or > 2 ||
                cursor.Files < 0 || cursor.Organization < 0 || cursor.Offset < 0 ||
                (long)cursor.Files + cursor.Organization > int.MaxValue) throw new FormatException();
            return cursor;
        }
        catch (Exception error) when (error is FormatException or JsonException)
        { throw new ArgumentException("Invalid attention cursor or changed query.", nameof(query), error); }
    }

    public static string Create(MediaAttentionQuery query, MediaAttentionItem last, int files, int organization, int offset) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new MediaAttentionCursor(ScopeFor(query),
            new(last.DateCreated, SqliteSearchIndex.Normalize(last.Title), (int)last.Group,
                (last.Group == MediaAttentionGroup.Files ? last.MediaFileId : last.MediaItemId)!.Value), files, organization, offset)));
}
