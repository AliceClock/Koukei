using System.Collections.Generic;
using System.Linq;
using Koukei.Application.Models;

namespace Koukei.Application.Playback;

internal static class MediaAttachmentSelector
{
    public static IReadOnlyList<string> FindAllPaths(
        IReadOnlyList<MediaFileAttachment>? attachments,
        MediaLibraryItemKind kind)
    {
        if (attachments is null || attachments.Count == 0)
        {
            return [];
        }

        var preferredRole = kind == MediaLibraryItemKind.Audio
            ? MediaFileRole.Lyrics
            : MediaFileRole.Subtitle;
        return attachments
            .Where(attachment => attachment.Role == preferredRole)
            .Where(attachment => attachment.Availability is
                MediaAvailability.Available or MediaAvailability.Unmanaged)
            .Where(attachment => !string.IsNullOrWhiteSpace(attachment.Path))
            .OrderBy(attachment => attachment.Id)
            .Select(attachment => attachment.Path)
            .Distinct(System.StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static string? FindPreferredPath(
        IReadOnlyList<MediaFileAttachment>? attachments,
        MediaLibraryItemKind kind)
    {
        if (attachments is null || attachments.Count == 0)
        {
            return null;
        }

        return FindAllPaths(attachments, kind).FirstOrDefault();
    }
}
