using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.UI.Helpers;

namespace Koukei.UI.Services;

internal sealed class AudioLyricsPreferenceStore
{
    private readonly Func<string> _dataDirectory = () => DataLocationHelper.UserDataLocation;
    public event EventHandler? Changed;
    public async Task<AudioLyricsPreferences> GetAsync(string audioPath, CancellationToken token = default)
    {
        var path = PreferencePath(audioPath);
        if (!File.Exists(path)) return new();
        var value = JsonSerializer.Deserialize<AudioLyricsPreferences>(await File.ReadAllTextAsync(path, token)) ?? new();
        if (value.OffsetMilliseconds is < -30000 or > 30000) throw new InvalidDataException("Invalid lyrics offset.");
        return value;
    }

    public async Task SaveAsync(string audioPath, AudioLyricsPreferences value, CancellationToken token = default)
    {
        if (value.OffsetMilliseconds is < -30000 or > 30000) throw new ArgumentOutOfRangeException(nameof(value));
        value = value with { PreferredLyricsPath = string.IsNullOrWhiteSpace(value.PreferredLyricsPath) ? null : Path.GetFullPath(value.PreferredLyricsPath) };
        await KoukeiSonar.Exchange.PlaybackExchange.WriteAsync(PreferencePath(audioPath), value, token);
        if (Changed is { } handlers)
            foreach (EventHandler handler in handlers.GetInvocationList())
                try { handler(this, EventArgs.Empty); } catch { /* A closed view must not turn a committed write into a save failure. */ }
    }

    private string PreferencePath(string audioPath) => Path.Combine(_dataDirectory(),
        "AudioLyrics", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(audioPath).ToUpperInvariant()))) + ".json");
}
