using System.Text.Json;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;

namespace Koukei.Data.Services;

internal sealed record OrganizationHistoryCursor(int Version, string Scope, MediaOrganizationOperationKind? Kind, Guid Id,
    DateTimeOffset Created, int Total, int Offset)
{
    internal static OrganizationHistoryCursor? Read(MediaOrganizationHistoryQuery query)
    {
        if (query.Cursor is null) return null;
        try
        {
            if (query.Cursor.Length > 8192) throw new FormatException();
            var value = JsonSerializer.Deserialize<OrganizationHistoryCursor>(Convert.FromBase64String(query.Cursor));
            if (value is null || value.Version != 1 || value.Scope != "organization-history" || value.Kind != query.Kind || value.Id == Guid.Empty || value.Total < 0 || value.Offset < 1)
                throw new FormatException();
            return value;
        }
        catch (Exception error) when (error is FormatException or JsonException)
        { throw new ArgumentException("The history cursor is invalid or belongs to another query.", nameof(query), error); }
    }

    internal static string Create(MediaOrganizationHistoryQuery query, MediaOrganizationOperationSummary last, int total, int offset) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new OrganizationHistoryCursor(1, "organization-history", query.Kind, last.Id, last.DateCreated, total, offset)));

    internal IQueryable<MediaOrganizationOperation> Apply(IQueryable<MediaOrganizationOperation> items) => items.Where(item =>
        item.DateCreated < Created || item.DateCreated == Created && SqliteQueryFunctions.AfterId(Id, item.Id));
}
