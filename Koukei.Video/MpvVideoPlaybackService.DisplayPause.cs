using LibMpv.Managed.Interop;

namespace Koukei.Video;

public sealed partial class MpvVideoPlaybackService
{
    // Hold the native clock while preparing a display or moving a lost output.
    // User transport intent remains authoritative for media keys and sleep.
    private volatile DisplayPause? _displayPause;
    internal long PresentedFrames => _renderer?.PresentedFrameCount ?? -1;

    private bool UserPaused(MpvHandle handle, bool fallback) =>
        _displayPause == null && (TryGetPropertyFlag(handle, "pause", out var paused) ? paused : fallback);

    private void PublishPause(bool paused)
    {
        if (paused && _displayPause != null) return;
        UpdatePlaybackState(state => state with
        {
            IsPaused = paused,
            Status = state.Status is VideoPlaybackStatus.Playing or VideoPlaybackStatus.Paused
                ? paused ? VideoPlaybackStatus.Paused : VideoPlaybackStatus.Playing : state.Status
        });
    }

    internal Task<DisplayPause?> PauseForDisplayLossAsync(Guid session) =>
        ExecuteAsync<DisplayPause?>(() =>
        {
            lock (_playbackStateLock)
            {
                if (_displayPause != null || _renderer == null || _isShutdown || session != _sessionId ||
                    _playbackState is not { Status: VideoPlaybackStatus.Playing, IsPaused: false }) return null;
            }
            if (!TryGetPropertyFlag(_handle, "pause", out var paused) || paused) return null;
            var pause = new DisplayPause(this, session);
            _displayPause = pause;
            try { Property("pause", "yes"); }
            catch { _displayPause = null; throw; }
            return pause;
        }, CancellationToken.None);

    internal sealed class DisplayPause(MpvVideoPlaybackService player, Guid session) : IAsyncDisposable
    {
        internal volatile bool PlaybackReady;

        internal bool IsCurrent => player._displayPause == this && player.SessionId == session;

        internal Task<bool> RedrawAsync() => player.ExecuteAsync(() =>
        {
            if (!IsCurrent || player._renderer is not { } renderer) return false;
            renderer.RequestRedraw();
            return true;
        }, CancellationToken.None);

        // A timeout or failed rebind must not let audio run under a blank frame.
        internal Task ResumeAsync() => FinishAsync(resume: true);
        public ValueTask DisposeAsync() => new(FinishAsync(resume: false));

        private Task FinishAsync(bool resume)
        {
            if (!IsCurrent) return Task.CompletedTask;
            return player.ExecuteAsync(() =>
            {
                if (!IsCurrent) return;
                player._displayPause = null;
                if (player._isShutdown) return;
                lock (player._playbackStateLock)
                    if (player._playbackState.Status != VideoPlaybackStatus.Playing) return;
                if (!resume) player.PublishPause(true);
                else
                {
                    try { player.Property("pause", "no"); }
                    catch { player.PublishPause(true); throw; }
                }
            }, CancellationToken.None);
        }
    }
}
