using System.Threading;
using System.Threading.Tasks;

namespace Koukei.UI.Helpers;

internal static class VideoThumbnailCache
{
    public static async Task<string> GetPathAsync(string sourcePath, CancellationToken token = default) =>
        (await MediaThumbnailResolver.GetCacheStemAsync(sourcePath,
            new("ffmpeg-smart", 1, "library-video", 512, 512), token)) + ".png";
}
