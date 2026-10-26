using System.Collections.Generic;
using Koukei.Application.Models;

namespace Koukei.Application.Workspaces;

/// <summary>
/// Defines the playable semantic categories exposed by the media-library UI.
/// Collection-only database types (albums, series, and seasons) deliberately do
/// not appear here.
/// </summary>
public static class MediaLibraryCategoryCatalog
{
    private static readonly MediaLibraryCategory[] AudioCategories =
    [
        MediaLibraryCategory.Music,
        MediaLibraryCategory.AudioBook,
        MediaLibraryCategory.RadioEpisode,
        MediaLibraryCategory.AudioRecording,
        MediaLibraryCategory.OtherAudio
    ];

    private static readonly MediaLibraryCategory[] VideoCategories =
    [
        MediaLibraryCategory.Movie,
        MediaLibraryCategory.TvEpisode,
        MediaLibraryCategory.MusicVideo,
        MediaLibraryCategory.VideoRecording,
        MediaLibraryCategory.OtherVideo
    ];

    public static IReadOnlyList<MediaLibraryCategory> GetCategories(
        MediaLibraryItemKind family) => family switch
    {
        MediaLibraryItemKind.Audio => AudioCategories,
        MediaLibraryItemKind.Video => VideoCategories,
        _ => []
    };

    public static MediaLibraryItemKind GetFamily(MediaLibraryCategory category) =>
        category switch
        {
            MediaLibraryCategory.Music or
            MediaLibraryCategory.AudioBook or
            MediaLibraryCategory.RadioEpisode or
            MediaLibraryCategory.AudioRecording or
            MediaLibraryCategory.OtherAudio => MediaLibraryItemKind.Audio,

            MediaLibraryCategory.Movie or
            MediaLibraryCategory.TvEpisode or
            MediaLibraryCategory.MusicVideo or
            MediaLibraryCategory.VideoRecording or
            MediaLibraryCategory.OtherVideo => MediaLibraryItemKind.Video,

            _ => MediaLibraryItemKind.Unknown
        };

    public static bool BelongsToFamily(
        MediaLibraryCategory category,
        MediaLibraryItemKind family) =>
        category != MediaLibraryCategory.Unknown && GetFamily(category) == family;

    public static MediaLibraryCategory GetDefaultCategory(MediaLibraryItemKind family) =>
        family switch
        {
            MediaLibraryItemKind.Audio => MediaLibraryCategory.OtherAudio,
            MediaLibraryItemKind.Video => MediaLibraryCategory.OtherVideo,
            _ => MediaLibraryCategory.Unknown
        };

    public static MediaLibraryCategory Normalize(
        MediaLibraryCategory category,
        MediaLibraryItemKind family) =>
        BelongsToFamily(category, family) ? category : GetDefaultCategory(family);
}
