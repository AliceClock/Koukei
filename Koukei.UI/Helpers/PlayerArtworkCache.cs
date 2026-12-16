using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Koukei.UI.Helpers;

internal static class PlayerArtworkCache
{
    internal static string GetPath(string mediaPath, string variant)
    {
        var info = new FileInfo(mediaPath);
        var key = Encoding.UTF8.GetBytes($"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{variant}");
        var folder = Path.Combine(DataLocationHelper.CacheLocation, "Thumbnails");
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, Convert.ToHexString(SHA256.HashData(key)) + ".jpg");
    }
}
