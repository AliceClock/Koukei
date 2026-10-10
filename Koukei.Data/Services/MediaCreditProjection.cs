using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.Data.Enums;

namespace Koukei.Data.Services;

internal static class MediaCreditProjection
{
    public static bool HasArtistProjection(MediaItemKind kind) =>
        kind is >= MediaItemKind.Audio and < MediaItemKind.Video || kind == MediaItemKind.MusicVideo;

    public static RoleKind PrimaryRole(MediaItemKind kind) => kind switch
    {
        MediaItemKind.MusicAlbum => RoleKind.AlbumArtist,
        MediaItemKind.AudioBook or MediaItemKind.AudioBookSeries or MediaItemKind.Book or MediaItemKind.BookSeries => RoleKind.Author,
        _ => RoleKind.Artist
    };

    public static string? Artist(MediaItem item)
    {
        var names = item.RelatedPeople.Where(x => x.Role == PrimaryRole(item.Kind))
            .OrderBy(x => x.GroupOrder).ThenBy(x => x.SortOrder).ThenBy(x => x.PersonId).DistinctBy(x => x.PersonId)
            .Select(x => string.IsNullOrWhiteSpace(x.CreditedAs) ? x.Person.Name : x.CreditedAs).ToArray();
        if (names.Length > 0) return string.Join("; ", names);
        return null;
    }
}

