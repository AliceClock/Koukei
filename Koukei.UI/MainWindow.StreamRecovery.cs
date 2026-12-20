using System;
using System.Threading.Tasks;
using System.Net.NetworkInformation;
using Koukei.Application.Playback;
using Koukei.Audio;
using Koukei.Mpv;
using Koukei.Video;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    private Guid _watchedSession;
    private Guid _diagnosedSession;
    private Guid _retryItem;
    private long _firstRetry;
    private int _reopens;
    private StreamFailure _streamFailure;

    internal string StreamMessage(Guid session) =>
        T("Network" + (_diagnosedSession == session ? _streamFailure : StreamFailure.Retry));

    private static bool NeedsRecovery(PlaybackSnapshot state)
    {
        if (state.Video?.Network != null)
            return state.Video.Status == VideoPlaybackStatus.Failed ||
                state.Video is { IsPaused: false, Network.Buffering: true };
        if (state.Audio?.Network != null)
            return state.Audio is { Status: AudioPlaybackStatus.Playing, Network.Buffering: true } ||
                state.Audio.Status == AudioPlaybackStatus.Failed &&
                (state.Audio.ErrorMessage?.StartsWith("libmpv:", StringComparison.Ordinal) == true ||
                 state.Output?.Failure?.Code == AudioOutputFailureCode.TimedOut);
        return false;
    }

    private void ObserveStream(PlaybackSnapshot state)
    {
        if (!NeedsRecovery(state)) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_closing && state.SessionId != _watchedSession && state.SessionId != _diagnosedSession &&
                _player.Snapshot.SessionId == state.SessionId && _player.StreamEntry is { } item)
                _ = WatchStreamAsync(item, state.SessionId);
        });
    }

    // End the backoff early when Windows reports a new route (for example
    // after switching Wi-Fi). No listener survives the interrupted session.
    private static async Task WaitForRouteAsync(int milliseconds, System.Threading.CancellationToken token)
    {
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, EventArgs args) => changed.TrySetResult();
        NetworkChange.NetworkAddressChanged += OnChanged;
        try { await changed.Task.WaitAsync(TimeSpan.FromMilliseconds(milliseconds), token); }
        catch (TimeoutException) { }
        finally { NetworkChange.NetworkAddressChanged -= OnChanged; }
    }

    private async Task WatchStreamAsync(PlaybackQueueEntry item, Guid session)
    {
        _watchedSession = session;
        var token = _networkLifetime.Token;
        bool StillInterrupted() => !_closing && _player.Snapshot is { } now && now.SessionId == session &&
            _player.StreamEntry?.Network == item.Network && NeedsRecovery(now);
        try
        {
            // Give libavformat's byte-range reconnect a chance to finish first.
            var state = _player.Snapshot;
            static double Position(PlaybackSnapshot snapshot) => snapshot.Audio?.Position ?? snapshot.Video?.Position ?? 0;
            var position = Position(state);
            if (GetTransportState(state) != TransportState.Failed)
            {
                for (int second = 0; second < 16; second++)
                {
                    await Task.Delay(1000, token);
                    if (!StillInterrupted()) return;
                    state = _player.Snapshot;
                    if (GetTransportState(state) == TransportState.Failed) break;
                    if (Position(state) != position) return;
                }
            }
            if (!StillInterrupted()) return;
            var source = item.Network!;
            bool started = Position(state) > 0 || position > 0;
            for (var attempt = 0; attempt < 8 && StillInterrupted(); attempt++)
            {
                var failure = await source.DiagnoseAsync(token);
                var healthy = failure == null;
                var reason = failure ?? (!started && attempt == 0 ? StreamFailure.Format : StreamFailure.Retry);
                if (!StillInterrupted()) return;
                _diagnosedSession = session;
                _streamFailure = reason;
                var message = StreamMessage(session);
                if (state.Video != null) VideoPlayerView.ShowStreamFailure(session, message);
                else if (AudioFrame.Content is Pages.AudioPlayerPage music) music.RefreshError();
                if (reason is not (StreamFailure.Timeout or StreamFailure.Retry)) return;
                if (_retryItem != item.QueueEntryId || Environment.TickCount64 - _firstRetry > 120000)
                {
                    _firstRetry = Environment.TickCount64;
                    _retryItem = item.QueueEntryId;
                    _reopens = 0;
                }
                if (_reopens >= 3) return;
                if (!healthy || attempt == 0) await WaitForRouteAsync(Math.Min(30000, 1000 << attempt), token);
                if (!StillInterrupted()) return;
                if (!healthy) continue;
                _reopens++;
                await _player.RefreshStreamAsync(item, session, null, token, Position(_player.Snapshot));
                return;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            // The new session publishes its own error. Do not surface a raw
            // native command, URI or header from an abandoned attempt.
            if (!_closing && _player.Snapshot.SessionId == session)
                ReportError(new InvalidOperationException(T("NetworkRetry")));
        }
        finally
        {
            if (_watchedSession == session) _watchedSession = Guid.Empty;
            if (!_closing && _diagnosedSession == session && _player.Snapshot.SessionId == session &&
                GetTransportState(_player.Snapshot) != TransportState.Failed)
                _diagnosedSession = Guid.Empty;
        }
    }
}
