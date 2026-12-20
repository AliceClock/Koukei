using Koukei.Mpv;
using LibMpv.Managed.Interop;
using System.Globalization;
using System.Text;

namespace Koukei.Video;

public sealed partial class MpvVideoPlaybackService
{
    public Task PlayPlaylistAsync(
        IReadOnlyList<string> filePaths,
        int startIndex,
        IntPtr windowHandle,
        CancellationToken cancellationToken = default)
    {
        ValidatePlaylistArguments(filePaths, startIndex);
        if (windowHandle == IntPtr.Zero)
        {
            throw new ArgumentException("A valid window handle is required for embedded playback.", nameof(windowHandle));
        }

        return ExecuteAsync(() =>
        {
            var normalizedPaths = ValidatePlaylistFiles(filePaths);
            EnsureInitialized(windowHandle);
            LoadPlaylistCore(normalizedPaths, startIndex);
        }, cancellationToken);
    }

    public Task PlaylistPreviousAsync(CancellationToken cancellationToken = default)
    {
        if (!CanMovePlaylist(previous: true))
        {
            return Task.CompletedTask;
        }

        return InvokeCommandAsync("mpv playlist previous failed", cancellationToken, "playlist-prev", "weak");
    }

    public Task PlaylistNextAsync(CancellationToken cancellationToken = default)
    {
        if (!CanMovePlaylist(previous: false))
        {
            return Task.CompletedTask;
        }

        return InvokeCommandAsync("mpv playlist next failed", cancellationToken, "playlist-next", "weak");
    }

    public async Task AppendToPlaylistAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("The media file does not exist.", filePath);
        }

        ulong commandId = 0;
        TaskCompletionSource<MpvError> completion = null!;
        var commandRegistered = false;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (!_isInitialized ||
                _handle.Handle == IntPtr.Zero ||
                _isShutdown ||
                _playbackMode == MpvPlaybackMode.None)
            {
                throw new InvalidOperationException(
                    "Cannot add a video because there is no active video playback session.");
            }

            // Append to the current handle exactly as it is. In D3D11 composition mode
            // _windowHandle is intentionally zero; passing it to EnsureInitialized would
            // misclassify the session as Standalone and destroy the playing video.
            commandId = unchecked((ulong)Interlocked.Increment(ref _nextAsyncCommandId));
            completion = new TaskCompletionSource<MpvError>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_pendingCommands.TryAdd(commandId, completion))
            {
                throw new InvalidOperationException("Could not register the mpv playlist command.");
            }
            commandRegistered = true;

            // Close/Dispose fail pending commands before waiting for _gate. Check
            // again after registration so a close request cannot slip between the
            // dictionary scan and this command becoming visible.
            if (Volatile.Read(ref _closeRequestCount) > 0)
            {
                throw new MpvException("The mpv player is closing.");
            }

            ThrowIfError(
                "mpv append playlist item failed",
                MpvCommandInvoker.InvokeAsynchronous(_handle, commandId, "loadfile", filePath, "append"));

            // Once libmpv accepts an asynchronous command it owns the outcome. Waiting
            // for its reply while retaining the service gate keeps later playlist
            // mutations ordered and prevents a caller-side timeout/cancellation from
            // reporting failure after libmpv has actually appended the item.
            var result = await completion.Task.ConfigureAwait(false);
            ThrowIfError("mpv append playlist item failed", result);
            RefreshPlaylistStateFromNative();
        }
        catch
        {
            if (commandRegistered)
            {
                _pendingCommands.TryRemove(commandId, out _);
            }
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task PlayPlaylistItemAsync(int index, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        return ExecuteAsync(() =>
        {
            if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown)
            {
                return;
            }

            ThrowIfError(
                "mpv select playlist item failed",
                MpvCommandInvoker.Invoke(
                    _handle,
                    "playlist-play-index",
                    index.ToString(CultureInfo.InvariantCulture)));
            RefreshPlaylistStateFromNative();
        }, cancellationToken);
    }

    public Task MovePlaylistItemAsync(
        int index,
        int targetIndex,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(targetIndex);

        return ExecuteAsync(() =>
        {
            if (!_isInitialized ||
                _handle.Handle == IntPtr.Zero ||
                _isShutdown ||
                index == targetIndex)
            {
                return;
            }

            // Swap adjacent entries until the source reaches its requested index.
            // This avoids playlist-move's asymmetric destination-index behavior
            // when a source entry is moved toward the end of the playlist.
            var direction = targetIndex > index ? 1 : -1;
            for (var currentIndex = index;
                 currentIndex != targetIndex;
                 currentIndex += direction)
            {
                var adjacentIndex = currentIndex + direction;
                var nativeSourceIndex = Math.Max(currentIndex, adjacentIndex);
                var nativeTargetIndex = Math.Min(currentIndex, adjacentIndex);
                ThrowIfError(
                    "mpv move playlist item failed",
                    MpvCommandInvoker.Invoke(
                        _handle,
                        "playlist-move",
                        nativeSourceIndex.ToString(CultureInfo.InvariantCulture),
                        nativeTargetIndex.ToString(CultureInfo.InvariantCulture)));
            }

            RefreshPlaylistStateFromNative();
        }, cancellationToken);
    }

    public Task RemovePlaylistItemAsync(int index, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        return ExecuteAsync(() =>
        {
            if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown)
            {
                return;
            }

            ThrowIfError(
                "mpv remove playlist item failed",
                MpvCommandInvoker.Invoke(
                    _handle,
                    "playlist-remove",
                    index.ToString(CultureInfo.InvariantCulture)));
            RefreshPlaylistStateFromNative();
        }, cancellationToken);
    }

    internal NetworkMedia? PendingNetwork { get; set; }
    private volatile NetworkMedia? _network;

    private void LoadPlaylistCore(IReadOnlyList<string> filePaths, int startIndex)
    {
        _network = PendingNetwork?.Key == filePaths[startIndex] ? PendingNetwork : null;
        PendingNetwork = null;
        // Do not subscribe to native logs containing addresses or HTTP credentials.
        ThrowIfError("mpv diagnostics", MpvNative.MpvRequestLogMessages(_handle, _network == null ? "warn" : "no"));
        var playlistPath = _network == null ? CreateTemporaryPlaylist(filePaths) : null;
        try
        {
            _currentFilePath = filePaths[startIndex];
            _hasRaisedPlaybackEndedForCurrentFile = false;
            ResetPlaybackStateForNewFile();
            BeginRequestedFileLoad();
            ThrowIfError(
                "mpv load playlist failed",
                _network is { } source ? MpvCommandInvoker.Invoke(_handle, source.LoadCommand()) :
                    MpvCommandInvoker.Invoke(_handle, "loadlist", playlistPath!, "replace"));
            // loadlist replace already starts entry zero. Replaying it can invalidate
            // the FileLoaded notification used to restore tracks and position.
            if (startIndex != 0)
            {
                ThrowIfError(
                    "mpv select initial playlist item failed",
                    MpvCommandInvoker.Invoke(
                        _handle,
                        "playlist-play-index",
                        startIndex.ToString(CultureInfo.InvariantCulture)));
            }
            ThrowIfError(
                "mpv resume requested playlist failed",
                MpvNative.MpvSetPropertyString(_handle, "pause", _startPaused || _displayPause != null ? "yes" : "no"));
            RefreshPlaylistStateFromNative();

            if (!TryGetPropertyInt64(_handle, "playlist-count", out var playlistCount) ||
                playlistCount != filePaths.Count)
            {
                throw new MpvException(
                    $"mpv loaded {playlistCount} of {filePaths.Count} playlist items.");
            }
        }
        finally
        {
            try
            {
                if (playlistPath != null) File.Delete(playlistPath);
            }
            catch
            {
            }
        }
    }

    private static void ValidatePlaylistArguments(IReadOnlyList<string> filePaths, int startIndex)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        if (filePaths.Count == 0)
        {
            throw new ArgumentException("The playlist must contain at least one file.", nameof(filePaths));
        }

        if (startIndex < 0 || startIndex >= filePaths.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(startIndex));
        }
    }

    private IReadOnlyList<string> ValidatePlaylistFiles(IReadOnlyList<string> filePaths)
    {
        if (filePaths.Count == 1 && PendingNetwork is { } source && source.Key == filePaths[0]) return filePaths;
        var normalizedPaths = new string[filePaths.Count];
        for (var index = 0; index < filePaths.Count; index++)
        {
            var filePath = filePaths[index];
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("Playlist file paths cannot be empty.", nameof(filePaths));
            }

            var normalizedPath = Path.GetFullPath(filePath);
            if (!File.Exists(normalizedPath))
            {
                throw new FileNotFoundException("A playlist media file does not exist.", normalizedPath);
            }

            normalizedPaths[index] = normalizedPath;
        }

        return normalizedPaths;
    }

    private static string CreateTemporaryPlaylist(IReadOnlyList<string> filePaths)
    {
        var playlistPath = Path.Combine(
            Path.GetTempPath(),
            $"Koukei-playback-{Guid.NewGuid():N}.m3u8");
        try
        {
            var lines = new string[filePaths.Count + 1];
            lines[0] = "#EXTM3U";
            for (var index = 0; index < filePaths.Count; index++)
            {
                lines[index + 1] = new Uri(filePaths[index], UriKind.Absolute).AbsoluteUri;
            }

            File.WriteAllLines(
                playlistPath,
                lines,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return playlistPath;
        }
        catch
        {
            try
            {
                if (playlistPath != null) File.Delete(playlistPath);
            }
            catch
            {
            }

            throw;
        }
    }

    private Task WaitForCurrentFileLoadedAsync(CancellationToken cancellationToken)
    {
        Task pendingLoad;
        lock (_fileLoadLock)
        {
            if (_isCurrentFileLoaded)
            {
                return Task.CompletedTask;
            }

            _fileLoadedCompletion ??= CreateFileLoadedCompletion();
            pendingLoad = _fileLoadedCompletion.Task;
        }

        return pendingLoad.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
    }

    private void BeginRequestedFileLoad()
    {
        ClearCaptionLayers();
        _subtitleFiles.Clear();
        if (_isInitialized && !_isShutdown)
        {
            Property("sub-ass-override", _display.Appearance.UniformAss ? "strip" : "no");
            Property("secondary-sub-ass-override", "no");
        }
        lock (_fileLoadLock)
        {
            ResetSeek();
            _fileLoadVersion++;
            _fileLoadedCompletion?.TrySetCanceled();
            _fileLoadedCompletion = CreateFileLoadedCompletion();
            _isCurrentFileLoaded = false;
        }
    }

    private void MarkNativeFileLoadStarted()
    {
        lock (_fileLoadLock)
        {
            if (!_isCurrentFileLoaded && _fileLoadedCompletion is not null)
            {
                return;
            }

            ResetSeek();
            _fileLoadVersion++;
            _fileLoadedCompletion = CreateFileLoadedCompletion();
            _isCurrentFileLoaded = false;
        }
    }

    private long MarkCurrentFileLoaded()
    {
        bool paused;
        lock (_playbackStateLock) paused = _playbackState.IsPaused;
        paused = UserPaused(_handle, paused);
        // FileLoaded may precede the initial property notifications. Publish
        // the seek prerequisites before releasing track and resume callers.
        var hasDuration = TryGetPropertyDouble(_handle, "duration", out var duration);
        var hasSeekable = TryGetPropertyFlag(_handle, "seekable", out var seekable);
        var network = _network?.Read(NetworkProperty, duration);
        if (network is { Live: true } or { HighRate: true }) network.AdjustBuffer(_handle, 0);
        // Only the in-memory DASH indexes require the HLS demuxer. A later
        // sub-add must detect the format of the subtitle independently.
        if (_network?.IsDash == true)
            MpvNative.MpvSetPropertyString(_handle, "file-local-options/demuxer-lavf-format", "");
        UpdatePlaybackState(state => state with
        {
            Status = paused ? VideoPlaybackStatus.Paused : VideoPlaybackStatus.Playing,
            IsPaused = paused,
            Duration = hasDuration ? duration : state.Duration,
            Network = network,
            IsSeekable = hasSeekable ? seekable : state.IsSeekable
        });
        lock (_fileLoadLock)
        {
            _isCurrentFileLoaded = true;
            _fileLoadedCompletion?.TrySetResult(true);
            return _fileLoadVersion;
        }
    }

    private void CancelPendingFileLoad()
    {
        lock (_fileLoadLock)
        {
            ResetSeek();
            _fileLoadVersion++;
            _isCurrentFileLoaded = false;
            _fileLoadedCompletion?.TrySetCanceled();
            _fileLoadedCompletion = null;
        }
    }

    private static TaskCompletionSource<bool> CreateFileLoadedCompletion() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private bool CanMovePlaylist(bool previous)
    {
        lock (_playbackStateLock)
        {
            if (_playbackState.PlaylistCount <= 1 || _playbackState.PlaylistPosition < 0)
            {
                return false;
            }

            return previous
                ? _playbackState.PlaylistPosition > 0
                : _playbackState.PlaylistPosition < _playbackState.PlaylistCount - 1;
        }
    }

    private void RefreshPlaylistStateFromNative()
    {
        if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown)
        {
            return;
        }

        var hasPlaylistCount = TryGetPropertyInt64(_handle, "playlist-count", out var playlistCount);
        var hasPlaylistPosition = TryGetPropertyInt64(_handle, "playlist-pos", out var playlistPosition);
        if (!hasPlaylistCount && !hasPlaylistPosition)
        {
            return;
        }

        UpdatePlaybackState(state => state with
        {
            PlaylistCount = hasPlaylistCount ? Math.Max(0, playlistCount) : state.PlaylistCount,
            PlaylistPosition = hasPlaylistPosition ? playlistPosition : state.PlaylistPosition
        });
    }
}
