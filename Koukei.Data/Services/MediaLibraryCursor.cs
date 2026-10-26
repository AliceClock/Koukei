using System.Security.Cryptography;
using System.Text.Json;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;

namespace Koukei.Data.Services;

internal sealed record MediaLibraryPageKey(Guid Id, string Name, string SortName, int? Year,
    DateTimeOffset DateCreated, DateTimeOffset? LastModified, double? Number);

internal sealed record MediaLibraryCursor(string Scope, Guid Id, string Text, int? Year, DateTimeOffset? Time, int Total, int Offset, double? Number = null)
{
    private static string ScopeFor(MediaLibraryQuery query) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        query.PrimaryCategory, query.ContentForm, query.ContentForms, query.ExcludedContentForms, query.WorksOnly, query.OnlyUnclassified, query.PlayableOnly, query.MediaClass, query.SearchText, query.Kind, query.Kinds, query.ParentId, query.RootAncestorId, query.SourceType, query.LibraryId, query.RootId,
        query.Availability, query.OnlyUnmanaged, query.OnlyManaged, query.TopLevelOnly, query.OnlyFavorite, query.GenreName,
        query.TagName, query.TagNames, query.NameInitial, query.RelatedVideoScope, query.IncludeLocked, query.SortField, query.SortDirection
    })));

    public static MediaLibraryCursor? Read(MediaLibraryQuery query)
    {
        if (query.Cursor is null) return null;
        try
        {
            if (query.Cursor.Length > 8192) throw new FormatException();
            var cursor = JsonSerializer.Deserialize<MediaLibraryCursor>(Convert.FromBase64String(query.Cursor));
            if (cursor is null || cursor.Scope != ScopeFor(query) || cursor.Id == Guid.Empty || cursor.Total < 0 || cursor.Offset < 0)
                throw new FormatException();
            return cursor;
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        { throw new ArgumentException("The media cursor is invalid or belongs to another query.", nameof(query), exception); }
    }

    public static string Create(MediaLibraryQuery query, MediaLibraryPageKey last, int total, int offset) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new MediaLibraryCursor(ScopeFor(query), last.Id,
            query.SortField == MediaLibrarySortField.SortName ? last.SortName : last.Name,
            last.Year, query.SortField == MediaLibrarySortField.LastModified
                ? last.LastModified : last.DateCreated, total, offset, last.Number)));

    public IQueryable<MediaItem> Apply(IQueryable<MediaItem> items, MediaLibraryQuery query)
    {
        var descending = query.SortDirection == SortDirection.Descending;
        return query.SortField switch
        {
            MediaLibrarySortField.Name => descending
                ? items.Where(x => SqliteQueryFunctions.BeforeText(x.Name, Text) || x.Name == Text && SqliteQueryFunctions.AfterId(x.Id, Id))
                : items.Where(x => SqliteQueryFunctions.AfterText(x.Name, Text) || x.Name == Text && SqliteQueryFunctions.AfterId(x.Id, Id)),
            MediaLibrarySortField.SortName => descending
                ? items.Where(x => SqliteQueryFunctions.BeforeText(x.ForcedSortName ?? x.SortName ?? x.Name, Text) || (x.ForcedSortName ?? x.SortName ?? x.Name) == Text && SqliteQueryFunctions.AfterId(x.Id, Id))
                : items.Where(x => SqliteQueryFunctions.AfterText(x.ForcedSortName ?? x.SortName ?? x.Name, Text) || (x.ForcedSortName ?? x.SortName ?? x.Name) == Text && SqliteQueryFunctions.AfterId(x.Id, Id)),
            MediaLibrarySortField.ProductionYear => descending
                ? items.Where(x => Year.HasValue && (x.ProductionYear == null || x.ProductionYear < Year) || x.ProductionYear == Year && SqliteQueryFunctions.AfterId(x.Id, Id))
                : items.Where(x => !Year.HasValue && x.ProductionYear != null || x.ProductionYear > Year || x.ProductionYear == Year && SqliteQueryFunctions.AfterId(x.Id, Id)),
            MediaLibrarySortField.LastModified => descending
                ? items.Where(x => Time.HasValue && (x.Versions.SelectMany(version => version.Parts).Select(part => part.File).Max(f => f.FileModifiedAt) == null || x.Versions.SelectMany(version => version.Parts).Select(part => part.File).Max(f => f.FileModifiedAt) < Time) || x.Versions.SelectMany(version => version.Parts).Select(part => part.File).Max(f => f.FileModifiedAt) == Time && SqliteQueryFunctions.AfterId(x.Id, Id))
                : items.Where(x => !Time.HasValue && x.Versions.SelectMany(version => version.Parts).Select(part => part.File).Max(f => f.FileModifiedAt) != null || x.Versions.SelectMany(version => version.Parts).Select(part => part.File).Max(f => f.FileModifiedAt) > Time || x.Versions.SelectMany(version => version.Parts).Select(part => part.File).Max(f => f.FileModifiedAt) == Time && SqliteQueryFunctions.AfterId(x.Id, Id)),
            MediaLibrarySortField.CommunityRating => descending
                ? items.Where(x => Number.HasValue && (x.Ratings.Max(r => (double?)r.Value) == null || x.Ratings.Max(r => (double?)r.Value) < Number) || x.Ratings.Max(r => (double?)r.Value) == Number && SqliteQueryFunctions.AfterId(x.Id, Id))
                : items.Where(x => !Number.HasValue && x.Ratings.Max(r => (double?)r.Value) != null || x.Ratings.Max(r => (double?)r.Value) > Number || x.Ratings.Max(r => (double?)r.Value) == Number && SqliteQueryFunctions.AfterId(x.Id, Id)),
            MediaLibrarySortField.Duration => descending
                ? items.Where(x => Number.HasValue && (x.Versions.SelectMany(v => v.Parts).SelectMany(p => p.File.MediaStreams).Max(s => s.Duration) == null || x.Versions.SelectMany(v => v.Parts).SelectMany(p => p.File.MediaStreams).Max(s => s.Duration) < Number) || x.Versions.SelectMany(v => v.Parts).SelectMany(p => p.File.MediaStreams).Max(s => s.Duration) == Number && SqliteQueryFunctions.AfterId(x.Id, Id))
                : items.Where(x => !Number.HasValue && x.Versions.SelectMany(v => v.Parts).SelectMany(p => p.File.MediaStreams).Max(s => s.Duration) != null || x.Versions.SelectMany(v => v.Parts).SelectMany(p => p.File.MediaStreams).Max(s => s.Duration) > Number || x.Versions.SelectMany(v => v.Parts).SelectMany(p => p.File.MediaStreams).Max(s => s.Duration) == Number && SqliteQueryFunctions.AfterId(x.Id, Id)),
            _ => descending
                ? items.Where(x => x.DateCreated < Time || x.DateCreated == Time && SqliteQueryFunctions.AfterId(x.Id, Id))
                : items.Where(x => x.DateCreated > Time || x.DateCreated == Time && SqliteQueryFunctions.AfterId(x.Id, Id))
        };
    }
}
