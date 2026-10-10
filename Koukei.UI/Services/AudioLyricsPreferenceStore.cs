using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Helpers;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.UI.Services;

internal sealed class AudioLyricsPreferenceStore
{
    private readonly IServiceScopeFactory scopes;
    private readonly Func<string> _dataDirectory;
    public AudioLyricsPreferenceStore(IServiceScopeFactory scopes) : this(scopes, () => DataLocationHelper.UserDataLocation) { }
    internal AudioLyricsPreferenceStore(IServiceScopeFactory scopes, Func<string> dataDirectory)
    { this.scopes = scopes; _dataDirectory = dataDirectory; }
    public event EventHandler? Changed;
    public async Task<AudioLyricsPreferences> GetAsync(Guid? fileId, string audioPath, CancellationToken token = default)
    {
        if (fileId is { } id)
        {
            using var scope = scopes.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IAudioLyricsPreferencesBus>().GetAsync(id, token);
        }
        var path = PreferencePath(audioPath);
        if (!File.Exists(path)) return new();
        var value = JsonSerializer.Deserialize<AudioLyricsPreferences>(await File.ReadAllTextAsync(path, token)) ?? new();
        if (value.OffsetMilliseconds is < -30000 or > 30000) throw new InvalidDataException("Invalid lyrics offset.");
        return value;
    }

    public async Task SaveAsync(Guid? fileId, string audioPath, AudioLyricsPreferences value, CancellationToken token = default)
    {
        if (value.OffsetMilliseconds is < -30000 or > 30000) throw new ArgumentOutOfRangeException(nameof(value));
        value = value with { PreferredLyricsPath = string.IsNullOrWhiteSpace(value.PreferredLyricsPath) ? null : Path.GetFullPath(value.PreferredLyricsPath) };
        if (fileId is { } id)
        {
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IAudioLyricsPreferencesBus>().SaveAsync(id, value, token);
        }
        else
        {
            var path = PreferencePath(audioPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(value), token);
                token.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        if (Changed is { } handlers)
            foreach (EventHandler handler in handlers.GetInvocationList())
                try { handler(this, EventArgs.Empty); } catch { /* A closed view must not turn a committed write into a save failure. */ }
    }

    private string PreferencePath(string audioPath) => Path.Combine(_dataDirectory(),
        "AudioLyrics", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(audioPath).ToUpperInvariant()))) + ".json");
}
