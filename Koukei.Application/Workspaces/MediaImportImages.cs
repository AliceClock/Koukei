using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Metadata.Local;
using Koukei.Metadata.Models;

namespace Koukei.Application.Workspaces;

/// <summary>
/// The pictures an import gives new media: what the user picked in the 图片 tab, otherwise the
/// poster, fanart and similar files that sit beside the media file.
/// </summary>
internal static class MediaImportImages
{
    private static readonly LocalImageDiscovery Discovery = new();

    public static IReadOnlyList<MediaArtworkKind> KindsFor(MediaLibraryItemKind family) => family == MediaLibraryItemKind.Video
        ? [MediaArtworkKind.Poster, MediaArtworkKind.Backdrop, MediaArtworkKind.Thumbnail]
        : [MediaArtworkKind.Poster, MediaArtworkKind.Backdrop];

    /// <summary>Files that join existing media keep that media's images.</summary>
    public static bool AppliesTo(MediaImportIntent intent) => intent is MediaImportIntent.New or MediaImportIntent.Related;

    /// <summary>The first folder image of each kind next to <paramref name="mediaPath"/>.</summary>
    public static async Task<IReadOnlyDictionary<MediaArtworkKind, string>> DiscoverAsync(string mediaPath, CancellationToken cancellationToken)
    {
        var lookup = new MetadataLookup(Guid.Empty, default, null, Path: mediaPath);
        var found = await Task.Run(async () => await Discovery.DiscoverAsync(lookup, cancellationToken), cancellationToken);
        var images = new Dictionary<MediaArtworkKind, string>();
        foreach (var image in found)
        {
            var kind = image.Type switch
            {
                MetadataImageType.Primary => MediaArtworkKind.Poster,
                MetadataImageType.Backdrop => MediaArtworkKind.Backdrop,
                MetadataImageType.Thumb => MediaArtworkKind.Thumbnail,
                MetadataImageType.Logo => MediaArtworkKind.Logo,
                _ => MediaArtworkKind.Banner
            };
            images.TryAdd(kind, image.Uri.LocalPath);
        }
        return images;
    }

    /// <summary>The image each kind ends up with. An empty choice means the user removed it.</summary>
    public static IReadOnlyDictionary<MediaArtworkKind, string> Resolve(MediaImportGroupViewModel group, IReadOnlyDictionary<MediaArtworkKind, string> found)
    {
        var images = new Dictionary<MediaArtworkKind, string>();
        foreach (var kind in KindsFor(group.DetectedKind))
        {
            var path = group.Images.TryGetValue(kind, out var chosen) ? chosen : found.GetValueOrDefault(kind);
            if (!string.IsNullOrWhiteSpace(path)) images[kind] = path;
        }
        return images;
    }

    public static async Task<IReadOnlyDictionary<MediaArtworkKind, string>> ResolveAsync(MediaImportGroupViewModel group, CancellationToken cancellationToken) =>
        Resolve(group, group.Files.Count == 0 ? new Dictionary<MediaArtworkKind, string>()
            : await DiscoverAsync(Path.GetFullPath(group.Files[0].Path), cancellationToken));
}
