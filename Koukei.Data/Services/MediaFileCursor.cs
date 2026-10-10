using System.Security.Cryptography;
using System.Text.Json;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;

namespace Koukei.Data.Services;

internal sealed record MediaFileCursor(string Scope, Guid Id, DateTimeOffset DateDiscovered, int Total, int Offset)
{
    private static string ScopeFor(MediaFileQuery query) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        query.MediaLibraryId, query.LibraryRootId, query.MediaItemId, query.Role,
        query.Availability, query.ProbeStatus, query.OnlyUnassigned, query.NeedsAttention,
        query.NeedsManagement, query.SearchText
    })));

    public static MediaFileCursor? Read(MediaFileQuery query)
    {
        if (query.Cursor is null) return null;
        try
        {
            if (query.Cursor.Length > 4096) throw new FormatException();
            var cursor = JsonSerializer.Deserialize<MediaFileCursor>(Convert.FromBase64String(query.Cursor));
            if (cursor is null || cursor.Scope != ScopeFor(query) || cursor.Id == Guid.Empty || cursor.Total < 0 || cursor.Offset < 0)
                throw new FormatException();
            return cursor;
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        { throw new ArgumentException("The file cursor is invalid or belongs to another query.", nameof(query), exception); }
    }

    public static string Create(MediaFileQuery query, MediaFile last, int total, int offset) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new MediaFileCursor(ScopeFor(query), last.Id, last.DateDiscovered, total, offset)));

    public IQueryable<MediaFile> Apply(IQueryable<MediaFile> files) => files.Where(file =>
        file.DateDiscovered < DateDiscovered || file.DateDiscovered == DateDiscovered && SqliteQueryFunctions.AfterId(file.Id, Id));
}
