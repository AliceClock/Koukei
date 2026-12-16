namespace Koukei.Audio;

public sealed record AudioPlaybackRequest(
    string FilePath,
    string? Title = null,
    Guid SessionId = default,
    bool StartPaused = false)
{
    internal bool FixedExclusiveRate { get; init; }

    // Snapshot only. The coordinator still confirms the next entry at every boundary.
    internal IReadOnlyList<PreparedAudio> Following { get; init; } = [];
}
