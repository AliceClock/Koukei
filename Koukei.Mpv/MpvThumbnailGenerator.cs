using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Koukei.Mpv.Interop;
using LibMpv.Managed.Interop;

namespace Koukei.Mpv;

/// <summary>
/// A bounded, silent libmpv worker for posters and embedded cover art. It never uses
/// the active playback session, and releases the loaded file after each request.
/// </summary>
public sealed class MpvThumbnailGenerator : IDisposable
{
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan FrameStepTimeout = TimeSpan.FromSeconds(2);
    private const int MaximumOutputDimension = 2048;
    private const int MaximumEncodedBytes = 32 * 1024 * 1024;
    private const int MaximumRawBytes = MaximumOutputDimension * MaximumOutputDimension * 4;
    private const int MaximumBlankFrameScanCount = 240;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private MpvHandle _handle;
    private bool _loadActive;
    private int _disposed;

    public Task<string?> CreateAsync(
        string filePath,
        string outputPath,
        TimeSpan? position = null,
        int maximumDimension = 512,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ValidateDimension(maximumDimension);
        return RunAsync(token => CreateCore(Path.GetFullPath(filePath), Path.GetFullPath(outputPath),
            position, maximumDimension, onlyAttachedPicture: false, token), cancellationToken);
    }

    public Task<byte[]?> ReadAttachedPictureAsync(
        string filePath,
        int maximumDimension = MaximumOutputDimension,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ValidateDimension(maximumDimension);
        return RunAsync(token =>
        {
            var temporaryPath = Path.Combine(Path.GetTempPath(), "Koukei", "artwork", $"{Guid.NewGuid():N}.png");
            try
            {
                var output = CreateCore(Path.GetFullPath(filePath), temporaryPath, null,
                    maximumDimension, onlyAttachedPicture: true, token);
                if (output is null || token.IsCancellationRequested) return null;
                var length = new FileInfo(output).Length;
                if (length <= 0 || length > MaximumEncodedBytes) return null;
                var bytes = File.ReadAllBytes(output);
                return token.IsCancellationRequested ? null : bytes;
            }
            finally { TryDelete(temporaryPath); }
        }, cancellationToken);
    }

    private async Task<T?> RunAsync<T>(Func<CancellationToken, T?> operation, CancellationToken cancellationToken)
        where T : class
    {
        if (Volatile.Read(ref _disposed) != 0 || cancellationToken.IsCancellationRequested) return null;
        try { await _gate.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return null; }
        try
        {
            if (Volatile.Read(ref _disposed) != 0) return null;
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            lifetime.CancelAfter(OperationTimeout);
            return await Task.Run(() => operation(lifetime.Token), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"mpv thumbnail generation failed: {ex.Message}");
            ResetCore();
            return null;
        }
        finally
        {
            // Keep the inexpensive mpv context, but do not retain a file handle or decoder
            // between artwork requests (including cancellation and failed frame extraction).
            try { StopAndReleaseFile(); }
            finally { _gate.Release(); }
        }
    }

    private string? CreateCore(string filePath, string outputPath, TimeSpan? position,
        int maximumDimension, bool onlyAttachedPicture, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || !File.Exists(filePath)) return null;
        var filter = $"lavfi=[scale=w='min({maximumDimension},iw)':h='min({maximumDimension},ih)':force_original_aspect_ratio=decrease]";
        if (!LoadFile(filePath, "auto", position, filter, cancellationToken)) return null;

        var attachedTrack = FindAttachedPicture();
        if (onlyAttachedPicture && attachedTrack is null) return null;
        if (attachedTrack is { } cover && !cover.Selected)
        {
            // Reload with the explicit cover track so a queued frame from the default
            // video cannot be mistaken for the embedded picture after switching vid.
            if (!LoadFile(filePath, cover.Id.ToString(CultureInfo.InvariantCulture), null, filter, cancellationToken)) return null;
        }
        if (!TryGetInt64("current-tracks/video/id", out _) || !WaitForFrame(cancellationToken)) return null;

        if (attachedTrack is null && position is null)
        {
            for (var frame = 0; frame < MaximumBlankFrameScanCount - 1; frame++)
            {
                if (cancellationToken.IsCancellationRequested) return null;
                if (!IsCurrentFrameBlank()) break;
                if (!AdvanceFrame(cancellationToken)) break;
            }
        }

        if (cancellationToken.IsCancellationRequested) return null;
        var directory = Path.GetDirectoryName(outputPath)!;
        Directory.CreateDirectory(directory);
        var extension = Path.GetExtension(outputPath).ToLowerInvariant() is ".jpg" or ".jpeg" ? ".jpg" : ".png";
        var temporaryPath = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp{extension}");
        try
        {
            Check(MpvCommandInvoker.Invoke(_handle, "screenshot-to-file", temporaryPath, "video"), "encode thumbnail");
            if (cancellationToken.IsCancellationRequested || !File.Exists(temporaryPath)) return null;
            var length = new FileInfo(temporaryPath).Length;
            if (length <= 0 || length > MaximumEncodedBytes) return null;
            File.Move(temporaryPath, outputPath, overwrite: true);
            return outputPath;
        }
        finally { TryDelete(temporaryPath); }
    }

    private bool LoadFile(string filePath, string videoTrack, TimeSpan? position, string filter, CancellationToken token)
    {
        StopAndReleaseFile();
        if (token.IsCancellationRequested) return false;
        // A timed-out unload destroys the worker. Recreate it and reapply this request's
        // dimensions before making any native calls, including embedded-cover reloads.
        EnsureInitialized();
        Check(MpvNative.MpvSetPropertyString(_handle, "vf", filter), "configure thumbnail scale");
        DrainEvents();
        var seconds = Math.Max(0, position?.TotalSeconds ?? 0).ToString("0.######", CultureInfo.InvariantCulture);
        Check(MpvCommandInvoker.Invoke(_handle, "loadfile", filePath, "replace", "-1",
            $"vid={videoTrack},start={seconds},pause=yes"), "load thumbnail source");
        _loadActive = true;
        var started = false;
        while (!token.IsCancellationRequested)
        {
            var value = NextEvent(.025);
            if (value.EventId == MpvEventId.StartFile) started = true;
            if (value.EventId == MpvEventId.FileLoaded && started) return true;
            if (value.EventId == MpvEventId.Shutdown || value.EventId == MpvEventId.EndFile && started) return false;
        }
        return false;
    }

    private (long Id, bool Selected)? FindAttachedPicture()
    {
        if (!TryGetInt64("track-list/count", out var count)) return null;
        for (var index = 0; index < Math.Min(count, 1024); index++)
        {
            if (GetFlag($"track-list/{index}/albumart") && !GetFlag($"track-list/{index}/external") &&
                TryGetInt64($"track-list/{index}/id", out var id))
                return (id, GetFlag($"track-list/{index}/selected"));
        }
        return null;
    }

    private bool WaitForFrame(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var value = NextEvent(.025);
            if (value.EventId == MpvEventId.PlaybackRestart) return true;
            if (value.EventId is MpvEventId.EndFile or MpvEventId.Shutdown) return false;
        }
        return false;
    }

    private bool AdvanceFrame(CancellationToken token)
    {
        if (!TryGetDouble("time-pos", out var previous) || GetFlag("eof-reached")) return false;
        Check(MpvCommandInvoker.Invoke(_handle, "frame-step"), "advance thumbnail frame");
        var deadline = Stopwatch.GetTimestamp() + (long)(FrameStepTimeout.TotalSeconds * Stopwatch.Frequency);
        while (!token.IsCancellationRequested && Stopwatch.GetTimestamp() < deadline)
        {
            var value = NextEvent(.005);
            if (value.EventId is MpvEventId.EndFile or MpvEventId.Shutdown) return false;
            if (GetFlag("pause") && TryGetDouble("time-pos", out var current) && current > previous + .000001) return true;
            if (GetFlag("eof-reached")) return false;
        }
        return false;
    }

    private bool IsCurrentFrameBlank()
    {
        var pointers = new IntPtr[4];
        var argv = IntPtr.Zero;
        var result = default(MpvNode);
        try
        {
            pointers[0] = Marshal.StringToCoTaskMemUTF8("screenshot-raw");
            pointers[1] = Marshal.StringToCoTaskMemUTF8("video");
            pointers[2] = Marshal.StringToCoTaskMemUTF8("bgra");
            argv = Marshal.AllocCoTaskMem(pointers.Length * IntPtr.Size);
            Marshal.Copy(pointers, 0, argv, pointers.Length);
            Check(MpvNative.MpvCommandRet(_handle, argv, out result), "inspect thumbnail frame");
            var width = ReadMapValue(result, "w").Int64;
            var height = ReadMapValue(result, "h").Int64;
            var stride = ReadMapValue(result, "stride").Int64;
            var pixels = ReadMapValue(result, "data");
            if (pixels.Format != MpvFormat.ByteArray || pixels.ByteArray == IntPtr.Zero ||
                width <= 0 || height <= 0 || width > MaximumOutputDimension || height > MaximumOutputDimension ||
                stride < width * 4 || stride > MaximumRawBytes / height)
                throw new InvalidDataException("mpv returned an invalid thumbnail buffer.");
            var bytes = Marshal.PtrToStructure<MpvByteArray>(pixels.ByteArray);
            if (bytes.Data == IntPtr.Zero || bytes.Size < (nuint)(stride * height) || bytes.Size > MaximumRawBytes)
                throw new InvalidDataException("mpv returned a truncated thumbnail buffer.");

            var metrics = new BlankFrameMetrics();
            var horizontalStep = Math.Max(1, (int)width / 96);
            var verticalStep = Math.Max(1, (int)height / 54);
            for (var y = 0; y < height; y += verticalStep)
            {
                metrics.StartRow();
                for (var x = 0; x < width; x += horizontalStep)
                {
                    var offset = checked((int)(y * stride + x * 4));
                    var b = Marshal.ReadByte(bytes.Data, offset);
                    var g = Marshal.ReadByte(bytes.Data, offset + 1);
                    var r = Marshal.ReadByte(bytes.Data, offset + 2);
                    metrics.Add((r + g + b) / 3, Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)));
                }
            }
            return metrics.IsBlank();
        }
        finally
        {
            if (result.Format != MpvFormat.None) MpvNative.MpvFreeNodeContents(ref result);
            if (argv != IntPtr.Zero) Marshal.FreeCoTaskMem(argv);
            foreach (var pointer in pointers) if (pointer != IntPtr.Zero) Marshal.FreeCoTaskMem(pointer);
        }
    }

    private static MpvNode ReadMapValue(MpvNode map, string key)
    {
        if (map.Format != MpvFormat.NodeMap || map.List == IntPtr.Zero) return default;
        var list = Marshal.PtrToStructure<MpvNodeList>(map.List);
        if (list.Num < 0 || list.Num > 32 || list.Keys == IntPtr.Zero || list.Value == IntPtr.Zero) return default;
        for (var index = 0; index < list.Num; index++)
        {
            var pointer = Marshal.ReadIntPtr(list.Keys, index * IntPtr.Size);
            if (Marshal.PtrToStringUTF8(pointer) == key)
                return Marshal.PtrToStructure<MpvNode>(list.Value + index * Marshal.SizeOf<MpvNode>());
        }
        return default;
    }

    private void EnsureInitialized()
    {
        if (_handle.Handle != IntPtr.Zero) return;
        MpvNativeLibraryResolver.EnsureRegistered();
        MpvNativeLibraryResolver.ValidateRuntime();
        _handle = MpvNative.MpvCreate();
        if (_handle.Handle == IntPtr.Zero) throw new MpvException("mpv_create returned a null thumbnail handle.");
        foreach (var (key, value) in new (string, string)[]
        {
            ("config", "no"), ("load-scripts", "no"), ("media-controls", "no"),
            ("idle", "yes"), ("keep-open", "yes"), ("pause", "yes"), ("vo", "null"), ("ao", "null"),
            ("audio", "no"), ("sub", "no"), ("audio-display", "embedded-first"),
            ("cover-art-auto", "no"), ("sub-auto", "no"), ("audio-file-auto", "no"),
            ("input-default-bindings", "no"), ("input-vo-keyboard", "no"), ("osc", "no"),
            ("osd-level", "0"), ("terminal", "no"), ("msg-level", "all=no"), ("untimed", "yes"),
            ("hr-seek", "yes"), ("cache", "no"), ("demuxer-max-bytes", "16MiB"),
            ("demuxer-max-back-bytes", "4MiB"), ("screenshot-jpeg-quality", "82"),
            ("screenshot-png-compression", "3"), ("screenshot-high-bit-depth", "no")
        }) Check(MpvNative.MpvSetOptionString(_handle, key, value), $"set thumbnail option {key}");
        Check(MpvNative.MpvInitialize(_handle), "initialize thumbnail worker");
    }

    private bool TryGetInt64(string name, out long value)
    {
        var error = MpvNative.MpvGetProperty(_handle, name, MpvFormat.Int64, out var node);
        value = node.Int64;
        return error == MpvError.Success;
    }
    private bool TryGetDouble(string name, out double value)
    {
        var error = MpvNative.MpvGetProperty(_handle, name, MpvFormat.Double, out var node);
        value = node.Double;
        return error == MpvError.Success;
    }
    private bool GetFlag(string name) =>
        MpvNative.MpvGetProperty(_handle, name, MpvFormat.Flag, out var node) == MpvError.Success && node.Flag != 0;
    private MpvEvent NextEvent(double timeout)
    {
        var pointer = MpvNative.MpvWaitEvent(_handle, timeout);
        var value = pointer == IntPtr.Zero ? default : Marshal.PtrToStructure<MpvEvent>(pointer);
        if (value.EventId is MpvEventId.EndFile or MpvEventId.Shutdown) _loadActive = false;
        return value;
    }
    private void DrainEvents()
    {
        for (var count = 0; count < 1024 && NextEvent(0).EventId != MpvEventId.None; count++) { }
    }
    private static void Check(MpvError error, string operation)
    {
        if (error != MpvError.Success) throw new MpvException($"Could not {operation}.", error);
    }
    private static void ValidateDimension(int maximumDimension)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumDimension, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumDimension, MaximumOutputDimension);
    }
    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
    }
    private void ResetCore()
    {
        var handle = _handle;
        _handle = default;
        _loadActive = false;
        if (handle.Handle != IntPtr.Zero) MpvNative.MpvTerminateDestroy(handle);
    }

    private void StopAndReleaseFile()
    {
        if (_handle.Handle == IntPtr.Zero || !_loadActive) return;
        if (MpvCommandInvoker.Invoke(_handle, "stop") != MpvError.Success)
        {
            ResetCore();
            return;
        }

        // stop (and idle-active) only sets PT_STOP. END_FILE is published after the
        // decoder/demuxer teardown, so await it before allowing a caller to edit/delete
        // the source. Cancelled loads also take this cleanup path.
        var deadline = Stopwatch.GetTimestamp() + (long)(FrameStepTimeout.TotalSeconds * Stopwatch.Frequency);
        while (_loadActive && Stopwatch.GetTimestamp() < deadline) NextEvent(.01);
        if (_loadActive) ResetCore();
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _lifetime.Cancel();
        _gate.Wait();
        try { ResetCore(); }
        finally { _gate.Release(); _lifetime.Dispose(); }
    }

    // Keep the previous poster policy: skip low-information near-black and near-white
    // frames, but retain genuinely dark/bright scenes with contrast, edges or colour.
    private struct BlankFrameMetrics
    {
        private long _brightness, _squaredBrightness, _gradient, _colorSpread;
        private int _brightPixels, _darkPixels, _gradientSamples, _samples, _previous;
        private bool _hasPrevious;
        public void StartRow() => _hasPrevious = false;
        public void Add(int brightness, int colorSpread)
        {
            _brightness += brightness;
            _squaredBrightness += brightness * brightness;
            _colorSpread += colorSpread;
            if (brightness > 64) _brightPixels++;
            if (brightness < 191) _darkPixels++;
            if (_hasPrevious) { _gradient += Math.Abs(brightness - _previous); _gradientSamples++; }
            _previous = brightness; _hasPrevious = true; _samples++;
        }
        public readonly bool IsBlank()
        {
            if (_samples == 0) return false;
            var average = _brightness / (double)_samples;
            var deviation = Math.Sqrt(Math.Max(0, _squaredBrightness / (double)_samples - average * average));
            var gradient = _gradientSamples > 0 ? _gradient / (double)_gradientSamples : 0;
            var information = Math.Clamp(deviation / 55, 0, 1) * .45 +
                Math.Clamp(gradient / 32, 0, 1) * .40 + Math.Clamp(_colorSpread / (double)_samples / 72, 0, 1) * .15;
            if (information > .55) return false;
            return (average <= 64 && _brightPixels / (double)_samples <= .18) ||
                (average >= 191 && _darkPixels / (double)_samples <= .18);
        }
    }
}
