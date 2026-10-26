using System;
using System.Linq;
using Koukei.Application.Models;
using Koukei.UI.Helpers;

namespace Koukei.UI.Navigation;

/// <summary>
/// Stable navigation target for a video family or a concrete playable media category.
/// </summary>
public sealed record MediaLibraryNavigationRoute
{
    public string? PrimaryCategory { get; }
    /// <summary>The <see cref="MediaCategoryTabs"/> key; null only for the unclassified list.</summary>
    public string? Tab { get; }
    public MediaLibraryItemKind? Medium { get; }
    public bool OnlyUnclassified { get; }
    /// <summary>Unknown tab keys, including content forms from older routes, open the category's first tab.</summary>
    public MediaLibraryNavigationRoute(string primaryCategory, string? tab = null, MediaLibraryItemKind? medium = null, bool onlyUnclassified = false)
    {
        if (!PrimaryMediaCategories.All.Contains(primaryCategory)) throw new ArgumentOutOfRangeException(nameof(primaryCategory));
        if (medium is not null && medium is not (MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video)) throw new ArgumentOutOfRangeException(nameof(medium));
        PrimaryCategory = primaryCategory; Medium = medium; OnlyUnclassified = onlyUnclassified;
        Tab = onlyUnclassified ? null : MediaCategoryTabs.Resolve(primaryCategory, tab).Key;
        Family = MediaLibraryItemKind.Unknown;
    }

    public const string VideoAllKey = "media.video.all";
    public const string VideoMovieKey = "media.video.movie";
    /// <summary>
    /// Stable navigation key for the TV show library. Individual items in this
    /// library remain <see cref="MediaLibraryCategory.TvEpisode"/> records.
    /// </summary>
    public const string VideoTvShowKey = "media.video.tv-show";
    public const string VideoMusicVideoKey = "media.video.music-video";
    public const string VideoRecordingKey = "media.video.recording";
    public const string VideoOtherKey = "media.video.other";
    public const string AudioMusicKey = "media.audio.music";
    public const string AudioBookKey = "media.audio.audio-book";
    public const string AudioRadioEpisodeKey = "media.audio.radio-episode";
    public const string AudioRecordingKey = "media.audio.recording";
    public const string AudioOtherKey = "media.audio.other";

    public MediaLibraryNavigationRoute(
        MediaLibraryItemKind family,
        MediaLibraryCategory? category = null)
    {
        if (family is not (MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video))
        {
            throw new ArgumentOutOfRangeException(
                nameof(family),
                family,
                "Only audio and video families can be navigated.");
        }

        if (category is { } concreteCategory &&
            !MediaLibraryCategoryCatalog.BelongsToFamily(concreteCategory, family))
        {
            throw new ArgumentException(
                $"Category '{concreteCategory}' does not belong to the '{family}' family.",
                nameof(category));
        }

        Family = family;
        Category = category;
    }

    public MediaLibraryItemKind Family { get; }

    public MediaLibraryCategory? Category { get; }

    public string NavigationKey => PrimaryCategory is { } primary ? $"media.{primary}.{Tab ?? "all"}.{Medium}.{OnlyUnclassified}" : (Family, Category) switch
    {
        (MediaLibraryItemKind.Video, null) => VideoAllKey,
        (MediaLibraryItemKind.Video, MediaLibraryCategory.Movie) => VideoMovieKey,
        (MediaLibraryItemKind.Video, MediaLibraryCategory.TvEpisode) => VideoTvShowKey,
        (MediaLibraryItemKind.Video, MediaLibraryCategory.MusicVideo) => VideoMusicVideoKey,
        (MediaLibraryItemKind.Video, MediaLibraryCategory.VideoRecording) => VideoRecordingKey,
        (MediaLibraryItemKind.Video, MediaLibraryCategory.OtherVideo) => VideoOtherKey,
        (MediaLibraryItemKind.Audio, MediaLibraryCategory.Music) => AudioMusicKey,
        (MediaLibraryItemKind.Audio, MediaLibraryCategory.AudioBook) => AudioBookKey,
        (MediaLibraryItemKind.Audio, MediaLibraryCategory.RadioEpisode) => AudioRadioEpisodeKey,
        (MediaLibraryItemKind.Audio, MediaLibraryCategory.AudioRecording) => AudioRecordingKey,
        (MediaLibraryItemKind.Audio, MediaLibraryCategory.OtherAudio) => AudioOtherKey,
        _ => throw new InvalidOperationException("The media-library route is not navigable.")
    };

    public static bool TryParse(string? navigationKey, out MediaLibraryNavigationRoute route)
    {
        var parts = navigationKey?.Split('.');
        if (parts is { Length: 5 } && parts[0] == "media" && PrimaryMediaCategories.All.Contains(parts[1]) &&
            bool.TryParse(parts[4], out var pending))
        {
            MediaLibraryItemKind? medium = null;
            if (parts[3].Length > 0)
            {
                if (!Enum.TryParse<MediaLibraryItemKind>(parts[3], out var parsed) || parsed is not (MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video))
                { route = null!; return false; }
                medium = parsed;
            }
            route = new(parts[1], parts[2], medium, pending);
            return true;
        }
        route = navigationKey switch
        {
            VideoAllKey => new(MediaLibraryItemKind.Video),
            VideoMovieKey => new(MediaLibraryItemKind.Video, MediaLibraryCategory.Movie),
            VideoTvShowKey => new(MediaLibraryItemKind.Video, MediaLibraryCategory.TvEpisode),
            VideoMusicVideoKey => new(MediaLibraryItemKind.Video, MediaLibraryCategory.MusicVideo),
            VideoRecordingKey => new(MediaLibraryItemKind.Video, MediaLibraryCategory.VideoRecording),
            VideoOtherKey => new(MediaLibraryItemKind.Video, MediaLibraryCategory.OtherVideo),
            AudioMusicKey => new(MediaLibraryItemKind.Audio, MediaLibraryCategory.Music),
            AudioBookKey => new(MediaLibraryItemKind.Audio, MediaLibraryCategory.AudioBook),
            AudioRadioEpisodeKey => new(MediaLibraryItemKind.Audio, MediaLibraryCategory.RadioEpisode),
            AudioRecordingKey => new(MediaLibraryItemKind.Audio, MediaLibraryCategory.AudioRecording),
            AudioOtherKey => new(MediaLibraryItemKind.Audio, MediaLibraryCategory.OtherAudio),
            _ => null!
        };
        return route is not null;
    }
}
