using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Koukei.UI.Helpers;

namespace Koukei.UI.Services;

internal sealed class VideoPreferenceStore : IVideoPreferences
{
    private static string Location(string path) => Path.Combine(DataLocationHelper.UserDataLocation, "VideoPreferences",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((Koukei.Mpv.NetworkMedia.IsKey(path) ? path : Path.GetFullPath(path)).ToUpperInvariant()))) + ".json");

    public VideoPreferences Read(string file)
    {
        try
        {
            var path = Location(file);
            return File.Exists(path) ? JsonSerializer.Deserialize<VideoPreferences>(File.ReadAllBytes(path)) ?? new() : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            App.WriteStartupDiagnostic("Could not read video preferences.", ex);
            return new();
        }
    }

    public void Save(string file, VideoPreferences preferences)
    {
        var path = Location(file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(preferences));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
