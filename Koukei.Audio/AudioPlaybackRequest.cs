namespace Koukei.Audio;

public sealed record AudioPlaybackRequest(
    string FilePath,
    string? Title = null,
    Guid SessionId = default,
    bool StartPaused = false)
{
    internal Koukei.Mpv.NetworkMedia? Network { get; init; }
    internal bool Gapless { get; init; }
    internal bool FixedExclusiveRate { get; init; }
    internal CueTrack? Cue { get; init; }

    // Snapshot only. The coordinator still confirms the next entry at every boundary.
    internal IReadOnlyList<PreparedAudio> Following { get; init; } = [];
}
