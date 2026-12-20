using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Audio;
using KoukeiSonar.Exchange;

namespace Koukei.UI.Services;

internal sealed class AudioLyricsPreferenceStore(string dataDirectory)
{
    public event Action<string, CueTrack?>? Changed;

    public async Task<AudioLyricsPreferences> GetAsync(string audioPath, CueTrack? cue = null, CancellationToken token = default)
    {
        var path = PreferencePath(audioPath, cue);
        if (!File.Exists(path)) return new();
        var value = JsonSerializer.Deserialize<AudioLyricsPreferences>(await File.ReadAllTextAsync(path, token), JsonSerializerOptions.Web) ?? new();
        Validate(value);
        return value;
    }

    public async Task SaveAsync(string audioPath, AudioLyricsPreferences value, CueTrack? cue = null, CancellationToken token = default)
    {
        Validate(value);
        value = value with { PreferredLyricsPath = string.IsNullOrWhiteSpace(value.PreferredLyricsPath) ? null : Path.GetFullPath(value.PreferredLyricsPath) };
        var path = PreferencePath(audioPath, cue);
        for (int delay = 15; ; delay *= 2)
        {
            try
            {
                await PlaybackExchange.WriteAsync(path, value, token);
                break;
            }
            catch (Exception ex) when (PreferenceFile.CanRetry(ex, path, delay))
            {
                await Task.Delay(delay, token);
            }
        }
        if (Changed is { } handlers)
            foreach (Action<string, CueTrack?> handler in handlers.GetInvocationList())
                try { handler(audioPath, cue); } catch { /* A closed view must not turn a committed write into a save failure. */ }
    }

    private static void Validate(AudioLyricsPreferences value)
    {
        if (value.OffsetMilliseconds is < -30000 or > 30000 ||
            !double.IsFinite(value.Rate) || value.Rate is < AudioLyricsTimeline.MinimumRate or > AudioLyricsTimeline.MaximumRate ||
            !Enum.IsDefined(value.Source))
            throw new InvalidDataException("Invalid lyrics preferences.");
    }

    public async Task<AudioLyricsEncoding> GetEncodingAsync(string file, CancellationToken token = default)
    {
        var path = EncodingPath(file);
        if (!File.Exists(path)) return AudioLyricsEncoding.Auto;
        try
        {
            var value = JsonSerializer.Deserialize<AudioLyricsEncoding>(await File.ReadAllTextAsync(path, token));
            if (Enum.IsDefined(value)) return value;
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid lyrics encoding.", ex); }
        throw new InvalidDataException("Invalid lyrics encoding.");
    }

    public Task SaveEncodingAsync(string file, AudioLyricsEncoding encoding)
    {
        if (!Enum.IsDefined(encoding)) throw new ArgumentOutOfRangeException(nameof(encoding));
        var path = EncodingPath(file);
        if (encoding != AudioLyricsEncoding.Auto) return PlaybackExchange.WriteAsync(path, encoding);
        if (Directory.Exists(Path.GetDirectoryName(path))) File.Delete(path);
        return Task.CompletedTask;
    }

    private string EncodingPath(string file) => Path.Combine(dataDirectory, "AudioLyrics", "Encodings", Key(file));

    // Preserve the previous physical-file key. Track numbers are unique within a sheet.
    private string PreferencePath(string audioPath, CueTrack? cue) => Path.Combine(dataDirectory, "AudioLyrics", TrackKey(audioPath, cue));

    internal static string TrackKey(string audioPath, CueTrack? cue) =>
        cue is null ? Key(audioPath) : Key(cue.Sheet, FormattableString.Invariant($"\0{cue.Number}"));

    private static string Key(string file, string suffix = "") =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((Koukei.Mpv.NetworkMedia.IsKey(file) ? file : Path.GetFullPath(file)).ToUpperInvariant() + suffix))) + ".json";
}
