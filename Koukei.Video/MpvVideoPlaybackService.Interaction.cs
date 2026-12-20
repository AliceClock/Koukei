namespace Koukei.Video;

public sealed partial class MpvVideoPlaybackService
{
    // A second command (including an explicit pause while already paused)
    // invalidates the right of a seek or a window restore to resume playback.
    private object? _pauseOwner;

    internal Task PauseTemporarilyAsync(Guid session, object owner) => ExecuteAsync(() =>
    {
        if (session != SessionId || !_isInitialized || _isShutdown || _displayPause != null ||
            !TryGetPropertyFlag(_handle, "pause", out var paused) || paused) return;
        lock (_playbackStateLock)
            if (_playbackState.Status != VideoPlaybackStatus.Playing) return;
        Property("pause", "yes");
        _pauseOwner = owner;
    }, CancellationToken.None);

    internal Task ResumeTemporaryPauseAsync(Guid session, object owner) => ExecuteAsync(() =>
    {
        if (session != SessionId || !ReferenceEquals(_pauseOwner, owner)) return;
        _pauseOwner = null;
        if (_isShutdown || !_isInitialized || _displayPause != null) return;
        lock (_playbackStateLock)
            if (_playbackState.Status is not (VideoPlaybackStatus.Playing or VideoPlaybackStatus.Paused)) return;
        Property("pause", "no");
    }, CancellationToken.None);

    internal Task AdjustZoomAsync(Guid session, int steps) => ExecuteAsync(() =>
    {
        if (session == SessionId && _isInitialized && !_isShutdown)
            ApplyTransform(_transform with { Zoom = Math.Clamp(Math.Round(_transform.Zoom + .1 * steps, 4), -2, 2) });
    }, CancellationToken.None);

    internal Task UseDefaultDeviceAsync(Guid session, string lostDevice) => ExecuteAsync(() =>
    {
        if (session != SessionId || !_isInitialized || _isShutdown || _display.Device != lostDevice) return;
        Property("audio-device", "auto");
        _display = _display with { Device = "auto" };
    }, CancellationToken.None);
}
