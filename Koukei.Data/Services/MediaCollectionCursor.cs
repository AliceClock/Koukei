using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text.Json;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;

namespace Koukei.Data.Services;

internal sealed record MediaCollectionCursor(int Version, string Scope, Guid Id, string Text,
    int? Year, DateTimeOffset? Time, int? Index, int Total, int Offset)
{
    private static string ScopeFor(MediaCollectionQuery query) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { query.Kind, query.ParentCollectionId, query.LibraryId,
            query.OnlyUnmanaged, query.OnlyFavorite, query.GenreName, query.TagName, query.TagNames,
            query.NameInitial, query.SearchText, query.SortField, query.SortDirection })));

    public static MediaCollectionCursor? Read(MediaCollectionQuery query)
    {
        if (query.Cursor is null) return null;
        try
        {
            if (query.Cursor.Length > 8192) throw new FormatException();
            var value = JsonSerializer.Deserialize<MediaCollectionCursor>(Convert.FromBase64String(query.Cursor));
            if (value is null || value.Version != 2 || value.Scope != ScopeFor(query) ||
                value.Id == Guid.Empty || value.Text is null || value.Total < 0 || value.Offset < 0)
                throw new FormatException();
            return value;
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        { throw new ArgumentException("The collection cursor is invalid or belongs to another query.", nameof(query), exception); }
    }

    public static string Create(MediaCollectionQuery query, Guid id, string text, int? year,
        DateTimeOffset? time, int? index, int total, int offset) => Convert.ToBase64String(
        JsonSerializer.SerializeToUtf8Bytes(new MediaCollectionCursor(2, ScopeFor(query), id, text, year, time, index, total, offset)));

    public IQueryable<MediaItem> Apply(IQueryable<MediaItem> items, MediaCollectionQuery query)
    {
        var descending = query.SortDirection == SortDirection.Descending;
        Expression<Func<MediaItem, bool>> after = query.SortField switch
        {
            MediaLibrarySortField.Name => descending
                ? x => SqliteQueryFunctions.BeforeText(x.Name, Text) || x.Name == Text && SqliteQueryFunctions.AfterId(x.Id, Id)
                : x => SqliteQueryFunctions.AfterText(x.Name, Text) || x.Name == Text && SqliteQueryFunctions.AfterId(x.Id, Id),
            MediaLibrarySortField.SortName => descending
                ? x => SqliteQueryFunctions.BeforeText(x.ForcedSortName ?? x.SortName ?? x.Name, Text) || (x.ForcedSortName ?? x.SortName ?? x.Name) == Text && SqliteQueryFunctions.AfterId(x.Id, Id)
                : x => SqliteQueryFunctions.AfterText(x.ForcedSortName ?? x.SortName ?? x.Name, Text) || (x.ForcedSortName ?? x.SortName ?? x.Name) == Text && SqliteQueryFunctions.AfterId(x.Id, Id),
            MediaLibrarySortField.ProductionYear => descending
                ? x => Year.HasValue && (x.ProductionYear == null || x.ProductionYear < Year) || x.ProductionYear == Year && SqliteQueryFunctions.AfterId(x.Id, Id)
                : x => !Year.HasValue && x.ProductionYear != null || x.ProductionYear > Year || x.ProductionYear == Year && SqliteQueryFunctions.AfterId(x.Id, Id),
            MediaLibrarySortField.LastModified => descending
                ? x => Time.HasValue && (x.DateLastSaved == null || x.DateLastSaved < Time) || x.DateLastSaved == Time && SqliteQueryFunctions.AfterId(x.Id, Id)
                : x => !Time.HasValue && x.DateLastSaved != null || x.DateLastSaved > Time || x.DateLastSaved == Time && SqliteQueryFunctions.AfterId(x.Id, Id),
            _ => descending
                ? x => x.DateCreated < Time || x.DateCreated == Time && SqliteQueryFunctions.AfterId(x.Id, Id)
                : x => x.DateCreated > Time || x.DateCreated == Time && SqliteQueryFunctions.AfterId(x.Id, Id)
        };
        if (query.Kind != MediaItemKind.TvSeason) return items.Where(after);
        // Season number is always the leading ascending key, with unknown numbers last.
        Expression<Func<MediaItem, bool>> laterSeason = x => Index.HasValue && (x.IndexNumber == null || x.IndexNumber > Index);
        Expression<Func<MediaItem, bool>> sameSeason = x => x.IndexNumber == Index;
        var parameter = after.Parameters[0];
        return items.Where(Expression.Lambda<Func<MediaItem, bool>>(
            Expression.OrElse(Expression.Invoke(laterSeason, parameter),
                Expression.AndAlso(Expression.Invoke(sameSeason, parameter), after.Body)), parameter));
    }
}
