using Koukei.Mpv;
using Koukei.Mpv.Interop;
using LibMpv.Managed.Interop;
using LibMpv.Managed.Rendering;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Koukei.Video;

public sealed partial class MpvVideoPlaybackService : IVideoPlaybackService, IAsyncDisposable
{
    private enum MpvPlaybackMode
    {
        None,
        Standalone,
        Window,
        D3D11Composition
    }

    private static readonly string[] BundledScriptLoadOrder =
    {
        "thumbfast.lua",
        "open-file.lua",
        "pip_lite.lua",
        "pause_indicator_lite.lua"
    };

    private readonly SubtitleFiles _subtitleFiles;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<ulong, TaskCompletionSource<MpvError>> _pendingCommands = new();
    private readonly object _chapterLock = new();
    private readonly object _fileLoadLock = new();
    private readonly object _playbackStateLock = new();
    private readonly object _scriptLoadLock = new();
    private readonly object _outputLifetimeLock = new();
    private readonly MpvDiagnostics _diagnostics = new();
    private long _outputGeneration;
    private bool _outputClosing = true;
    public long OutputGeneration { get { lock (_outputLifetimeLock) return _outputGeneration; } }
    private readonly List<string> _bundledScriptPaths = new();
    private CancellationTokenSource? _eventLoopCancellation;
    private MpvHandle _eventLoopHandle;
    private Task? _eventLoopTask;
    private MpvHandle _handle;
    private MpvD3D11Renderer? _renderer;
    private Guid _sessionId;
    public Guid SessionId { get { lock (_playbackStateLock) return _sessionId; } }
    private IReadOnlyList<VideoChapterInfo> _chapters = Array.Empty<VideoChapterInfo>();
    private IntPtr _windowHandle;
    private bool _areBundledScriptsLoaded;
    private bool _isInitialVideoSizePending;
    private bool _hasRaisedPlaybackEndedForCurrentFile;
    private TaskCompletionSource<bool>? _fileLoadedCompletion;
    private bool _isCurrentFileLoaded;
    private long _fileLoadVersion;
    private int _compositionPixelHeight;
    private int _compositionPixelWidth;
    private int _closeRequestCount;
    private string? _currentFilePath;
    private long _displaySwapChain;
    private bool _isDisposed;
    private bool _isInitialized;
    private VideoPlaybackState _playbackState = VideoPlaybackState.Empty;
    private MpvPlaybackMode _playbackMode;
    private volatile bool _isShutdown;
    private long _nextAsyncCommandId;
    private bool _startPaused;

    public Task PrepareLoadAsync(bool startPaused, CancellationToken cancellationToken = default) =>
        ExecuteAsync(() =>
        {
            _displayPause = null;
            _pauseOwner = null;
            _startPaused = startPaused;
            if (_isInitialized && !_isShutdown)
            {
                Property("ab-loop-a", "no");
                ApplyTransform(new());
                Property("ab-loop-b", "no");
                if (_picture != new PictureControls()) ChangePicture(new());
                Property("panscan", _display.Aspect == 2 ? "1" : "0");
            }
            if (_isInitialized && !_isShutdown)
                ThrowIfError("mpv prepare pause failed", MpvNative.MpvSetPropertyString(_handle, "pause", startPaused ? "yes" : "no"));
        }, cancellationToken);

    public MpvVideoPlaybackService(HardwareDecodingMode hardwareDecoding = HardwareDecodingMode.Auto)
        : this(hardwareDecoding, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AliceClock", "Koukei"),
            Path.Combine(Path.GetTempPath(), "Koukei")) { }

    public MpvVideoPlaybackService(HardwareDecodingMode hardwareDecoding, string dataDirectory, string cacheDirectory)
    {
        _subtitleFiles = new(Path.Combine(dataDirectory, "SubtitleEncodings"), Path.Combine(cacheDirectory, "SubtitleWork"));
        _subtitleFiles.CleanStaleFiles();
        if (!Enum.IsDefined(hardwareDecoding)) throw new ArgumentOutOfRangeException(nameof(hardwareDecoding));
        _playbackState = VideoPlaybackState.Empty with { HardwareDecoding = hardwareDecoding };
    }

    public event EventHandler<VideoWindowStateChangedEventArgs>? WindowStateChanged;

    public event EventHandler<VideoSwapChainChangedEventArgs>? SwapChainChanged;

    public event EventHandler<VideoPlaybackStateChangedEventArgs>? PlaybackStateChanged;

    public event EventHandler<VideoSizeChangedEventArgs>? VideoSizeChanged;

    public event EventHandler<VideoChaptersChangedEventArgs>? ChaptersChanged;

    public event EventHandler<VideoPlaybackEndedEventArgs>? PlaybackEnded;

    public event EventHandler<VideoPlaybackClosedEventArgs>? PlaybackClosed;

    public Task PlayAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        return ExecuteAsync(() =>
        {
            if (!File.Exists(filePath))
            {
                throw new FileNotFoundException("The media file does not exist.", filePath);
            }

            EnsureInitialized(windowHandle: IntPtr.Zero);
            _currentFilePath = filePath;
            _hasRaisedPlaybackEndedForCurrentFile = false;
            ResetPlaybackStateForNewFile();
            BeginRequestedFileLoad();
            ThrowIfError("mpv loadfile failed", MpvCommandInvoker.Invoke(_handle, "loadfile", filePath, "replace"));
        }, cancellationToken);
    }

    public Task PlayAsync(string filePath, IntPtr windowHandle, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (windowHandle == IntPtr.Zero)
        {
            throw new ArgumentException("A valid window handle is required for embedded playback.", nameof(windowHandle));
        }

        return ExecuteAsync(() =>
        {
            if (!File.Exists(filePath))
            {
                throw new FileNotFoundException("The media file does not exist.", filePath);
            }

            EnsureInitialized(windowHandle);
            _currentFilePath = filePath;
            _hasRaisedPlaybackEndedForCurrentFile = false;
            ResetPlaybackStateForNewFile();
            BeginRequestedFileLoad();
            ThrowIfError("mpv loadfile failed", MpvCommandInvoker.Invoke(_handle, "loadfile", filePath, "replace"));
        }, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(() =>
        {
            if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown)
            {
                return;
            }

            CancelPendingFileLoad();
            ThrowIfError("mpv stop failed", MpvCommandInvoker.Invoke(_handle, "stop"));
        }, cancellationToken);
    }

    public Task<VideoPlaybackState> GetPlaybackStateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_playbackStateLock)
        {
            return Task.FromResult(_playbackState);
        }
    }

    public Task<IReadOnlyList<VideoChapterInfo>> GetChaptersAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_chapterLock)
        {
            return Task.FromResult<IReadOnlyList<VideoChapterInfo>>(_chapters.ToArray());
        }
    }

    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _closeRequestCount);
        CancelPendingCommands();

        var gateEntered = false;
        try
        {
            // Once shutdown begins, complete native cleanup even if the caller later
            // cancels. CancelPendingCommands above releases an append waiting on reply.
            await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            gateEntered = true;
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            var closedState = CapturePlaybackState();
            await Task.Run(() => DestroyCore(terminate: true), CancellationToken.None).ConfigureAwait(false);
            PublishClosed(closedState);
            lock (_playbackStateLock)
            {
                _sessionId = Guid.Empty;
                _playbackState = VideoPlaybackState.Empty with { Volume = closedState.Volume, IsMuted = closedState.IsMuted, Speed = closedState.Speed,
                    HardwareDecoding = closedState.HardwareDecoding, AudioDelay = closedState.AudioDelay, SubtitleDelay = closedState.SubtitleDelay };
            }
        }
        catch (DllNotFoundException ex)
        {
            throw CreateMissingMpvException(ex);
        }
        catch (EntryPointNotFoundException ex)
        {
            throw new MpvException("The loaded libmpv library is incompatible with Koukei.", ex);
        }
        finally
        {
            if (gateEntered)
            {
                _gate.Release();
            }

            Interlocked.Decrement(ref _closeRequestCount);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_isDisposed)
        {
            return;
        }

        Interlocked.Increment(ref _closeRequestCount);
        CancelPendingCommands();

        var gateEntered = false;
        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            gateEntered = true;
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            DestroyCore(terminate: true);
        }
        finally
        {
            if (gateEntered)
            {
                _gate.Release();
            }

            Interlocked.Decrement(ref _closeRequestCount);
        }
    }

    private async Task ExecuteAsync(Action action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (Volatile.Read(ref _closeRequestCount) > 0)
            {
                throw new InvalidOperationException("The mpv player is closing.");
            }
            await Task.Run(action, cancellationToken).ConfigureAwait(false);
        }
        catch (DllNotFoundException ex)
        {
            throw CreateMissingMpvException(ex);
        }
        catch (EntryPointNotFoundException ex)
        {
            throw new MpvException("The loaded libmpv library is incompatible with Koukei.", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<T> ExecuteAsync<T>(Func<T> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (Volatile.Read(ref _closeRequestCount) > 0)
            {
                throw new InvalidOperationException("The mpv player is closing.");
            }
            return await Task.Run(action, cancellationToken).ConfigureAwait(false);
        }
        catch (DllNotFoundException ex)
        {
            throw CreateMissingMpvException(ex);
        }
        catch (EntryPointNotFoundException ex)
        {
            throw new MpvException("The loaded libmpv library is incompatible with Koukei.", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void EnsureInitialized(IntPtr windowHandle)
    {
        var playbackMode = windowHandle == IntPtr.Zero
            ? MpvPlaybackMode.Standalone
            : MpvPlaybackMode.Window;

        var controls = CapturePlaybackState();
        DestroyCore(terminate: false);
        MpvNativeLibraryResolver.EnsureRegistered();
        MpvNativeLibraryResolver.ValidateRuntime();

        lock (_playbackStateLock) _sessionId = Guid.NewGuid();
        _handle = MpvNative.MpvCreate();
        if (_handle.Handle == IntPtr.Zero)
        {
            throw new MpvException("mpv_create returned a null handle.");
        }

        _windowHandle = windowHandle;
        _playbackMode = playbackMode;

        if (windowHandle != IntPtr.Zero)
        {
            SetOptionInt64("wid", windowHandle.ToInt64());
        }

        RestorePlaybackControls(controls);
        SetOption("idle", "yes");
        SetOption("keep-open", "yes");
        SetOption("input-default-bindings", "yes");
        // Koukei routes keyboard commands. Keep mpv's mouse and wheel bindings.
        SetOption("input-vo-keyboard", "no");
        ConfigureSidecarLoading();
        _ = TrySetOption("border", "no");
        _ = TrySetOption("title-bar", "no");
        ConfigureApplicationOwnedUi();
        ConfigureBundledScripts();
        SetOption("terminal", "no");
        SetOption("msg-level", "all=warn");
        ConfigureDemuxer();

        ThrowIfError("mpv initialize failed", MpvNative.MpvInitialize(_handle));

        _isShutdown = false;
        _isInitialized = true;
        lock (_outputLifetimeLock) _outputClosing = false;
        ThrowIfError("mpv diagnostic subscription failed", MpvNative.MpvRequestLogMessages(_handle, "warn"));
        ObserveWindowStateProperties();
        StartEventLoop();
        TryLoadBundledScripts(_handle);
    }

    private VideoPlaybackState CapturePlaybackState()
    {
        VideoPlaybackState state;
        lock (_playbackStateLock) state = _playbackState;
        if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown) return state;
        return state with {
            Position = TryGetPropertyDouble(_handle, "time-pos", out var position) ? position : state.Position,
            Duration = TryGetPropertyDouble(_handle, "duration", out var duration) ? duration : state.Duration,
            Volume = TryGetPropertyDouble(_handle, "volume", out var volume) ? Math.Clamp(volume, 0, 100) : state.Volume,
            IsMuted = TryGetPropertyFlag(_handle, "mute", out var mute) ? mute : state.IsMuted,
            Speed = TryGetPropertyDouble(_handle, "speed", out var speed) ? speed : state.Speed
        };
    }
    private void RestorePlaybackControls(VideoPlaybackState controls)
    {
        lock (_playbackStateLock)
            _playbackState = _playbackState with { Volume = controls.Volume, IsMuted = controls.IsMuted, Speed = controls.Speed,
                HardwareDecoding = controls.HardwareDecoding, AudioDelay = controls.AudioDelay, SubtitleDelay = controls.SubtitleDelay };
        SetOption("volume", FormatDouble(controls.Volume));
        SetOption("mute", controls.IsMuted ? "yes" : "no");
        SetOption("speed", FormatDouble(controls.Speed));
        SetOption("media-controls", "no");
        SetOption("pause", _startPaused ? "yes" : "no");
        SetOption("hwdec", controls.HardwareDecoding == HardwareDecodingMode.Auto ? "auto" : "no");
        SetOption("audio-delay", FormatDouble(controls.AudioDelay));
        SetOption("sub-delay", FormatDouble(controls.SubtitleDelay));
        foreach (var property in DisplayProperties(_display)) SetOption(property.Name, property.Value);
    }

    private void SetOption(string name, string value)
    {
        ThrowIfError($"mpv set option '{name}' failed", MpvNative.MpvSetOptionString(_handle, name, value));
    }

    private void ConfigureApplicationOwnedUi()
    {
        // PlayerWindow owns the visible playback chrome. Do not let mpv's OSC or
        // automatic seek/volume OSD compete with the WinUI overlay. The built-in
        // stats overlay remains available on demand through the information button.
        _ = TrySetOption("osc", "no");
        _ = TrySetOption("osd-level", "0");
        _ = TrySetOption("osd-on-seek", "no");
        _ = TrySetOption("load-stats-overlay", "yes");
    }

    private void ConfigureDemuxer()
    {
        // A track switch refreshes demux queues. Without seekable ranges an immediate
        // seek can discard the first video keyframe and land one GOP too late.
        SetOption("demuxer-seekable-cache", "yes");
        SetOption("demuxer-max-bytes", "64MiB");
        SetOption("demuxer-max-back-bytes", "16MiB");
    }

    private void ConfigureSidecarLoading()
    {
        // Koukei resolves and selects the exact sidecar after FileLoaded. Disable
        // mpv's parallel subtitle scan so the same file is not added twice.
        SetOption("autoload-files", "yes");
        SetOption("sub-auto", "no");
    }

    private void ConfigureBundledScripts()
    {
        _bundledScriptPaths.Clear();
        _areBundledScriptsLoaded = false;

        if (IsEnvironmentFlagEnabled("KOUKEI_MPV_DISABLE_BUNDLED_SCRIPTS") ||
            IsEnvironmentFlagEnabled("KOUKEI_MPV_DISABLE_MODERNZ"))
        {
            return;
        }

        var configurationDirectory = MpvNativeLibraryResolver.FindConfigurationDirectory();
        if (string.IsNullOrWhiteSpace(configurationDirectory))
        {
            return;
        }

        _ = TrySetOption("config-dir", configurationDirectory);
        _ = TrySetOption("config", "yes");
        _ = TrySetOption("load-scripts", "no");

        var inputConfigPath = Path.Combine(configurationDirectory, "script-opts", "input.conf");
        if (File.Exists(inputConfigPath))
        {
            _ = TrySetOption("input-conf", inputConfigPath);
        }

        var scriptsDirectory = Path.Combine(configurationDirectory, "scripts");
        foreach (var scriptFileName in BundledScriptLoadOrder)
        {
            var scriptPath = Path.Combine(scriptsDirectory, scriptFileName);
            if (File.Exists(scriptPath))
            {
                _bundledScriptPaths.Add(scriptPath);
            }
        }
    }

    private static bool IsEnvironmentFlagEnabled(string name)
    {
        return string.Equals(
            Environment.GetEnvironmentVariable(name),
            "1",
            StringComparison.OrdinalIgnoreCase);
    }

    private bool TrySetOption(string name, string value)
    {
        return MpvNative.MpvSetOptionString(_handle, name, value) == MpvError.Success;
    }

    private void TryLoadBundledScripts(MpvHandle handle)
    {
        lock (_scriptLoadLock)
        {
            if (_areBundledScriptsLoaded ||
                handle.Handle == IntPtr.Zero ||
                _handle.Handle != handle.Handle ||
                _bundledScriptPaths.Count == 0)
            {
                return;
            }

            foreach (var scriptPath in _bundledScriptPaths)
            {
                if (File.Exists(scriptPath))
                {
                    _ = MpvCommandInvoker.Invoke(handle, "load-script", scriptPath);
                }
            }

            _areBundledScriptsLoaded = true;
        }
    }

    private void SetOptionInt64(string name, long value)
    {
        var node = new MpvNode
        {
            Int64 = value,
            Format = MpvFormat.Int64
        };

        ThrowIfError($"mpv set option '{name}' failed", MpvNative.MpvSetOption(_handle, name, MpvFormat.Int64, in node));
    }

    private static bool TryGetPropertyInt64(MpvHandle handle, string name, out long value)
    {
        var error = MpvNative.MpvGetProperty(handle, name, MpvFormat.Int64, out var node);
        if (error == MpvError.Success)
        {
            value = node.Int64;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryGetPropertyDouble(MpvHandle handle, string name, out double value)
    {
        var error = MpvNative.MpvGetProperty(handle, name, MpvFormat.Double, out var node);
        if (error == MpvError.Success)
        {
            value = node.Double;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryGetPropertyFlag(MpvHandle handle, string name, out bool value)
    {
        var error = MpvNative.MpvGetProperty(handle, name, MpvFormat.Flag, out var node);
        if (error == MpvError.Success)
        {
            value = node.Flag != 0;
            return true;
        }

        value = false;
        return false;
    }

    private static bool TryGetPropertyString(MpvHandle handle, string name, out string? value)
    {
        var error = MpvNative.MpvGetProperty(handle, name, MpvFormat.Node, out var node);
        if (error != MpvError.Success)
        {
            value = null;
            return false;
        }

        try
        {
            value = node.Format == MpvFormat.String && node.String != IntPtr.Zero
                ? Marshal.PtrToStringUTF8(node.String)
                : null;
            return value is not null;
        }
        finally
        {
            MpvNative.MpvFreeNodeContents(ref node);
        }
    }

    private async Task ReleaseHandleAfterShutdownAsync(MpvHandle shutdownHandle)
    {
        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_isDisposed && _isShutdown && _handle.Handle == shutdownHandle.Handle)
                {
                    DestroyCore(terminate: false);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void DestroyCore(bool terminate)
    {
        if (_eventLoopTask is { } eventLoopTask && Task.CurrentId == eventLoopTask.Id)
        {
            throw new InvalidOperationException("The mpv handle cannot be destroyed from its event-loop task.");
        }

        lock (_outputLifetimeLock) { _outputClosing = true; _outputGeneration++; }
        CancelPendingCommands();
        CancelPendingFileLoad();
        StopEventLoop();
        _displayPause = null;
        ResetVideoColor();

        lock (_outputLifetimeLock)
        {
            // mpv_render_context_free must finish while its mpv handle is alive.
            _renderer?.Dispose();
            _renderer = null;
            if (_handle.Handle != IntPtr.Zero)
            {
                try
                {
                    if (terminate && !_isShutdown) MpvNative.MpvTerminateDestroy(_handle);
                    else MpvNative.MpvDestroy(_handle);
                }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
            }
            _handle = default;
        }
        _primaryLayer.Reset();
        _secondaryLayer.Reset();
        _subtitleFiles.Clear();
        _eventLoopHandle = default;
        _windowHandle = IntPtr.Zero;
        _network = null;
        _currentFilePath = null;
        _hasRaisedPlaybackEndedForCurrentFile = false;
        _bundledScriptPaths.Clear();
        _areBundledScriptsLoaded = false;
        _compositionPixelHeight = 0;
        _compositionPixelWidth = 0;
        _displaySwapChain = 0;
        _isInitialized = false;
        _playbackMode = MpvPlaybackMode.None;
        _isShutdown = false;
    }

    private void CancelPendingCommands(Exception? exception = null)
    {
        ResetSeek();
        foreach (var entry in _pendingCommands)
        {
            if (_pendingCommands.TryRemove(entry.Key, out var completion))
            {
                completion.TrySetException(exception ??
                    new MpvException("The mpv player closed before the pending command completed."));
            }
        }
    }

    private static void ThrowIfError(string message, MpvError error)
    {
        if (error != MpvError.Success)
        {
            throw new MpvException(message, error);
        }
    }

    private static MpvException CreateMissingMpvException(DllNotFoundException exception)
    {
        var message = "Koukei could not load the standard libmpv runtime package. "
            + "Restore LibMpv.Managed.Native.WinX64 or set KOUKEI_MPV_HOME to an explicit development runtime directory.";

        return new MpvException(message, exception);
    }
}
