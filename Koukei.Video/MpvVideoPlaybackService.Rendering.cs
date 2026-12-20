using Koukei.Mpv;
using Koukei.Mpv.Interop;
using LibMpv.Managed.Interop;
using LibMpv.Managed.Rendering;

namespace Koukei.Video;

public sealed partial class MpvVideoPlaybackService
{
    public Task PlayWithD3D11CompositionAsync(
        string filePath,
        int pixelWidth,
        int pixelHeight,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ValidateCompositionSize(pixelWidth, pixelHeight);

        return ExecuteAsync(() =>
        {
            if (!File.Exists(filePath))
            {
                throw new FileNotFoundException("The media file does not exist.", filePath);
            }

            EnsureD3D11CompositionInitialized(pixelWidth, pixelHeight);
            _currentFilePath = filePath;
            _hasRaisedPlaybackEndedForCurrentFile = false;
            ResetPlaybackStateForNewFile();
            BeginRequestedFileLoad();
            ThrowIfError("mpv loadfile failed", MpvCommandInvoker.Invoke(_handle, "loadfile", filePath, "replace"));
            TryNotifyDisplaySwapChainChanged(_handle);
        }, cancellationToken);
    }

    public async Task PlayPlaylistWithD3D11CompositionAsync(
        IReadOnlyList<string> filePaths,
        int startIndex,
        int pixelWidth,
        int pixelHeight,
        CancellationToken cancellationToken = default)
    {
        ValidatePlaylistArguments(filePaths, startIndex);
        ValidateCompositionSize(pixelWidth, pixelHeight);

        var startup = await ExecuteAsync(() =>
        {
            var normalizedPaths = ValidatePlaylistFiles(filePaths);
            EnsureD3D11CompositionInitialized(pixelWidth, pixelHeight);
            // On an HDR display the first decoded frame can replace the initial
            // SDR chain. Keep the audio clock from running ahead of that frame.
            if (!_startPaused && _monitor.HdrEnabled && !_colorOptions.ForDisplay(_monitor.MonitorKey).ForceSdr)
            {
                _displayPause = new DisplayPause(this, SessionId);
                Property("pause", "yes");
            }
            LoadPlaylistCore(normalizedPaths, startIndex);
            TryNotifyDisplaySwapChainChanged(_handle);
            return _displayPause;
        }, cancellationToken).ConfigureAwait(false);
        if (startup == null) return;
        await using (startup.ConfigureAwait(false))
        {
            await WaitForCurrentFileLoadedAsync(cancellationToken).ConfigureAwait(false);
            // The renderer also counts black redraws on the provisional SDR
            // surface. Wait for mpv's first decoded frame and a fresh present
            // on the negotiated target, under the same bounded startup hold.
            var until = Environment.TickCount64 + 350;
            while (startup.IsCurrent && !startup.PlaybackReady && Environment.TickCount64 < until)
                await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            var before = PresentedFrames;
            if (startup.PlaybackReady && await startup.RedrawAsync().ConfigureAwait(false))
            {
                while (startup.IsCurrent && PresentedFrames == before && Environment.TickCount64 < until)
                    await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            await startup.ResumeAsync().ConfigureAwait(false);
        }
    }

    public Task SetD3D11CompositionSizeAsync(
        int pixelWidth,
        int pixelHeight,
        CancellationToken cancellationToken = default)
    {
        ValidateCompositionSize(pixelWidth, pixelHeight);

        return ExecuteAsync(() =>
        {
            if (!_isInitialized ||
                _handle.Handle == IntPtr.Zero ||
                _isShutdown ||
                _playbackMode != MpvPlaybackMode.D3D11Composition)
            {
                return;
            }

            SetD3D11CompositionSize(pixelWidth, pixelHeight);
            TryNotifyDisplaySwapChainChanged(_handle);
        }, cancellationToken);
    }

    private void EnsureD3D11CompositionInitialized(int pixelWidth, int pixelHeight)
    {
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

        try
        {
            _windowHandle = IntPtr.Zero;
            _playbackMode = MpvPlaybackMode.D3D11Composition;
            _displaySwapChain = 0;

            SetOption("vo", "libmpv");
            SetOption("screenshot-format", "png");
            SetOption("screenshot-tag-colorspace", "no");
            SetOption("screenshot-high-bit-depth", "no");
            _transform = new();
            _appliedRendering = _renderOptions.Properties(_monitor, hdr: false);
            foreach (var (key, value) in _appliedRendering)
                if (key != "icc-profile" || value.Length != 0) SetOption(key, value);
            RestorePlaybackControls(controls);
            SetOption("idle", "yes");
            SetOption("keep-open", "yes");
            SetOption("input-default-bindings", "yes");
            SetOption("input-vo-keyboard", "no");
            ConfigureSidecarLoading();
            ConfigureApplicationOwnedUi();
            _ = TrySetOption("load-scripts", "no");
            SetOption("terminal", "no");
            SetOption("msg-level", "all=warn");
            ConfigureDemuxer();

            ThrowIfError("mpv initialize failed", MpvNative.MpvInitialize(_handle));

            // The render context must exist before loadfile can create vo_libmpv.
            // Its composition swapchain is owned by the managed rendering adapter.
            _renderer = new MpvD3D11Renderer(_handle, pixelWidth, pixelHeight);
            _renderer.ThrowIfFailed();
            _compositionPixelWidth = pixelWidth;
            _compositionPixelHeight = pixelHeight;
            _isShutdown = false;
            _isInitialized = true;
            lock (_outputLifetimeLock) _outputClosing = false;
            ThrowIfError("mpv diagnostic subscription failed", MpvNative.MpvRequestLogMessages(_handle, "warn"));
            ObserveWindowStateProperties();
            StartEventLoop();
        }
        catch
        {
            DestroyCore(terminate: false);
            throw;
        }
    }

    private void SetD3D11CompositionSize(int pixelWidth, int pixelHeight)
    {
        if (_compositionPixelWidth == pixelWidth && _compositionPixelHeight == pixelHeight)
        {
            return;
        }

        var renderer = _renderer ?? throw new InvalidOperationException("The mpv composition renderer is not initialized.");
        renderer.ThrowIfFailed();
        renderer.Resize(pixelWidth, pixelHeight);
        _compositionPixelWidth = pixelWidth;
        _compositionPixelHeight = pixelHeight;
    }

    private void TryNotifyDisplaySwapChainChanged(MpvHandle handle)
    {
        SwapChainReference reference;
        Guid sessionId;
        long generation;
        // A resize can race a format switch. Do not publish the new chain
        // until the matching status (used for host fallback) is available.
        lock (_colorGate)
        lock (_outputLifetimeLock)
        {
            if (_outputClosing || _playbackMode != MpvPlaybackMode.D3D11Composition ||
                handle.Handle == IntPtr.Zero || handle.Handle != _handle.Handle) return;
            var renderer = _renderer ?? throw new InvalidOperationException("The mpv composition renderer is not initialized.");
            renderer.ThrowIfFailed();
            var owned = renderer.AcquireSwapChainReference();
            if (owned == IntPtr.Zero) return;
            reference = new SwapChainReference(owned);
            if (_displaySwapChain == owned.ToInt64()) { reference.Dispose(); return; }
            _displaySwapChain = owned.ToInt64();
            generation = ++_outputGeneration;
            sessionId = SessionId;
        }
        using (reference) RaiseEventSafely(SwapChainChanged, new VideoSwapChainChangedEventArgs(reference, sessionId, generation));
    }

    private bool TryNotifyVideoSizeChanged(MpvHandle handle)
    {
        if (handle.Handle == IntPtr.Zero || handle.Handle != _handle.Handle)
        {
            return false;
        }

        if (!TryGetVideoDimensions(handle, "video-out-params/dw", "video-out-params/dh", out var width, out var height) &&
            !TryGetVideoDimensions(handle, "video-params/dw", "video-params/dh", out width, out height) &&
            !TryGetVideoDimensions(handle, "dwidth", "dheight", out width, out height) &&
            !TryGetVideoDimensions(handle, "video-params/w", "video-params/h", out width, out height) &&
            !TryGetVideoDimensions(handle, "width", "height", out width, out height))
        {
            return false;
        }

        RaiseEventSafely(VideoSizeChanged, new VideoSizeChangedEventArgs(_currentFilePath, width, height) { SessionId = _sessionId });
        return true;
    }

    private static bool TryGetVideoDimensions(
        MpvHandle handle,
        string widthProperty,
        string heightProperty,
        out int width,
        out int height)
    {
        if (TryGetPropertyInt64(handle, widthProperty, out var rawWidth) &&
            TryGetPropertyInt64(handle, heightProperty, out var rawHeight) &&
            rawWidth is > 0 and <= int.MaxValue &&
            rawHeight is > 0 and <= int.MaxValue)
        {
            width = (int)rawWidth;
            height = (int)rawHeight;
            return true;
        }

        width = 0;
        height = 0;
        return false;
    }

    private static void ValidateCompositionSize(int pixelWidth, int pixelHeight)
    {
        if (pixelWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pixelWidth), "The D3D11 composition width must be positive.");
        }

        if (pixelHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pixelHeight), "The D3D11 composition height must be positive.");
        }
    }
}
