using Koukei.Application.Models;
using System.Linq;

namespace Koukei.UI.Helpers;

internal static class MediaVersionChoice
{
    public static MediaFileSummary? Select(MediaItemDetail detail, MediaLibraryItemKind? medium = null)
    {
        var version = detail.Files.Where(file => file.Role == MediaFileRole.Playable &&
                (medium is null || file.MediaClass == medium))
            .GroupBy(file => file.VersionId)
            .OrderByDescending(group => group.Any(file => file.IsPreferred))
            .ThenBy(group => group.Key).FirstOrDefault();
        return version?.FirstOrDefault(file => file.PlaybackPosition is { TotalSeconds: > 0 }) ??
            version?.OrderBy(file => file.PartIndex).ThenBy(file => file.VersionPartId).FirstOrDefault();
    }
}
