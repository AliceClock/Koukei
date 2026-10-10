using System.Security.Cryptography;
using System.Text.Json;

namespace Koukei.Data.Services;

internal sealed record CreditCandidateCursor(int Version, string Scope, string Name, Guid Id, int Total, int Offset)
{
    private static string ScopeFor(string? search) => Convert.ToHexString(SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(SqliteSearchIndex.Normalize(search ?? ""))));

    internal static CreditCandidateCursor? Read(string? value, string? search)
    {
        if (value is null) return null;
        try
        {
            if (value.Length > 8192) throw new FormatException();
            var cursor = JsonSerializer.Deserialize<CreditCandidateCursor>(Convert.FromBase64String(value));
            if (cursor is null || cursor.Version != 1 || cursor.Scope != ScopeFor(search) ||
                cursor.Name is null || cursor.Id == Guid.Empty || cursor.Total < 0 || cursor.Offset < 1)
                throw new FormatException();
            return cursor;
        }
        catch (Exception error) when (error is FormatException or JsonException)
        { throw new ArgumentException("The candidate cursor is invalid or belongs to another search.", nameof(value), error); }
    }

    internal static string Create(string? search, string name, Guid id, int total, int offset) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new CreditCandidateCursor(1, ScopeFor(search), name, id, total, offset)));
}
