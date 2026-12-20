using System;
using System.IO;
using System.Text.Json;
using Koukei.Audio;
using Koukei.UI.Helpers;
namespace Koukei.UI.Services;
internal sealed class AudioOutputPreferenceStore
{
    private string PathName => Path.Combine(DataLocationHelper.UserDataLocation, "audio-output.json");
    public AudioOutputPreferences Load() {
        try {
            if (!File.Exists(PathName)) return new();
            var value = JsonSerializer.Deserialize<AudioOutputPreferences>(File.ReadAllText(PathName));
            if (value == null || string.IsNullOrWhiteSpace(value.DeviceId) || !Enum.IsDefined(value.Mode)) return new();
            return Enum.IsDefined(value.DsdMode) && value.DeviceId != "auto" && value.Mode == AudioOutputMode.Exclusive
                ? value : value with { DsdMode = DsdOutputMode.Pcm };
        } catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) {
            App.WriteStartupDiagnostic("Audio output preferences could not be read; using defaults.", ex); return new();
        }
    }
    public void Save(AudioOutputPreferences preferences) {
        var path = PathName; var staged = path + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(staged, JsonSerializer.Serialize(preferences));
        File.Move(staged, path, overwrite: true);
    }
}
