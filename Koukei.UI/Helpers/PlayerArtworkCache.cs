using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Mpv;
using Koukei.Video;

namespace Koukei.UI.Helpers;

internal static class PlayerArtworkCache
{
    internal static async Task<string?> PosterAsync(IVideoThumbnailService service, string path, SdrMapping mapping,
        CancellationToken token)
    {
        var output = GetPath(path, mapping.CacheKey);
        if (File.Exists(output)) return output;
        return service is VideoThumbnailService thumbnails
            ? await thumbnails.CreatePosterAsync(path, output, mapping, token)
            : await service.CreateVideoThumbnailAsync(path, output, token);
    }

    internal static string GetPath(string mediaPath, string variant)
    {
        var info = new FileInfo(mediaPath);
        var key = Encoding.UTF8.GetBytes($"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{variant}");
        var folder = Path.Combine(DataLocationHelper.CacheLocation, "Thumbnails");
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, Convert.ToHexString(SHA256.HashData(key)) + ".jpg");
    }
}
