using LibMpv.Managed.Interop;
using System.Globalization;

namespace Koukei.Video;

public sealed partial class MpvVideoPlaybackService
{
    public Task SetPausedAsync(bool isPaused, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(() =>
        {
            if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown)
            {
                return;
            }

            ThrowIfError(
                "mpv set pause failed",
                MpvNative.MpvSetPropertyString(_handle, "pause", isPaused ? "yes" : "no"));
        }, cancellationToken);
    }

    public Task SeekRelativeAsync(double seconds, CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(seconds))
        {
            throw new ArgumentOutOfRangeException(nameof(seconds), "The seek offset must be finite.");
        }

        return SeekAsync(seconds, "relative+exact", cancellationToken);
    }

    public Task SeekAbsoluteAsync(double seconds, CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(seconds))
        {
            throw new ArgumentOutOfRangeException(nameof(seconds), "The seek position must be finite.");
        }

        return SeekAsync(Math.Max(0, seconds), "absolute+exact", cancellationToken);
    }

    public Task SetVolumeAsync(double volume, CancellationToken cancellationToken = default)
    {
        return SetDoublePropertyAsync("volume", Math.Clamp(volume, 0, 100), "mpv set volume failed", cancellationToken);
    }

    public Task SetMutedAsync(bool isMuted, CancellationToken cancellationToken = default)
    {
        return SetFlagPropertyAsync("mute", isMuted, cancellationToken);
    }

    public Task SetSpeedAsync(double speed, CancellationToken cancellationToken = default)
    {
        return SetDoublePropertyAsync("speed", Math.Clamp(speed, 0.25, 4), "mpv set speed failed", cancellationToken);
    }

    public Task SetFillOutputAsync(bool fill, CancellationToken cancellationToken = default)
    {
        return SetDoublePropertyAsync("panscan", fill ? 1 : 0, "mpv set panscan failed", cancellationToken);
    }

    public Task SetHardwareDecodingAsync(HardwareDecodingMode mode, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        return ExecuteAsync(() =>
        {
            if (_isInitialized && !_isShutdown)
                ThrowIfError("mpv hardware decoding failed", MpvNative.MpvSetPropertyString(_handle, "hwdec", mode == HardwareDecodingMode.Auto ? "auto" : "no"));
            UpdatePlaybackState(state => state with { HardwareDecoding = mode });
        }, cancellationToken);
    }

    public Task SetAudioDelayAsync(double seconds, CancellationToken cancellationToken = default) =>
        SetDelayAsync("audio-delay", seconds, cancellationToken);
    public Task SetSubtitleDelayAsync(double seconds, CancellationToken cancellationToken = default) =>
        SetDelayAsync("sub-delay", seconds, cancellationToken);
    private Task SetDelayAsync(string name, double seconds, CancellationToken token)
    {
        if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        return ExecuteAsync(() =>
        {
            if (_isInitialized && !_isShutdown)
                ThrowIfError($"mpv {name} failed", MpvNative.MpvSetPropertyString(_handle, name, FormatDouble(seconds)));
            UpdatePlaybackState(state => name == "audio-delay" ? state with { AudioDelay = seconds } : state with { SubtitleDelay = seconds });
        }, token);
    }

    public async Task<string> ScreenshotAsync(CancellationToken cancellationToken = default)
    {
        string? path = null;
        await ExecuteAsync(() =>
        {
            if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown)
            {
                throw new InvalidOperationException("There is no active video session.");
            }

            var screenshotPath = CreateScreenshotPath();
            ThrowIfError(
                "mpv screenshot failed",
                MpvCommandInvoker.Invoke(_handle, "screenshot-to-file", screenshotPath, "video"));
            path = screenshotPath;
        }, cancellationToken);
        return path!;
    }

    public Task ToggleStatisticsAsync(CancellationToken cancellationToken = default)
    {
        return InvokeCommandAsync(
            "mpv statistics overlay failed",
            cancellationToken,
            "script-binding",
            "stats/display-stats-toggle");
    }

    public Task SetFullscreenAsync(bool isFullscreen, CancellationToken cancellationToken = default)
    {
        return SetFlagPropertyAsync("fullscreen", isFullscreen, cancellationToken);
    }

    public Task SetAlwaysOnTopAsync(bool isAlwaysOnTop, CancellationToken cancellationToken = default)
    {
        return SetFlagPropertyAsync("ontop", isAlwaysOnTop, cancellationToken);
    }

    public Task SendKeyPressAsync(string keyName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);

        return SendInputKeyAsync("keypress", keyName, cancellationToken);
    }

    public Task SendKeyDownAsync(string keyName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);

        return SendInputKeyAsync("keydown", keyName, cancellationToken);
    }

    public Task SendKeyUpAsync(string keyName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);

        return SendInputKeyAsync("keyup", keyName, cancellationToken);
    }

    public Task SendMouseMoveAsync(int x, int y, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(() =>
        {
            if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown)
            {
                return;
            }

            ThrowIfError(
                "mpv mouse move failed",
                MpvCommandInvoker.Invoke(
                    _handle,
                    "mouse",
                    x.ToString(CultureInfo.InvariantCulture),
                    y.ToString(CultureInfo.InvariantCulture)));
        }, cancellationToken);
    }

    public Task SendMouseButtonAsync(
        int x,
        int y,
        string keyName,
        bool isPressed,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);

        return ExecuteAsync(() =>
        {
            if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown)
            {
                return;
            }

            ThrowIfError(
                "mpv mouse position failed",
                MpvCommandInvoker.Invoke(
                    _handle,
                    "mouse",
                    x.ToString(CultureInfo.InvariantCulture),
                    y.ToString(CultureInfo.InvariantCulture)));

            ThrowIfError(
                "mpv mouse button failed",
                MpvCommandInvoker.Invoke(_handle, isPressed ? "keydown" : "keyup", keyName));
        }, cancellationToken);
    }

    public Task SendMouseKeyPressAsync(int x, int y, string keyName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);

        return ExecuteAsync(() =>
        {
            if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown)
            {
                return;
            }

            ThrowIfError(
                "mpv mouse position failed",
                MpvCommandInvoker.Invoke(
                    _handle,
                    "mouse",
                    x.ToString(CultureInfo.InvariantCulture),
                    y.ToString(CultureInfo.InvariantCulture)));

            ThrowIfError("mpv mouse keypress failed", MpvCommandInvoker.Invoke(_handle, "keypress", keyName));
        }, cancellationToken);
    }

    private Task SendInputKeyAsync(string command, string keyName, CancellationToken cancellationToken)
    {
        return ExecuteAsync(() =>
        {
            if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown)
            {
                return;
            }

            ThrowIfError($"mpv {command} failed", MpvCommandInvoker.Invoke(_handle, command, keyName));
        }, cancellationToken);
    }

    private Task SeekAsync(double value, string mode, CancellationToken cancellationToken)
    {
        return ExecuteAsync(() =>
        {
            if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown || !IsPlaybackSeekable())
            {
                return;
            }

            var error = MpvCommandInvoker.Invoke(_handle, "seek", FormatDouble(value), mode);
            if (error == MpvError.Command)
            {
                // A playlist transition can make the file temporarily unseekable before
                // the observed seekable property reaches the UI. Treat that transient
                // user action as a no-op instead of surfacing a debugger-breaking error.
                return;
            }

            ThrowIfError("mpv seek failed", error);
        }, cancellationToken);
    }

    private bool IsPlaybackSeekable()
    {
        lock (_playbackStateLock)
        {
            return _playbackState.IsSeekable && _playbackState.Duration > 0;
        }
    }

    private Task InvokeCommandAsync(string errorMessage, CancellationToken cancellationToken, params string[] args)
    {
        return ExecuteAsync(() =>
        {
            if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown)
            {
                return;
            }

            ThrowIfError(errorMessage, MpvCommandInvoker.Invoke(_handle, args));
        }, cancellationToken);
    }

    private Task SetDoublePropertyAsync(
        string name,
        double value,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(() =>
        {
            if (_isInitialized && _handle.Handle != IntPtr.Zero && !_isShutdown)
            {
                var node = new MpvNode { Double = value, Format = MpvFormat.Double };
                ThrowIfError(errorMessage, MpvNative.MpvSetProperty(_handle, name, MpvFormat.Double, in node));
            }
            UpdatePlaybackState(state => name == "volume" ? state with { Volume = value } : name == "speed" ? state with { Speed = value } : state);
        }, cancellationToken);
    }

    private string CreateScreenshotPath()
    {
        var picturesDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrWhiteSpace(picturesDirectory))
        {
            picturesDirectory = AppContext.BaseDirectory;
        }

        var screenshotDirectory = Path.Combine(picturesDirectory, "Koukei Screenshots");
        Directory.CreateDirectory(screenshotDirectory);

        var mediaName = !string.IsNullOrWhiteSpace(_currentFilePath)
            ? Path.GetFileNameWithoutExtension(_currentFilePath)
            : "Koukei";
        var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        return Path.Combine(screenshotDirectory, $"{SanitizeFileName(mediaName)}-{timestamp}.png");
    }

    private static string SanitizeFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return "Koukei";
        }

        var invalidCharacters = Path.GetInvalidFileNameChars();
        var characters = fileName.Trim().ToCharArray();
        for (var i = 0; i < characters.Length; i++)
        {
            if (invalidCharacters.Contains(characters[i]))
            {
                characters[i] = '_';
            }
        }

        var sanitized = new string(characters).Trim();
        return string.IsNullOrWhiteSpace(sanitized) ? "Koukei" : sanitized;
    }

    private Task SetFlagPropertyAsync(string name, bool value, CancellationToken cancellationToken)
    {
        return ExecuteAsync(() =>
        {
            if (_isInitialized && _handle.Handle != IntPtr.Zero && !_isShutdown)
            {
                ThrowIfError($"mpv set {name} failed", MpvNative.MpvSetPropertyString(_handle, name, value ? "yes" : "no"));
            }
            if (name == "mute") UpdatePlaybackState(state => state with { IsMuted = value });
        }, cancellationToken);
    }

    private static string FormatDouble(double value)
    {
        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
