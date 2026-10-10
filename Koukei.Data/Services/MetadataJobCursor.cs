using System.Text.Json;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;

namespace Koukei.Data.Services;

internal sealed record MetadataJobCursor(int Version, string Scope, Guid? LibraryId, Guid Id, DateTimeOffset CreatedAt, int Total, int Offset)
{
    internal static MetadataJobCursor? Read(string? cursor, Guid? libraryId)
    {
        if (cursor is null) return null;
        try
        {
            if (cursor.Length > 8192) throw new FormatException();
            var value = JsonSerializer.Deserialize<MetadataJobCursor>(Convert.FromBase64String(cursor));
            if (value is null || value.Version != 1 || value.Scope != "metadata-job-history" || value.LibraryId != libraryId ||
                value.Id == Guid.Empty || value.Total < 0 || value.Offset < 1) throw new FormatException();
            return value;
        }
        catch (Exception error) when (error is FormatException or JsonException)
        { throw new ArgumentException("The metadata job cursor is invalid or belongs to another library.", nameof(cursor), error); }
    }

    internal static string Create(Guid? libraryId, MetadataRefreshJobCard last, int total, int offset) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new MetadataJobCursor(1, "metadata-job-history", libraryId, last.Id, last.CreatedAt, total, offset)));

    internal IQueryable<MetadataRefreshJob> Apply(IQueryable<MetadataRefreshJob> items) => items.Where(item =>
        item.CreatedAt < CreatedAt || item.CreatedAt == CreatedAt && SqliteQueryFunctions.AfterId(Id, item.Id));
}
