using Koukei.Mpv;
using Koukei.Mpv.Interop;
using LibMpv.Managed.Interop;
using LibMpv.Managed.Rendering;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Koukei.Video;

// A private, paused, video-only mpv instance. Commands and event reads have one
// owner, including teardown. Never issue a preview seek on the playback handle.
internal sealed class MpvSeekPreviewThumbnailGenerator(int maximumDimension = 320, bool hdrSource = false,
    bool sourceGeometry = false, long? streamId = null, SdrMapping? mapping = null) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private MpvHandle _handle;
    private MpvD3D11Renderer? _toneMapper;
    private bool _toneMap = hdrSource;
    private string? _loadedFilePath;
    private (long Size, long ModifiedTicks)? _loadedFileStamp;
    private volatile bool _disposed;

    // Only callers explicitly requesting a file use the legacy JPEG export.
    public Task<string?> CreateAsync(string filePath, string outputPath, TimeSpan position,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        return ReadAsync(filePath, position.TotalSeconds, true,
            _ => WriteJpeg(Path.GetFullPath(outputPath), cancellationToken), cancellationToken);
    }

    internal Task<VideoPreviewFrame?> CaptureAsync(string filePath, double target, bool exact,
        CancellationToken token) => ReadAsync(filePath, target, exact, actual =>
            MpvRawFrame.Read(_handle, maximumDimension, (data, w, h, stride) =>
                new VideoPreviewFrame(target, actual, exact, w, h, MpvRawFrame.CopyRows(data, w, h, stride))), token);

    // Black bars are measured on the decoded frame before aspect correction,
    // rotation, output cropping and color management. No active VO is touched.
    internal static async Task<CapturedPicture?> ReadCropSourceAsync(string file, double position, CancellationToken token)
    {
        using var reader = new MpvSeekPreviewThumbnailGenerator(sourceGeometry: true);
        return await reader.ReadAsync(file, position, true, _ =>
            MpvRawFrame.Read(reader._handle, 16384, (data, w, h, stride) =>
                new CapturedPicture(w, h, MpvRawFrame.CopyRows(data, w, h, stride))), token).ConfigureAwait(false);
    }

    private async Task<T?> ReadAsync<T>(string filePath, double target, bool exact, Func<double, T?> read,
        CancellationToken token) where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (_disposed || token.IsCancellationRequested || !double.IsFinite(target)) return null;
        try { await _gate.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return null; }
        try
        {
            return await Task.Run(() =>
            {
                if (_disposed || token.IsCancellationRequested) return null;
                try
                {
                    var info = new FileInfo(filePath);
                    if (!info.Exists) { ResetCore(); return null; }
                    var stamp = (info.Length, info.LastWriteTimeUtc.Ticks);
                    target = Math.Max(0, target);
                    double? lateFrame = null;
                    for (var attempt = 0; attempt < (exact ? 2 : 1); attempt++)
                    {
                        if (token.IsCancellationRequested) break;
                        EnsureInitialized();
                        if (attempt != 0 && MpvNative.MpvSetPropertyString(_handle, "hr-seek-framedrop", "no") != MpvError.Success)
                        {
                            ResetCore();
                            return null;
                        }
                        var load = !string.Equals(info.FullName, _loadedFilePath, StringComparison.OrdinalIgnoreCase)
                            || _loadedFileStamp != stamp;
                        var time = FormatDouble(target);
                        var result = load
                            ? MpvCommandInvoker.Invoke(_handle, "loadfile", info.FullName, "replace", "-1",
                                $"start={time},pause=yes,hr-seek={(exact ? "yes" : "no")}")
                            : MpvCommandInvoker.Invoke(_handle, "seek", time, exact ? "absolute+exact" : "absolute+keyframes");
                        if (result == MpvError.Success && WaitForFrame(load, token, out var actual))
                        {
                            if (load && !sourceGeometry && !_toneMap && MpvRawFrame.NeedsToneMapping(_handle))
                            {
                                // Callers without playback metadata discover this on the first
                                // frame. Reopen once with color management, preserving seek retries.
                                ResetCore();
                                _toneMap = true;
                                attempt--;
                                continue;
                            }
                            // A variable-rate gap can exceed the nominal period. Accept a late
                            // frame only when a clean load without decoder skipping confirms it.
                            if (exact && !IsExactLanding(target, actual) &&
                                !(lateFrame.HasValue && Math.Abs(lateFrame.Value - actual) < .0005))
                            {
                                if (actual > target) lateFrame = actual;
                                ResetCore();
                                continue;
                            }
                            if (attempt != 0) MpvNative.MpvSetPropertyString(_handle, "hr-seek-framedrop", "yes");
                            _loadedFilePath = info.FullName;
                            _loadedFileStamp = stamp;
                            return token.IsCancellationRequested ? null : read(actual);
                        }
                        // A canceled seek may still deliver PlaybackRestart. Never
                        // reuse its event queue for the next target.
                        ResetCore();
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"mpv seek preview failed: {ex.Message}");
                    ResetCore();
                }
                return null;
            }).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task ReleaseResourcesAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_handle.Handle != 0) await Task.Run(ResetCore).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public void Dispose()
    {
        _disposed = true;
        _gate.Wait();
        try { ResetCore(); }
        finally { _gate.Release(); }
    }

    private bool WaitForFrame(bool load, CancellationToken token, out double actual)
    {
        actual = 0;
        var started = false;
        var ready = false;
        var deadline = Stopwatch.GetTimestamp() + 2 * Stopwatch.Frequency;
        while (!token.IsCancellationRequested && Stopwatch.GetTimestamp() < deadline)
        {
            var ptr = MpvNative.MpvWaitEvent(_handle, .01);
            if (ptr == 0) continue;
            switch (Marshal.PtrToStructure<MpvEvent>(ptr).EventId)
            {
                case MpvEventId.StartFile when load:
                    started = true;
                    break;
                case MpvEventId.FileLoaded when started && load:
                case MpvEventId.Seek when !load:
                    ready = true;
                    break;
                case MpvEventId.PlaybackRestart when ready:
                    if (!TryGetPropertyFlag("seeking", out var seeking) || seeking ||
                        !TryGetPropertyFlag("pause", out var paused) || !paused ||
                        !TryGetPropertyDouble("time-pos", out actual) || !double.IsFinite(actual)) return false;
                    return true;
                case MpvEventId.EndFile when !load || started:
                case MpvEventId.Shutdown:
                case MpvEventId.QueueOverflow:
                    return false;
            }
        }
        return false;
    }

    private bool IsExactLanding(double target, double actual)
    {
        // hr-seek returns the first eligible frame, or the final frame at EOF.
        // A VFR interval can be longer than the stream's nominal frame period.
        var period = TryGetPropertyDouble("container-fps", out var fps) && fps > 0 ? 1 / fps : 0;
        if (actual >= target - .005 && (period == 0 || actual <= target + period + .002)) return true;
        if (TryGetPropertyFlag("eof-reached", out var eof) && eof) return true;
        if (TryGetPropertyDouble("duration", out var duration) && duration > 0 &&
            target >= duration - period && actual >= duration - Math.Max(period * 2, .1)) return true;
        return false;
    }

    private string? WriteJpeg(string outputPath, CancellationToken cancellationToken)
    {
        var outputDirectory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        var temporaryPath = Path.Combine(
            outputDirectory ?? Path.GetTempPath(),
            $"{Path.GetFileNameWithoutExtension(outputPath)}.{Guid.NewGuid():N}.tmp.jpg");
        try
        {
            var commandError = MpvCommandInvoker.Invoke(
                _handle,
                "screenshot-to-file",
                temporaryPath,
                "video");
            if (commandError != MpvError.Success ||
                cancellationToken.IsCancellationRequested ||
                !File.Exists(temporaryPath) ||
                new FileInfo(temporaryPath).Length == 0)
            {
                return null;
            }

            File.Move(temporaryPath, outputPath, overwrite: true);
            temporaryPath = string.Empty;
            return outputPath;
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch
                {
                }
            }
        }
    }

    private void EnsureInitialized()
    {
        if (_handle.Handle != 0) return;
        MpvNativeLibraryResolver.EnsureRegistered();
        MpvNativeLibraryResolver.ValidateRuntime();
        _handle = MpvNative.MpvCreate();
        if (_handle.Handle == 0) throw new MpvException("Could not create the mpv preview context.");

        SetOption("config", "no");
        SetOption("load-scripts", "no");
        SetOption("media-controls", "no");
        SetOption("idle", "yes");
        SetOption("keep-open", "yes");
        SetOption("pause", "yes");
        SetOption("vo", _toneMap ? "libmpv" : "null");
        SetOption("ao", "null");
        SetOption("audio", "no");
        SetOption("sub", "no");
        if (streamId.HasValue) SetOption("vid", streamId.Value.ToString(CultureInfo.InvariantCulture));
        SetOption("input-default-bindings", "no");
        SetOption("input-vo-keyboard", "no");
        SetOption("osc", "no");
        SetOption("osd-level", "0");
        SetOption("terminal", "no");
        SetOption("msg-level", "all=no");
        SetOption("untimed", "yes");
        SetOption("hr-seek", "yes");
        SetOption("cache", "no");
        SetOption("demuxer-max-bytes", "16MiB");
        SetOption("demuxer-max-back-bytes", "4MiB");
        SetOption("autoload-files", "no");
        SetOption("audio-display", "no");
        SetOption("vd-lavc-threads", "3");
        if (sourceGeometry) SetOption("video-rotate", "no");
        else SetOption("vf", $"lavfi=[scale=w='min({maximumDimension},iw)':h='min({maximumDimension},ih)':force_original_aspect_ratio=decrease]");
        SetOption("screenshot-high-bit-depth", "no");
        if (_toneMap) (mapping ?? SdrMapping.Auto).ConfigureThumbnail(SetOption);
        SetOption("screenshot-format", "jpg");
        SetOption("screenshot-jpeg-quality", "82");
        var error = MpvNative.MpvInitialize(_handle);
        if (error != MpvError.Success) throw new MpvException("mpv seek preview initialization failed", error);
        if (_toneMap) _toneMapper = new MpvD3D11Renderer(_handle, 16, 16);
    }

    private bool TryGetPropertyDouble(string name, out double value)
    {
        var error = MpvNative.MpvGetProperty(_handle, name, MpvFormat.Double, out var node);
        if (error == MpvError.Success)
        {
            value = node.Double;
            return true;
        }

        value = 0;
        return false;
    }

    private bool TryGetPropertyFlag(string name, out bool value)
    {
        var error = MpvNative.MpvGetProperty(_handle, name, MpvFormat.Flag, out var node);
        if (error == MpvError.Success)
        {
            value = node.Flag != 0;
            return true;
        }

        value = false;
        return false;
    }

    private void SetOption(string name, string value)
    {
        var error = MpvNative.MpvSetOptionString(_handle, name, value);
        if (error != MpvError.Success)
        {
            throw new MpvException($"mpv seek preview option '{name}' failed", error);
        }
    }

    private void ResetCore()
    {
        _toneMapper?.Dispose();
        _toneMapper = null;
        if (_handle.Handle != IntPtr.Zero)
        {
            try
            {
                MpvNative.MpvTerminateDestroy(_handle);
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
        }

        _handle = default;
        _loadedFilePath = null;
        _loadedFileStamp = null;
    }

    private static string FormatDouble(double value)
    {
        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }
}
