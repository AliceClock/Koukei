using System.Diagnostics;
using Koukei.Mpv.Interop;
using LibMpv.Managed.Interop;

namespace Koukei.Video;

public sealed partial class MpvVideoPlaybackService
{
    // A new request replaces the previous ticket even for the same file and target.
    private sealed class SeekCheck(Guid session, long file, double target)
    {
        public Guid Session { get; } = session;
        public long File { get; } = file;
        public double Target { get; } = target;
        public long Issued { get; } = Stopwatch.GetTimestamp();
        public bool Started { get; set; }
        public TaskCompletionSource<double?> Landing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private SeekCheck? _seekCheck;
    private bool _trackChanged;

    private void ResetSeek(bool trackChanged = false)
    {
        lock (_fileLoadLock)
        {
            _trackChanged = trackChanged;
            _seekCheck?.Landing.TrySetResult(null);
            _seekCheck = null;
        }
    }

    // mpv's own revert-seek also observes resume and correction seeks. Only a
    // committed user jump may replace our marker, and only for this file load.
    private sealed record SeekOrigin(Guid Session, long File, double Position);
    private SeekOrigin? _undoSeek;

    public bool CanUndoSeek(Guid session)
    {
        lock (_fileLoadLock) return _isCurrentFileLoaded && _undoSeek is { } point &&
            point.Session == session && point.File == _fileLoadVersion;
    }

    public Task UserSeekAsync(Guid session, double seconds, bool relative = false, CancellationToken token = default)
    {
        if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        return SeekAsync(seconds, relative, token, session);
    }

    public Task UndoSeekAsync(Guid session, CancellationToken token = default) =>
        SeekAsync(0, false, token, session, undo: true);

    private async Task SeekAsync(double value, bool relative, CancellationToken token, Guid? user = null, bool undo = false)
    {
        SeekCheck? check = null;
        try
        {
            // Only a seek following an actual selection change needs confirmation.
            // Never hold the command gate while waiting for the event loop.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                check = await ExecuteAsync(() => IssueSeek(value, relative, check, user, undo), token).ConfigureAwait(false);
                if (check is null) return;
                var actual = await check.Landing.Task.WaitAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                if (actual is null) return;
                if (attempt == 1)
                    Trace.TraceWarning("Video seek landed at {0:F3}s after correction, expected {1:F3}s.", actual, check.Target);
            }
        }
        catch (TimeoutException) when (check is not null)
        {
            Trace.TraceWarning("Video seek to {0:F3}s was not confirmed before timeout.", check.Target);
        }
        finally
        {
            lock (_fileLoadLock)
            {
                if (_seekCheck == check) _seekCheck = null;
            }
        }
    }

    private SeekCheck? IssueSeek(double value, bool relative, SeekCheck? retry, Guid? user, bool undo)
    {
        if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown) return null;
        VideoPlaybackState state;
        lock (_playbackStateLock) state = _playbackState;
        if (!state.IsSeekable || state.Duration <= 0) return null;

        SeekCheck? check = null;
        SeekOrigin? origin = null;
        lock (_fileLoadLock)
        {
            if (user.HasValue && retry == null)
            {
                if (user != state.SessionId || !_isCurrentFileLoaded) return null;
                if (undo)
                {
                    if (!CanUndoSeek(state.SessionId)) return null;
                    value = _undoSeek!.Position;
                }
                var from = TryGetPropertyDouble(_handle, "time-pos", out var current) ? current : state.Position;
                origin = new(state.SessionId, _fileLoadVersion, from);
                value = Math.Clamp(relative ? from + value : value, 0, state.Duration);
                relative = false;
            }
            if (retry is not null && (retry != _seekCheck || retry.Session != state.SessionId ||
                retry.File != _fileLoadVersion || !_isCurrentFileLoaded)) return null;
            // A newer seek may supersede a still unconfirmed post-selection seek.
            // Transfer the landing check to the new target before retiring the old one.
            if (_trackChanged || _seekCheck is not null)
            {
                var position = relative && TryGetPropertyDouble(_handle, "time-pos", out var now) ? now : state.Position;
                value = retry?.Target ?? Math.Clamp(relative ? position + value : value, 0, state.Duration);
                relative = false;
                if (value < state.Duration) check = new(state.SessionId, _fileLoadVersion, value);
            }
            _trackChanged = false;
            _seekCheck?.Landing.TrySetResult(null);
            _seekCheck = check;
        }

        var error = MpvCommandInvoker.Invoke(_handle, "seek", FormatDouble(value), relative ? "relative+exact" : "absolute+exact");
        // A playlist transition may make the file unseekable before the observed flag changes.
        if (error == MpvError.Success)
        {
            if (origin != null && Math.Abs(origin.Position - value) > .001)
                lock (_fileLoadLock) _undoSeek = origin;
            return check;
        }
        ResetSeek();
        if (error != MpvError.Command) ThrowIfError("mpv seek failed", error);
        return null;
    }

    private void ObserveSeek(MpvHandle handle, MpvEventId id)
    {
        SeekCheck? check;
        lock (_fileLoadLock)
        {
            check = _seekCheck;
            if (check is null || check.File != _fileLoadVersion) return;
            if (id == MpvEventId.Seek)
            {
                check.Started = true;
                return;
            }
            if (!check.Started) return;
        }

        // Before PlaybackRestart time-pos can still be mpv's requested target.
        if (!TryGetPropertyFlag(handle, "seeking", out var seeking) || seeking ||
            !TryGetPropertyDouble(handle, "time-pos", out var position)) return;
        var frame = TryGetPropertyDouble(handle, "container-fps", out var fps) && fps > 0 ? 1 / fps : .04;
        VideoPlaybackState state;
        lock (_playbackStateLock) state = _playbackState;
        var tolerance = Math.Max(frame, state.IsPaused ? .04 : .1);
        var advance = state.IsPaused ? 0 : Stopwatch.GetElapsedTime(check.Issued).TotalSeconds * state.Speed;
        var offset = position - check.Target;
        check.Landing.TrySetResult(offset < -tolerance || offset > advance + tolerance ? position : null);
    }
}
