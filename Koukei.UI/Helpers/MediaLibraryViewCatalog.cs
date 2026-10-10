using Koukei.Application.Models;
using Koukei.UI.Controls;

namespace Koukei.UI.Helpers;

/// <summary>
/// Maps media semantics to a default presentation without coupling navigation
/// routes to concrete view controls.
/// </summary>
public static class MediaLibraryViewCatalog
{
    public static MediaLibraryViewKind Resolve(
        MediaLibraryItemKind family,
        MediaLibraryCategory? category,
        bool allowPosterView = true)
    {
        if (allowPosterView && category is
            MediaLibraryCategory.Movie or MediaLibraryCategory.TvEpisode)
        {
            return MediaLibraryViewKind.Poster;
        }

        return category switch
        {
            MediaLibraryCategory.Music => allowPosterView ? MediaLibraryViewKind.Album : MediaLibraryViewKind.Tile,
            MediaLibraryCategory.AudioBook => MediaLibraryViewKind.Bookshelf,
            MediaLibraryCategory.RadioEpisode or
            MediaLibraryCategory.AudioRecording or
            MediaLibraryCategory.OtherAudio => MediaLibraryViewKind.List,
            _ when family == MediaLibraryItemKind.Audio => MediaLibraryViewKind.List,
            _ => MediaLibraryViewKind.Tile
        };
    }
}
