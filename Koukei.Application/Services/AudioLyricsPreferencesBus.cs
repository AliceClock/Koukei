using Koukei.Application.Models;
using Koukei.Data.Services;

namespace Koukei.Application.Services;

internal sealed class AudioLyricsPreferencesBus(AudioLyricsPreferenceStore store) : IAudioLyricsPreferencesBus
{
    public async Task<AudioLyricsPreferences> GetAsync(Guid mediaFileId, CancellationToken cancellationToken = default)
    {
        var value = await store.GetAsync(mediaFileId, cancellationToken);
        return new(value.PreferredLyricsPath, value.OffsetMilliseconds);
    }

    public Task SaveAsync(Guid mediaFileId, AudioLyricsPreferences preferences, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return store.SaveAsync(mediaFileId, new(preferences.PreferredLyricsPath, preferences.OffsetMilliseconds), cancellationToken);
    }
}
