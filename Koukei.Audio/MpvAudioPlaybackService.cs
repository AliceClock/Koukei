using System.Globalization;
using Koukei.Mpv;
using LibMpv.Managed.Interop;

namespace Koukei.Audio;

public sealed partial class MpvAudioPlaybackService : IAudioContinuity, IAudioPlaybackService, IAudioOutputService, IAudioPlaybackLifecycle, IAsyncDisposable
{
    private static readonly string[] FormatProperties = ["audio-params/samplerate", "audio-params/channel-count", "audio-params/format",
        "audio-out-params/samplerate", "audio-out-params/channel-count", "audio-out-params/format"];
    private static readonly string[] Properties = ["path", "idle-active", "eof-reached", "time-pos", "duration", "pause", "volume", "mute", "speed", "seekable",
        "current-ao", .. FormatProperties];
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IAudioMetadataService _metadata;
    private readonly IAudioNativeSessionFactory _nativeFactory;
    private readonly IAudioOutputDeviceCatalog _devices;
    private readonly object _stateGate = new();
    private Session? _session;
    private AudioPlaybackRequest? _request;
    private AudioPlaybackState _state = AudioPlaybackState.Empty;
    private AudioEffects _effects = new();

    public async Task ApplyEffectsAsync(AudioEffects effects, CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (effects == _effects) return;
            if (_session is { Ended: 0 } session)
            {
                var filter = effects.Filter(session.Drain, session.StopAt, session.Timeline?.PackedFormat);
                if (_effects.Filter(session.Drain, session.StopAt, session.Timeline?.PackedFormat) != filter)
                    await session.Native.CommandAsync(token, "set", "af", filter).ConfigureAwait(false);
                if (_effects.Gain != effects.Gain)
                    await session.Native.CommandAsync(token, "set", "replaygain", effects.Gain).ConfigureAwait(false);
                _effects = effects;
                PublishOutput(Output with { HasSoftwareProcessing = HasProcessing(session.Native, Output.Source, Output.ApiOutput) });
            }
            _effects = effects;
        }
        finally { _gate.Release(); }
    }
    private AudioOutputPreferences _preferences = new();
    private AudioOutputSnapshot _output = new(Guid.Empty, new(), null, AudioOutputMode.Shared, AudioOutputStatus.Idle);
    private volatile bool _disposed;
    private volatile bool _outputRecoverySuspended;
    public void SetOutputRecoverySuspended(bool suspended) => _outputRecoverySuspended = suspended;
    private readonly object _backgroundGate = new();
    private readonly HashSet<Task> _background = [];
    private void TrackBackground(Func<Task> work) {
        lock (_backgroundGate) {
            if (_disposed) return;
            var task = work(); _background.Add(task);
            _ = task.ContinueWith(completed => { _ = completed.Exception; lock (_backgroundGate) _background.Remove(completed); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
    private long _requestGeneration;
    private CancellationTokenSource? _loading;
    private AudioPlaybackState? _retryControls;
    private AudioOutputRetry? _activeRetry;
    private int _deviceRefreshRequested;
    private int _deviceRefreshRunning;
    private static readonly TimeSpan FormatSettleInterval = TimeSpan.FromMilliseconds(100);
    private void CancelLoading() { lock (_stateGate) _loading?.Cancel(); }
    public event EventHandler<AudioPlaybackStateChangedEventArgs>? StateChanged;
    public event EventHandler<AudioMediaChangedEventArgs>? MediaChanged;
    public event EventHandler<AudioPlaybackEndedEventArgs>? PlaybackEnded;
    public event EventHandler<AudioOutputChangedEventArgs>? OutputChanged;
    public event EventHandler? OutputDevicesChanged;
    public AudioOutputSnapshot Output { get { lock (_stateGate) return _output; } }
    public AudioOutputPreferences OutputPreferences { get { lock (_stateGate) return _preferences; } }

    public MpvAudioPlaybackService(IAudioMetadataService metadata, IAudioOutputDeviceCatalog devices, AudioOutputPreferences? preferences = null, IAudioNativeSessionFactory? nativeFactory = null)
    {
        _nativeFactory = nativeFactory ?? new AudioNativeSessionFactory();
        _preferences = preferences ?? new();
        _metadata = metadata;
        _devices = devices;
        _devices.Changed += DevicesChanged;
    }
    public Task<IReadOnlyList<AudioOutputDevice>> GetOutputDevicesAsync(CancellationToken cancellationToken = default) =>
        Task.Run(_devices.GetDevices, cancellationToken);

    public async Task PlayAsync(AudioPlaybackRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var generation = Interlocked.Increment(ref _requestGeneration);
        CancelLoading();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (generation != Volatile.Read(ref _requestGeneration)) throw new OperationCanceledException("A newer playback request superseded this load.");
            var controls = Snapshot() with { Position = 0, Status = request.StartPaused ? AudioPlaybackStatus.Paused : AudioPlaybackStatus.Playing };
            await LoadCoreAsync(request, controls, null, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
    private async Task LoadCoreAsync(AudioPlaybackRequest request, AudioPlaybackState controls,
        AudioOutputRetry? retry, CancellationToken token)
    {
        using var loading = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (_stateGate) _loading = loading;
        token = loading.Token;
        _retryControls = controls;
        _activeRetry = retry;
        await ReleaseSessionAsync().ConfigureAwait(false);
        _request = request with { SessionId = Guid.NewGuid() };
        var id = _request.SessionId;
        var mode = retry?.UseSharedMode == true ? AudioOutputMode.Shared : OutputPreferences.Mode;
        AudioOutputDevice? device = null;
        Session? session = null;
        PublishState(controls with { SessionId = id, Status = AudioPlaybackStatus.Loading, Duration = 0,
            Backend = AudioPlaybackBackend.Mpv, ErrorMessage = null });
        PublishMedia(new(request.FilePath, request.Title ?? Path.GetFileNameWithoutExtension(request.FilePath), null, null, null), id);
        try
        {
            if (!File.Exists(request.FilePath)) throw new FileNotFoundException("The audio file is unavailable.", request.FilePath);
            device = await Task.Run(() => _devices.Resolve(OutputPreferences.DeviceId), token).ConfigureAwait(false);
            PublishOutput(new(id, OutputPreferences, device, mode, AudioOutputStatus.Initializing));
            var options = new Dictionary<string, string>
            {
                ["config"] = "no", ["load-scripts"] = "no", ["media-controls"] = "no", ["vid"] = "no", ["vo"] = "null",
                ["audio-display"] = "no", ["input-default-bindings"] = "no", ["input-vo-keyboard"] = "no",
                ["osc"] = "no", ["idle"] = "yes", ["pause"] = "yes", ["gapless-audio"] = mode == AudioOutputMode.Shared || request.FixedExclusiveRate ? "yes" : "no",
                ["ao"] = "wasapi", ["audio-device"] = device.Id,
                ["audio-exclusive"] = mode == AudioOutputMode.Exclusive ? "yes" : "no",
                ["audio-fallback-to-null"] = "no", ["replaygain"] = _effects.Gain, ["replaygain-fallback"] = "0",
                ["volume-gain"] = "0", ["audio-pitch-correction"] = "yes",
                ["volume"] = Format(controls.Volume), ["mute"] = controls.IsMuted ? "yes" : "no",
                ["speed"] = Format(controls.Speed), ["audio-channels"] = "auto"
            };
            var timeline = _effects.ReplayGain == 0 && request.Following.Count > 0
                ? await Task.Run(() => AudioTimeline.Create(request, token), token).ConfigureAwait(false)
                : null;
            // A short last segment can already be buffered by the time its
            // logical activation arrives. Do not rebuild af at that point.
            bool drain = NeedsDrain(mode, request, timeline);
            options["af"] = _effects.Filter(drain, packedFormat: timeline?.PackedFormat);
            var native = await Task.Run(() => _nativeFactory.Create(id, options, Properties), token).ConfigureAwait(false);
            session = new(native, _request, mode, retry?.AllowSampleRateConversion == true)
            {
                Timeline = timeline, Next = timeline?.Next, Drain = drain
            };
            lock (_stateGate) _session = session;
            native.EventReceived += (_, value) => OnNativeEvent(session, value);
            session.MetadataTask = ReadMetadataAsync(session);
            await native.CommandAsync(token, AudioTimeline.LoadCommand(request.FilePath, timeline, "replace")).ConfigureAwait(false);
            await session.Ready.Task.WaitAsync(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
            if (session.Failure is { } startupFailure) throw new OutputException(startupFailure);
            if (controls.Position > 0)
                await native.CommandAsync(token, "seek", Format(controls.Position), "absolute+exact").ConfigureAwait(false);
            await native.CommandAsync(token, "set", "pause", controls.Status == AudioPlaybackStatus.Paused ? "yes" : "no").ConfigureAwait(false);
            lock (session.Events)
            {
                if (session.Failure is { } failure) throw new OutputException(failure);
                session.Started = true;
                PublishState(Snapshot() with { Position = controls.Position,
                    Duration = timeline?.Duration ?? Number(native, "duration", 0), IsSeekable = native.Read("seekable") == "yes",
                    Status = controls.Status == AudioPlaybackStatus.Paused ? AudioPlaybackStatus.Paused : AudioPlaybackStatus.Playing });
                if (session.PendingEof) CompleteEof(session);
            }
        }
        catch (Exception ex)
        {
            await ReleaseSessionAsync().ConfigureAwait(false);
            // A missing source fails playback before an output device is even requested.
            AudioOutputFailure? failure = ex switch
            {
                FileNotFoundException missing when missing.FileName == request.FilePath => null,
                OutputException output => output.Failure,
                TimeoutException when session is { Loaded: true } => new(AudioOutputFailureCode.FormatUnavailable, ex.Message),
                TimeoutException => new(AudioOutputFailureCode.TimedOut, ex.Message),
                _ when device is null => new(AudioOutputFailureCode.DeviceUnavailable, ex.Message),
                _ => new(AudioOutputFailureCode.OpenFailed, ex.Message)
            };
            PublishOutput(new(id, OutputPreferences, device, mode,
                failure is null ? AudioOutputStatus.Idle : AudioOutputStatus.Failed, Failure: failure));
            PublishState(controls with { SessionId = id, Backend = AudioPlaybackBackend.Mpv,
                Status = AudioPlaybackStatus.Failed, ErrorMessage = failure?.Detail ?? ex.Message });
            throw;
        }
        finally { lock (_stateGate) { if (ReferenceEquals(_loading, loading)) _loading = null; } }
    }
    private async Task ReadMetadataAsync(Session session)
    {
        try
        {
            var request = session.Request;
            var metadata = await _metadata.GetMetadataAsync(request.FilePath, session.Lifetime.Token).ConfigureAwait(false);
            if (!IsCurrent(session) || request != session.Request) return;
            PublishMedia(new(metadata.FilePath, request.Title ?? metadata.Title,
                metadata.Artist, metadata.Album, metadata.AlbumArt, metadata.Lyrics), request.SessionId);
            PublishOutput(Output with { SessionId = request.SessionId, SourceBitsPerSample = metadata.BitsPerSample });
        }
        catch (OperationCanceledException) when (session.Lifetime.IsCancellationRequested) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }
    private void OnNativeEvent(Session session, MpvPlaybackEvent value)
    {
        lock (session.Events) OnCurrentNativeEvent(session, value);
    }
    private void OnCurrentNativeEvent(Session session, MpvPlaybackEvent value)
    {
        if (!IsCurrent(session)) return;
        if (session.Ended != 0)
        {
            // The native playlist may already be playing the preloaded track
            // while the coordinator commits EOF and validates the next entry.
            if (session.Next is not null)
            {
                if (value.Id == MpvEventId.FileLoaded) session.NextLoaded = true;
                if (value.Id == MpvEventId.EndFile && value.EndReason == MpvEndFileReason.Eof &&
                    session.Timeline?.Next is not null && !session.TimelineEnded)
                    session.TimelineEnded = true;
                else if (value.Id is MpvEventId.EndFile or MpvEventId.Shutdown) session.NextEnded = true;
            }
            return;
        }
        if (value.Id == MpvEventId.Shutdown)
        {
            var failure = new AudioOutputFailure(AudioOutputFailureCode.OpenFailed, "The native audio event loop stopped.");
            session.Failure = failure; session.Ready.TrySetException(new OutputException(failure));
            if (session.Started) TrackBackground(() => FailSessionAsync(session, failure));
            return;
        }
        if (value.Id == MpvEventId.QueueOverflow)
        {
            if (session.Native.Read("eof-reached") == "yes")
            { OnCurrentNativeEvent(session, value with { Id = MpvEventId.EndFile, EndReason = MpvEndFileReason.Eof }); return; }
            if (session.Native.Read("path") == (session.Timeline?.Source ?? session.Request.FilePath)) session.Loaded = true;
            value = value with { Id = MpvEventId.AudioReconfig };
        }
        if (value.Id == MpvEventId.FileLoaded) session.Loaded = true;
        if (value.Id == MpvEventId.EndFile)
        {
            if (value.EndReason == MpvEndFileReason.Error)
            {
                var failure = new AudioOutputFailure(AudioOutputFailureCode.OpenFailed, $"libmpv: {value.Error}");
                session.Failure = failure;
                session.Ready.TrySetException(new OutputException(failure));
                if (session.Started) TrackBackground(() => FailSessionAsync(session, failure));
            }
            else if (value.EndReason == MpvEndFileReason.Eof)
            {
                if (session.Timeline?.Next is not null) session.TimelineEnded = true;
                session.PendingEof = true;
                if (session.Started) CompleteEof(session);
                else if (!session.Ready.Task.IsCompleted)
                    session.Ready.TrySetException(new InvalidOperationException("Audio ended before its output became ready."));
            }
            return;
        }
        if (value.Id is not (MpvEventId.PropertyChange or MpvEventId.AudioReconfig or MpvEventId.FileLoaded)) return;
        if (value.Id is MpvEventId.FileLoaded or MpvEventId.AudioReconfig ||
            value.Property is "current-ao" || value.Property?.StartsWith("audio-", StringComparison.Ordinal) == true)
        {
            session.FormatVersion++;
            if (!session.CheckingFormat)
            {
                session.CheckingFormat = true;
                TrackBackground(() => ValidateFormatAsync(session));
            }
        }
        else if (session.Started && Output.Status == AudioOutputStatus.Ready)
            PublishOutput(Output with { HasSoftwareProcessing = HasProcessing(session.Native, Output.Source, Output.ApiOutput) });
        if (!session.Started) return;
        // mpv may temporarily expose no transport flags while WASAPI is
        // being reconfigured. Unknown does not mean unmuted or playing.
        var previous = Snapshot();
        var start = session.Timeline?.Start ?? 0;
        var position = Number(session.Native, "time-pos", start + previous.Position);
        var duration = session.Timeline?.Duration ?? Number(session.Native, "duration", previous.Duration);
        if (session.Loaded && session.Timeline is { Next: not null } timeline &&
            session.Next is not null && position >= timeline.End)
        {
            session.PendingEof = true;
            CompleteEof(session);
            return;
        }
        PublishState(previous with
        {
            SessionId = session.Request.SessionId,
            Position = Math.Clamp(position - start, 0, duration > 0 ? duration : double.MaxValue),
            Duration = duration,
            Volume = Number(session.Native, "volume", previous.Volume),
            Speed = Number(session.Native, "speed", previous.Speed),
            IsMuted = session.Native.Read("mute") switch { "yes" => true, "no" => false, _ => previous.IsMuted },
            IsSeekable = session.Native.Read("seekable") == "yes",
            Status = session.Native.Read("pause") switch
            {
                "yes" => AudioPlaybackStatus.Paused,
                "no" => AudioPlaybackStatus.Playing,
                _ => previous.Status
            }
        });
    }
    private void CompleteEof(Session session)
    {
        if (Interlocked.Exchange(ref session.Ended, 1) != 0) return;
        var state = Snapshot();
        PublishState(state with { SessionId = session.Request.SessionId, Status = AudioPlaybackStatus.Stopped,
            Position = session.Timeline?.Duration ?? state.Position });
        Raise(PlaybackEnded, new AudioPlaybackEndedEventArgs(session.Request));
    }
    private bool HasProcessing(IMpvPlaybackSession native, AudioOutputFormat? source, AudioOutputFormat? output) =>
        _effects.Enabled ||
        Number(native, "volume", 100) != 100 || Number(native, "speed", 1) != 1 || native.Read("mute") == "yes" ||
        source?.SampleRate != output?.SampleRate || source?.Channels != output?.Channels;

    // Property notifications describe individual fields. Validate after the format batch
    // settles so a new decoder rate is never compared to the preceding output rate.
    private async Task ValidateFormatAsync(Session session)
    {
        var token = session.Lifetime.Token;
        try
        {
            while (IsCurrent(session))
            {
                int version;
                lock (session.Events) version = session.FormatVersion;
                await Task.Delay(FormatSettleInterval, token).ConfigureAwait(false);
                lock (session.Events)
                {
                    if (!IsCurrent(session) || session.Ended != 0)
                    {
                        session.CheckingFormat = false;
                        return;
                    }
                    if (version != session.FormatVersion) continue;
                    // When the AO stays open, mpv can clear audio-params at
                    // EOF without sending new properties for the next decoder.
                    if (session.Loaded && session.FormatDeadline > 0 && session.Native is MpvPlaybackSession native)
                        native.RefreshProperties(FormatProperties);
                    var source = ReadFormat(session.Native, "audio-params");
                    var output = ReadFormat(session.Native, "audio-out-params");
                    AudioOutputFailure? failure = null;
                    if (!session.Loaded || source is null || output is null || session.Native.Read("current-ao") != "wasapi")
                    {
                        // During gapless handoff mpv publishes FileLoaded while
                        // the last buffers of the preceding track are draining.
                        // Wait for the new source format, but never mask loss of WASAPI.
                        if (source is null && output is not null && session.Native.Read("current-ao") == "wasapi" &&
                            Environment.TickCount64 < session.FormatDeadline) continue;
                        if (session.Started) failure = new(AudioOutputFailureCode.FormatUnavailable, "The audio output format is unavailable.");
                    }
                    else if (session.Mode == AudioOutputMode.Exclusive && !session.AllowConversion &&
                        (session.FixedRate ?? source.SampleRate) != output.SampleRate)
                        failure = new(AudioOutputFailureCode.SampleRateMismatch, $"Requested {session.FixedRate ?? source.SampleRate} Hz; output {output.SampleRate} Hz.");
                    else
                    {
                        session.FormatDeadline = 0;
                        PublishOutput(Output with { SessionId = session.Request.SessionId, Status = AudioOutputStatus.Ready,
                            Source = source, ApiOutput = output, HasSoftwareProcessing = HasProcessing(session.Native, source, output), Failure = null });
                        session.Ready.TrySetResult();
                    }
                    if (failure is not null)
                    {
                        session.Failure = failure;
                        session.Ready.TrySetException(new OutputException(failure));
                        if (session.Started) TrackBackground(() => FailSessionAsync(session, failure));
                    }
                    session.CheckingFormat = false;
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (session.Lifetime.IsCancellationRequested) { }
    }
    private AudioPlaybackState CaptureControls()
    {
        var state = Snapshot();
        var restored = state.Status is AudioPlaybackStatus.Failed or AudioPlaybackStatus.Loading ? _retryControls ?? state : state;
        return restored with { Volume = state.Volume, IsMuted = state.IsMuted, Speed = state.Speed };
    }
    private async Task FailSessionAsync(Session session, AudioOutputFailure failure)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsCurrent(session)) return;
            var state = Snapshot();
            _retryControls = CaptureControls();
            await ReleaseSessionAsync().ConfigureAwait(false);
            PublishOutput(Output with { Status = AudioOutputStatus.Failed, Failure = failure });
            PublishState(state with { Status = AudioPlaybackStatus.Failed, ErrorMessage = failure.Detail });
        }
        finally { _gate.Release(); }
    }
    public Task<AudioPlaybackState> GetPlaybackStateAsync(CancellationToken cancellationToken = default)
    { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(Snapshot()); }
    public Task SetPausedAsync(bool isPaused, CancellationToken cancellationToken = default) =>
        ControlAsync(["set", "pause", isPaused ? "yes" : "no"], state => state with { Status = isPaused ? AudioPlaybackStatus.Paused : AudioPlaybackStatus.Playing }, cancellationToken);
    public Task SeekAbsoluteAsync(double seconds, CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        return ControlAsync(["seek", "", "absolute+exact"], state =>
            state with { Position = state.Duration > 0 ? Math.Min(seconds, state.Duration) : seconds }, cancellationToken);
    }
    public Task SetVolumeAsync(double volume, CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(volume) || volume < 0 || volume > 100) throw new ArgumentOutOfRangeException(nameof(volume));
        return ControlAsync(["set", "volume", Format(volume)], state => state with { Volume = volume }, cancellationToken);
    }
    public Task SetMutedAsync(bool isMuted, CancellationToken cancellationToken = default) =>
        ControlAsync(["set", "mute", isMuted ? "yes" : "no"], state => state with { IsMuted = isMuted }, cancellationToken);
    public Task SetSpeedAsync(double speed, CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(speed) || speed < 0.25 || speed > 4) throw new ArgumentOutOfRangeException(nameof(speed));
        return ControlAsync(["set", "speed", Format(speed)], state => state with { Speed = speed }, cancellationToken);
    }
    private async Task ControlAsync(string[] command, Func<AudioPlaybackState, AudioPlaybackState> update, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var preference = command.Length > 1 && command[1] is "volume" or "mute" or "speed";
            if (_session is { Ended: 0 } session) {
                if (command[0] == "seek")
                    command[1] = Format((session.Timeline?.Start ?? 0) + update(Snapshot()).Position);
                await session.Native.CommandAsync(token, command).ConfigureAwait(false);
                PublishState(update(Snapshot()));
            } else if (preference) PublishState(update(Snapshot()));
            else throw new InvalidOperationException("There is no live audio session. Replay the current item to resume playback.");
        }
        finally { _gate.Release(); }
    }
    public Task StopAsync(CancellationToken cancellationToken = default) => EndAsync(false, cancellationToken);
    public Task CloseAsync(CancellationToken cancellationToken = default) => EndAsync(true, cancellationToken);
    private async Task EndAsync(bool clear, CancellationToken token)
    {
        Interlocked.Increment(ref _requestGeneration);
        CancelLoading();
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await ReleaseSessionAsync().ConfigureAwait(false);
            if (clear) { _request = null; _retryControls = null; _activeRetry = null; }
            // Closing releases the file and device. Keep transport controls for
            // the next audio load, including after an intervening video.
            var last = Snapshot();
            PublishState(clear
                ? AudioPlaybackState.Empty with { Volume = last.Volume, IsMuted = last.IsMuted, Speed = last.Speed }
                : last with { Status = AudioPlaybackStatus.Stopped });
            PublishOutput(Output with { Status = AudioOutputStatus.Idle, Failure = null });
        }
        finally { _gate.Release(); }
    }
    public async Task SetOutputPreferencesAsync(AudioOutputPreferences preferences, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (string.IsNullOrWhiteSpace(preferences.DeviceId) || !Enum.IsDefined(preferences.Mode)) throw new ArgumentException("Invalid output preferences.");
        CancelLoading();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            lock (_stateGate) _preferences = preferences;
            if (_request is { } request && Output.Status != AudioOutputStatus.Idle &&
                Snapshot().Status is not (AudioPlaybackStatus.None or AudioPlaybackStatus.Stopped))
                await LoadCoreAsync(request with { SessionId = Guid.NewGuid() }, CaptureControls(), null, cancellationToken).ConfigureAwait(false);
            else PublishOutput(new(Guid.Empty, preferences, null, preferences.Mode, AudioOutputStatus.Idle));
        }
        finally { _gate.Release(); }
    }
    public async Task RetryOutputAsync(AudioOutputRetry? retry = null, CancellationToken cancellationToken = default)
    {
        CancelLoading();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_request is { } request)
                await LoadCoreAsync(request with { SessionId = Guid.NewGuid() }, CaptureControls(), retry ?? _activeRetry, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
    private void DevicesChanged(object? sender, EventArgs e)
    {
        Interlocked.Exchange(ref _deviceRefreshRequested, 1);
        if (Interlocked.CompareExchange(ref _deviceRefreshRunning, 1, 0) == 0)
            TrackBackground(RefreshDevicesAsync);
    }
    private async Task RefreshDevicesAsync()
    {
        try
        {
            do
            {
                Interlocked.Exchange(ref _deviceRefreshRequested, 0);
                foreach (EventHandler handler in OutputDevicesChanged?.GetInvocationList() ?? [])
                    try { handler(this, EventArgs.Empty); } catch (Exception ex) { System.Diagnostics.Trace.TraceError("Device notification: {0}", ex); }
                await HandleDevicesChangedAsync().ConfigureAwait(false);
            } while (Volatile.Read(ref _deviceRefreshRequested) != 0 && !_disposed);
        }
        finally
        {
            Interlocked.Exchange(ref _deviceRefreshRunning, 0);
            if (Volatile.Read(ref _deviceRefreshRequested) != 0 && !_disposed) DevicesChanged(this, EventArgs.Empty);
        }
    }
    private async Task HandleDevicesChangedAsync()
    {
        try
        {
            var preferences = OutputPreferences;
            var generation = Volatile.Read(ref _requestGeneration);
            AudioOutputDevice? resolved = null;
            try { resolved = await Task.Run(() => _devices.Resolve(preferences.DeviceId)).ConfigureAwait(false); }
            catch (InvalidOperationException) { }
            if (preferences == OutputPreferences && generation == Volatile.Read(ref _requestGeneration) &&
                Output.Device is { } current && (resolved is null || resolved.Id != current.Id)) CancelLoading();
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (generation != Volatile.Read(ref _requestGeneration) || preferences != OutputPreferences) return;
                if (_disposed || _outputRecoverySuspended || _request is null || Output.Status == AudioOutputStatus.Idle ||
                    Snapshot().Status is AudioPlaybackStatus.None or AudioPlaybackStatus.Stopped) return;
                AudioOutputDevice device;
                try { device = await Task.Run(() => _devices.Resolve(OutputPreferences.DeviceId)).ConfigureAwait(false); }
                catch (Exception ex)
                {
                    var state = Snapshot();
                    _retryControls = CaptureControls();
                    await ReleaseSessionAsync().ConfigureAwait(false);
                    PublishOutput(Output with { Status = AudioOutputStatus.Failed, Failure = new(AudioOutputFailureCode.DeviceUnavailable, ex.Message) });
                    PublishState(state with { Status = AudioPlaybackStatus.Failed, ErrorMessage = ex.Message });
                    return;
                }
                if (_session is null && device.Id == Output.Device?.Id && Output.Failure?.Code != AudioOutputFailureCode.DeviceUnavailable) return;
                if (device.Id != Output.Device?.Id || _session is null)
                    await LoadCoreAsync(_request with { SessionId = Guid.NewGuid() }, CaptureControls(), _activeRetry, CancellationToken.None).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }
    private async Task ReleaseSessionAsync()
    {
        Session? session;
        lock (_stateGate) { session = _session; _session = null; }
        if (session is null) return;
        session.Lifetime.Cancel();
        await session.Native.DisposeAsync().ConfigureAwait(false);
        await session.MetadataTask.ConfigureAwait(false);
        session.Lifetime.Dispose();
    }
    public async ValueTask DisposeAsync()
    {
        Interlocked.Increment(ref _requestGeneration);
        CancelLoading();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;
            _devices.Changed -= DevicesChanged;
            await ReleaseSessionAsync().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
        Task[] pending; lock (_backgroundGate) pending = _background.ToArray();
        await Task.WhenAll(pending).ConfigureAwait(false);
    }
    private bool IsCurrent(Session session) { lock (_stateGate) return ReferenceEquals(_session, session) && !session.Lifetime.IsCancellationRequested; }
    private AudioPlaybackState Snapshot() { lock (_stateGate) return _state; }
    private void PublishState(AudioPlaybackState state) {
        lock (_stateGate) { if (state.SessionId != Guid.Empty && state.SessionId != _request?.SessionId) return; _state = state; }
        Raise(StateChanged, new(state));
    }
    private void PublishOutput(AudioOutputSnapshot output) {
        lock (_stateGate) { if (output.SessionId != Guid.Empty && output.SessionId != _request?.SessionId || output == _output) return; _output = output; }
        Raise(OutputChanged, new(output));
    }
    private void PublishMedia(AudioMediaMetadata metadata, Guid sessionId) {
        lock (_stateGate) { if (sessionId != _request?.SessionId) return; }
        Raise(MediaChanged, new(metadata, sessionId));
    }
    private void Raise<T>(EventHandler<T>? handlers, T args) where T : EventArgs
    {
        if (handlers is null) return;
        foreach (EventHandler<T> handler in handlers.GetInvocationList())
            try { handler(this, args); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }
    private static AudioOutputFormat? ReadFormat(IMpvPlaybackSession session, string name)
    {
        var rate = (int)Number(session, name + "/samplerate", 0);
        var channels = (int)Number(session, name + "/channel-count", 0);
        var format = session.Read(name + "/format");
        return rate > 0 && channels > 0 && !string.IsNullOrEmpty(format) ? new(rate, channels, format) : null;
    }
    private static double Number(IMpvPlaybackSession session, string name, double fallback) =>
        double.TryParse(session.Read(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : fallback;
    private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    private sealed class OutputException(AudioOutputFailure failure) : InvalidOperationException(failure.Detail)
    { public AudioOutputFailure Failure { get; } = failure; }
    private sealed class Session(IMpvPlaybackSession native, AudioPlaybackRequest request, AudioOutputMode mode, bool allowConversion)
    {
        public IMpvPlaybackSession Native { get; } = native;
        public AudioPlaybackRequest Request { get; set; } = request;
        public AudioTimeline? Timeline;
        public AudioTimeline? NextTimeline;
        public PreparedAudio? Queued;
        public bool TimelineEnded;
        public bool Drain = true;
        public double? StopAt;
        public PreparedAudio? Next;
        public bool NextLoaded;
        public bool NextEnded;
        public AudioOutputMode Mode { get; } = mode;
        public bool AllowConversion { get; } = allowConversion;
        public int? FixedRate;
        public CancellationTokenSource Lifetime { get; } = new();
        public Task MetadataTask { get; set; } = Task.CompletedTask;
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public object Events { get; } = new();
        public int FormatVersion;
        public long FormatDeadline;
        public bool CheckingFormat;
        public bool PendingEof;
        public bool Loaded;
        public bool Started;
        public int Ended;
        public AudioOutputFailure? Failure;
    }
}
