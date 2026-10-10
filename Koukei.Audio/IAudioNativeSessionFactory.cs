using Koukei.Mpv;

namespace Koukei.Audio;

public interface IAudioNativeSessionFactory
{
    IMpvPlaybackSession Create(Guid sessionId, IReadOnlyDictionary<string, string> options, IEnumerable<string> properties);
}

internal sealed class AudioNativeSessionFactory : IAudioNativeSessionFactory
{
    public IMpvPlaybackSession Create(Guid sessionId, IReadOnlyDictionary<string, string> options, IEnumerable<string> properties) =>
        new MpvPlaybackSession(sessionId, options, properties);
}
