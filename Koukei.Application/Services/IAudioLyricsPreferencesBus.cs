using Koukei.Application.Models;

namespace Koukei.Application.Services;

public interface IAudioLyricsPreferencesBus
{
    Task<AudioLyricsPreferences> GetAsync(Guid mediaFileId, CancellationToken cancellationToken = default);
    Task SaveAsync(Guid mediaFileId, AudioLyricsPreferences preferences, CancellationToken cancellationToken = default);
}
