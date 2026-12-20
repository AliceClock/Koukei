using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.Application.Models;
using Microsoft.UI.Dispatching;

namespace Koukei.UI.Services;

/// <summary>One UI-thread presentation session shared by the floating bar and the full player.</summary>
internal sealed class AudioPlayerSession(IAudioPlaybackService player, PlaybackCoordinator queue) : INotifyPropertyChanged, IDisposable
{
    private DispatcherQueue? _dispatcher;
    private DispatcherQueueTimer? _clock;
    private readonly object _stateGate = new();
    private AudioPlaybackState? _pendingState;
    private long _pendingTimestamp;
    private bool _dispatchPending;
    private long _timestamp;
    private CancellationTokenSource? _seek;
    private CancellationTokenSource? _volume;
    private double? _requestedPosition;
    private double? _preview;
    private double? _requestedVolume;
    private long _requestTime;
    private double? _confirmedSeek;
    private long _confirmationTime;
    private double _lastAudibleVolume = 100;
    private bool _disposed;
    private Guid _metadataSessionId;
    private AudioPlayerPageModel? _lyrics;
    private AudioLyricsPreferenceStore? _lyricPreferences;
    private (long Version, Guid? Entry, string? Attachment) _lyricSource;
    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? StateChanged;
    public event EventHandler? PositionChanged;
    public event EventHandler? MediaChanged;
    public AudioPlaybackState State { get; private set; } = AudioPlaybackState.Empty;
    public AudioMediaMetadata? Metadata { get; private set; }
    internal AudioMediaMetadata? MetadataFor(Guid session) => _metadataSessionId == session ? Metadata : null;
    public string? Error { get; private set; }
    public bool HasMedia => State.Status != AudioPlaybackStatus.None;
    public bool CanControl => State.Status is AudioPlaybackStatus.Playing or AudioPlaybackStatus.Paused or AudioPlaybackStatus.Stopped;
    public bool CanSeek => State.Status is AudioPlaybackStatus.Playing or AudioPlaybackStatus.Paused && State.IsSeekable && State.Duration > 0;
    public double Position { get; private set; }
    public double Volume => _requestedVolume ?? State.Volume;
    public long MediaVersion { get; private set; }
    public PlaybackQueueItem? CurrentItem =>
        queue.Snapshot.CurrentItem is { Kind: MediaLibraryItemKind.Audio } item &&
        string.Equals(item.FilePath, Metadata?.FilePath, StringComparison.OrdinalIgnoreCase) ? item : null;
    public bool CanPrevious => queue.CanPlayPrevious;
    public bool CanNext => queue.CanPlayNext;
    public bool Shuffle => queue.IsShuffleEnabled;
    public AudioRepeatMode Repeat => queue.RepeatMode;

    // Both lyric surfaces use one document, including in-flight timing edits and late metadata.
    internal AudioPlayerPageModel GetLyrics(AudioLyricsPreferenceStore preferences)
    {
        if (_lyrics is not null) return _lyrics;
        _lyrics = new(preferences);
        _lyricPreferences = preferences;
        preferences.Changed += LyricPreferencesChanged;
        MediaChanged += LyricMediaChanged;
        ReloadLyrics();
        return _lyrics;
    }

    internal bool HasCurrentLyrics => _lyrics is { IsLoading: false } && _metadataSessionId == State.SessionId &&
        _lyricSource.Entry is { } entry && entry == queue.Snapshot.QueueEntryId && State.SessionId == queue.Snapshot.SessionId &&
        queue.Snapshot.CurrentItem?.Kind == MediaLibraryItemKind.Audio;

    private void LyricPreferencesChanged(string path, CueTrack? cue)
    {
        if (_lyrics is { IsSaving: false } lyrics && lyrics.Cue == cue &&
            string.Equals(lyrics.Path, path, StringComparison.OrdinalIgnoreCase)) ReloadLyrics();
    }

    private void LyricMediaChanged(object? sender, EventArgs args)
    {
        var item = CurrentItem;
        if (_lyricSource == (MediaVersion, item?.QueueEntryId, item?.PreferredAttachmentPath))
            _ = _lyrics!.UpdateEmbeddedAsync(Metadata?.Lyrics);
        else ReloadLyrics();
    }

    internal void ReloadLyrics()
    {
        var item = CurrentItem;
        _lyricSource = (MediaVersion, item?.QueueEntryId, item?.PreferredAttachmentPath);
        _ = _lyrics!.LoadAsync(Metadata?.FilePath ?? item?.FilePath, Metadata?.Lyrics,
            item?.PreferredAttachmentPath, item?.Cue);
    }

    public void Start(DispatcherQueue dispatcher)
    {
        if (_dispatcher is not null) return;
        _dispatcher = dispatcher;
        _clock = dispatcher.CreateTimer();
        _clock.Interval = TimeSpan.FromMilliseconds(50);
        _clock.Tick += ClockTick;
        player.StateChanged += PlayerStateChanged;
        player.MediaChanged += PlayerMediaChanged;
        queue.PlaybackQueueChanged += QueueChanged;
        queue.AudioPlaybackOptionsChanged += QueueChanged;
    }

    private void QueueChanged(object? sender, EventArgs args) => _dispatcher?.TryEnqueue(() =>
    {
        if (_disposed) return;
        StateChanged?.Invoke(this, EventArgs.Empty);
        MediaChanged?.Invoke(this, EventArgs.Empty);
    });

    private void PlayerMediaChanged(object? sender, AudioMediaChangedEventArgs args) => _dispatcher?.TryEnqueue(() =>
    {
        if (_disposed || args.SessionId != (_pendingState ?? State).SessionId) return;
        if (_metadataSessionId != args.SessionId)
        {
            CancelRequests();
            _metadataSessionId = args.SessionId;
            MediaVersion++;
        }
        Metadata = args.Metadata;
        Error = null;
        MediaChanged?.Invoke(this, EventArgs.Empty);
    });

    private void PlayerStateChanged(object? sender, AudioPlaybackStateChangedEventArgs args)
    {
        lock (_stateGate)
        {
            if (_disposed) return;
            _pendingState = args.State;
            _pendingTimestamp = Stopwatch.GetTimestamp();
            if (_dispatchPending) return;
            _dispatchPending = true;
        }
        if (_dispatcher?.TryEnqueue(ApplyPendingState) != true)
            lock (_stateGate) _dispatchPending = false;
    }

    private void ApplyPendingState()
    {
        AudioPlaybackState? state;
        lock (_stateGate)
        {
            state = _pendingState;
            _timestamp = _pendingTimestamp;
            _pendingState = null;
            _dispatchPending = false;
        }
        if (_disposed || state is null) return;
        if ((state.Status is AudioPlaybackStatus.None or AudioPlaybackStatus.Loading) && State.Status != state.Status)
            CancelRequests();
        State = state;
        if (state.Status == AudioPlaybackStatus.None)
        {
            Error = null;
            Metadata = null;
            MediaVersion++;
            MediaChanged?.Invoke(this, EventArgs.Empty);
        }
        if (!string.IsNullOrWhiteSpace(state.ErrorMessage)) Error = state.ErrorMessage;
        if (_requestedPosition is double position)
        {
            if (Math.Abs(state.Position - position) <= .75)
            { _requestedPosition = null; _confirmedSeek = position; _confirmationTime = Stopwatch.GetTimestamp(); }
            else if (Stopwatch.GetElapsedTime(_requestTime).TotalSeconds > 2) _requestedPosition = null;
        }
        if (_requestedVolume is double volume && Math.Abs(volume - state.Volume) < 1) _requestedVolume = null;
        if (!state.IsDoP && state.Volume > 0) _lastAudibleVolume = state.Volume;
        if (state.Status == AudioPlaybackStatus.Playing) _clock?.Start(); else _clock?.Stop();
        UpdatePosition();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(State)));
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClockTick(DispatcherQueueTimer sender, object args) => UpdatePosition();
    private void UpdatePosition()
    {
        var projected = State.Position + (State.Status == AudioPlaybackStatus.Playing && State.Network?.Buffering != true && _timestamp != 0
            ? Stopwatch.GetElapsedTime(_timestamp).TotalSeconds * State.Speed : 0);
        if (_confirmedSeek is double confirmed)
        {
            if (Stopwatch.GetElapsedTime(_confirmationTime).TotalMilliseconds < 500 && Math.Abs(State.Position - confirmed) > .75)
                projected = confirmed + (State.Status == AudioPlaybackStatus.Playing ? Stopwatch.GetElapsedTime(_confirmationTime).TotalSeconds * State.Speed : 0);
            else if (Stopwatch.GetElapsedTime(_confirmationTime).TotalMilliseconds >= 500) _confirmedSeek = null;
        }
        Position = Math.Clamp(_preview ?? _requestedPosition ?? projected, 0, State.Duration > 0 ? State.Duration : double.MaxValue);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Position)));
        PositionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void PreviewSeek(double value) { _preview = value; UpdatePosition(); }
    public void CancelPreview() { _preview = null; UpdatePosition(); }
    public Task SeekByAsync(double delta) => SeekAsync(Position + delta);
    private (Guid Session, double Start, double End)? _range;
    internal (double Start, double End)? MusicRange => _range is { } value && value.Session == State.SessionId && HasLyricLoop
        ? (value.Start, value.End) : null;

    internal async Task SetMusicRangeAsync(Guid session, double start, double end)
    {
        if (State.SessionId != session || !CanSeek || !(start >= 0 && end > start && end <= State.Duration)) return;
        await SetLyricLoopAsync(session, (start, end));
        if (State.SessionId == session && HasLyricLoop) _range = (session, start, end);
    }

    internal bool HasLyricLoop => player is MpvAudioPlaybackService native && native.HasLyricLoop(State.SessionId);
    internal Task SetLyricLoopAsync(Guid session, (double Start, double End)? range)
    {
        if (player is not MpvAudioPlaybackService native || session != State.SessionId) return Task.CompletedTask;
        _range = null;
        if (range.HasValue)
        {
            _seek?.Cancel();
            _requestedPosition = _confirmedSeek = null;
        }
        return native.SetLyricLoopAsync(session, range);
    }
    public async Task SeekAsync(double value)
    {
        if (!CanSeek || !double.IsFinite(value)) return;
        _preview = null;
        _seek?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _seek = cancellation;
        var version = MediaVersion;
        var sessionId = State.SessionId;
        _confirmedSeek = null;
        var target = Math.Clamp(value, 0, State.Duration);
        _requestedPosition = target;
        _requestTime = Stopwatch.GetTimestamp();
        UpdatePosition();
        try
        {
            await Task.Delay(80, cancellation.Token);
            if (version != MediaVersion) return;
            await queue.SeekAbsoluteAsync(target, sessionId, cancellation.Token);
            await Task.Delay(1600, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) { if (version == MediaVersion) ReportError(ex); }
        finally
        {
            if (ReferenceEquals(_seek, cancellation))
            {
                _seek = null;
                _requestedPosition = null;
                UpdatePosition();
            }
        }
    }

    public async Task SetVolumeAsync(double value, bool immediately = false)
    {
        if (State.IsDoP || !double.IsFinite(value)) return;
        _volume?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _volume = cancellation;
        _requestedVolume = Math.Clamp(value, 0, 100);
        var target = _requestedVolume.Value;
        var version = MediaVersion;
        StateChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            if (!immediately) await Task.Delay(60, cancellation.Token);
            await player.SetVolumeAsync(target, cancellation.Token);
            await Task.Delay(1000, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) { if (version == MediaVersion) ReportError(ex); }
        finally
        {
            if (ReferenceEquals(_volume, cancellation)) { _volume = null; _requestedVolume = null; StateChanged?.Invoke(this, EventArgs.Empty); }
        }
    }

    public Task TogglePlaybackAsync() => RunAsync(() => queue.SetPausedAsync(State.Status == AudioPlaybackStatus.Playing, State.SessionId));
    public Task ToggleMuteAsync() => RunAsync(async () =>
    {
        if (State.IsDoP) return;
        if (State.IsMuted) await player.SetMutedAsync(false);
        else if (Volume <= 0) await player.SetVolumeAsync(_lastAudibleVolume);
        else await player.SetMutedAsync(true);
    });
    public Task SetSpeedAsync(double value) => State.IsDoP ? Task.CompletedTask : RunAsync(() => queue.SetSpeedAsync(value, State.SessionId));
    public Task PreviousAsync(PlayerActivationIntent intent = PlayerActivationIntent.UserInitiated) =>
        RunAsync(() => queue.PlayPreviousAsync(activationIntent: intent));
    public Task NextAsync(PlayerActivationIntent intent = PlayerActivationIntent.UserInitiated) =>
        RunAsync(() => queue.PlayNextAsync(activationIntent: intent));
    public Task RetryAsync() => RunAsync(() => queue.RetryOutputAsync());
    public void ToggleShuffle() => queue.IsShuffleEnabled = !queue.IsShuffleEnabled;
    public void CycleRepeat() => queue.RepeatMode = queue.RepeatMode switch
    { AudioRepeatMode.Off => AudioRepeatMode.All, AudioRepeatMode.All => AudioRepeatMode.One, _ => AudioRepeatMode.Off };
    public async Task RunAsync(Func<Task> command)
    {
        var version = MediaVersion;
        Error = null;
        try { await command(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (version == MediaVersion) ReportError(ex); }
    }
    public void ReportError(Exception ex) { Error = ex.Message; StateChanged?.Invoke(this, EventArgs.Empty); }
    private void CancelRequests()
    {
        _seek?.Cancel(); _volume?.Cancel();
        _seek = _volume = null;
        _requestedPosition = _requestedVolume = _preview = _confirmedSeek = null;
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_lyricPreferences != null) _lyricPreferences.Changed -= LyricPreferencesChanged;
        MediaChanged -= LyricMediaChanged;
        _lyrics?.Dispose();
        CancelRequests();
        _clock?.Stop();
        if (_clock is not null) _clock.Tick -= ClockTick;
        player.StateChanged -= PlayerStateChanged;
        player.MediaChanged -= PlayerMediaChanged;
        queue.PlaybackQueueChanged -= QueueChanged;
        queue.AudioPlaybackOptionsChanged -= QueueChanged;
    }
}
