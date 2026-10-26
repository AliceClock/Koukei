using System.Security.Cryptography;
using System.Linq.Expressions;
using System.Text.Json;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Audio.Radio;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;

namespace Koukei.Data.Services;

internal sealed record CollectionMemberPageKey
{
    public Guid Id { get; init; }
    public int First { get; init; }
    public int Second { get; init; }
    public int Position { get; init; }
    public int EpisodeOrder { get; init; }
    public string NumberText { get; init; } = string.Empty;
    public DateOnly? Day { get; init; }
    public long? Time { get; init; }
    public string Name { get; init; } = string.Empty;

    public static IQueryable<CollectionMemberPageKey> Project(IQueryable<MediaItem> items, MediaItemKind kind, int? seasonNumber = null) =>
        items.Select(item => new CollectionMemberPageKey
        {
            Id = item.Id,
            First = kind == MediaItemKind.MusicAlbum ? (item.ParentIndexNumber > 0 ? item.ParentIndexNumber.Value : 1) :
                kind == MediaItemKind.AudioBookSeries ? ((AudioBook)item).VolumeNumber ?? int.MaxValue :
                kind == MediaItemKind.Radio ? ((RadioEpisode)item).SeasonNumber ?? int.MaxValue :
                kind == MediaItemKind.TvSeries ?
                    ((TvEpisode)item).AirsBeforeSeasonNumber ?? ((TvEpisode)item).AirsAfterSeasonNumber ?? item.ParentIndexNumber ?? int.MaxValue :
                kind == MediaItemKind.TvSeason ?
                    ((TvEpisode)item).AirsBeforeSeasonNumber ?? ((TvEpisode)item).AirsAfterSeasonNumber ?? seasonNumber ?? 0 : 0,
            Second = kind == MediaItemKind.MusicAlbum ? (((Music)item).TrackNumber > 0 ? ((Music)item).TrackNumber!.Value : int.MaxValue) :
                kind == MediaItemKind.Radio ? ((RadioEpisode)item).EpisodeNumber ?? int.MaxValue :
                kind == MediaItemKind.TvSeries || kind == MediaItemKind.TvSeason ?
                    (((TvEpisode)item).AirsBeforeSeasonNumber != null ? ((TvEpisode)item).AirsBeforeEpisodeNumber ?? int.MinValue :
                     ((TvEpisode)item).AirsAfterSeasonNumber != null ? ((TvEpisode)item).AirsAfterEpisodeNumber ?? int.MaxValue : item.IndexNumber ?? int.MaxValue) : 0,
            Position = kind == MediaItemKind.TvSeries || kind == MediaItemKind.TvSeason ?
                (((TvEpisode)item).AirsBeforeSeasonNumber != null ? -1 : ((TvEpisode)item).AirsAfterSeasonNumber != null ? 1 : 0) : 0,
            EpisodeOrder = kind == MediaItemKind.TvSeries || kind == MediaItemKind.TvSeason ? item.IndexNumber ?? int.MaxValue : 0,
            NumberText = kind == MediaItemKind.TvSeries || kind == MediaItemKind.TvSeason ? ((TvEpisode)item).EpisodeNumberText ?? string.Empty : string.Empty,
            Day = kind == MediaItemKind.MovieSeries ? ((Movie)item).PremiereDate ?? DateOnly.MaxValue : null,
            Time = kind == MediaItemKind.Radio ? SqliteQueryFunctions.UtcTicks(((RadioEpisode)item).AirDate) :
                kind == MediaItemKind.TvSeries || kind == MediaItemKind.TvSeason ? SqliteQueryFunctions.UtcTicks(((TvEpisode)item).PremiereDate) : null,
            Name = item.SortName ?? item.Name
        });

    public static IOrderedQueryable<CollectionMemberPageKey> Order(IQueryable<CollectionMemberPageKey> keys, MediaItemKind kind)
    {
        var ordered = keys.OrderBy(key => key.First).ThenBy(key => key.Second)
            .ThenBy(key => key.Position).ThenBy(key => key.EpisodeOrder).ThenBy(key => key.NumberText);
        if (kind == MediaItemKind.MovieSeries) ordered = ordered.ThenBy(key => key.Day);
        if (kind is MediaItemKind.Radio or MediaItemKind.TvSeries or MediaItemKind.TvSeason)
            ordered = ordered.ThenBy(key => key.Time);
        return ordered.ThenBy(key => key.Name).ThenBy(key => key.Id);
    }
}

internal sealed record CollectionMemberCursor(int Version, string Scope, CollectionMemberPageKey Last, int Total, int Offset)
{
    private static string ScopeFor(MediaCollectionItemsQuery query, MediaItemKind kind) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { query.CollectionId, query.DirectMembersOnly, query.SearchText, kind })));

    public static CollectionMemberCursor? Read(MediaCollectionItemsQuery query, MediaItemKind kind)
    {
        if (query.Cursor is null) return null;
        try
        {
            if (query.Cursor.Length > 8192) throw new FormatException();
            var value = JsonSerializer.Deserialize<CollectionMemberCursor>(Convert.FromBase64String(query.Cursor));
            if (value is null || value.Version != 3 || value.Scope != ScopeFor(query, kind) || value.Last is null ||
                value.Last.Id == Guid.Empty || value.Last.Name is null || value.Last.NumberText is null || value.Total < 0 || value.Offset < 0)
                throw new FormatException();
            return value;
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        { throw new ArgumentException("The member cursor is invalid or belongs to another query.", nameof(query), exception); }
    }

    public static string Create(MediaCollectionItemsQuery query, MediaItemKind kind, CollectionMemberPageKey last, int total, int offset) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new CollectionMemberCursor(3, ScopeFor(query, kind), last, total, offset)));

    public IQueryable<CollectionMemberPageKey> Apply(IQueryable<CollectionMemberPageKey> keys, MediaItemKind kind)
    {
        Expression<Func<CollectionMemberPageKey, bool>> after = key =>
            SqliteQueryFunctions.AfterText(key.Name, Last.Name) || key.Name == Last.Name && SqliteQueryFunctions.AfterId(key.Id, Last.Id);
        if (kind == MediaItemKind.MovieSeries)
            after = Prepend(key => !Last.Day.HasValue && key.Day != null || key.Day > Last.Day, key => key.Day == Last.Day, after);
        if (kind is MediaItemKind.Radio or MediaItemKind.TvSeries or MediaItemKind.TvSeason)
            after = Prepend(key => !Last.Time.HasValue && key.Time != null || key.Time > Last.Time, key => key.Time == Last.Time, after);
        after = Prepend(key => SqliteQueryFunctions.AfterText(key.NumberText, Last.NumberText), key => key.NumberText == Last.NumberText, after);
        after = Prepend(key => key.EpisodeOrder > Last.EpisodeOrder, key => key.EpisodeOrder == Last.EpisodeOrder, after);
        after = Prepend(key => key.Position > Last.Position, key => key.Position == Last.Position, after);
        after = Prepend(key => key.Second > Last.Second, key => key.Second == Last.Second, after);
        after = Prepend(key => key.First > Last.First, key => key.First == Last.First, after);
        return keys.Where(after);
    }

    private static Expression<Func<CollectionMemberPageKey, bool>> Prepend(
        Expression<Func<CollectionMemberPageKey, bool>> greater,
        Expression<Func<CollectionMemberPageKey, bool>> equal,
        Expression<Func<CollectionMemberPageKey, bool>> rest)
    {
        var parameter = greater.Parameters[0];
        return Expression.Lambda<Func<CollectionMemberPageKey, bool>>(Expression.OrElse(greater.Body,
            Expression.AndAlso(Expression.Invoke(equal, parameter), Expression.Invoke(rest, parameter))), parameter);
    }
}
