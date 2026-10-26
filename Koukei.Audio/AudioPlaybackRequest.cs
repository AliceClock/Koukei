namespace Koukei.Audio;

public sealed record AudioPlaybackRequest(
    string FilePath,
    string? Title = null,
    Guid SessionId = default,
    bool StartPaused = false);
