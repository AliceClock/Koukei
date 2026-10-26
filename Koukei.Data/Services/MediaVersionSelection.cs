using Koukei.Data.Entities;
using Koukei.Data.Enums;

namespace Koukei.Data.Services;

internal static class MediaVersionSelection
{
    public static MediaVersion? Select(MediaItem item, MediaType? mediaClass = null, Guid? versionId = null)
    {
        if (versionId is { } id)
            return item.Versions.SingleOrDefault(v => v.Id == id && (mediaClass == null || v.MediaClass == mediaClass));
        return item.Versions.Where(v => mediaClass == null || v.MediaClass == mediaClass)
            .OrderByDescending(v => v.IsDefault).ThenBy(v => v.Id).FirstOrDefault();
    }

    public static VersionPart? Part(MediaVersion? version) => version is null ? null :
        version.Parts.FirstOrDefault(p => version.UserState?.PlaybackPositionTicks > 0 && version.UserState.PartId == p.Id)
        ?? version.Parts.OrderBy(p => p.SortOrder).ThenBy(p => p.Id).FirstOrDefault();

    public static MediaType Detect(MediaFile file) => file.MediaStreams.OfType<VideoStreamInfo>().Any()
        ? MediaType.Video : file.MediaStreams.OfType<AudioStreamInfo>().Any() ? MediaType.Audio : MediaType.Unknown;
}
