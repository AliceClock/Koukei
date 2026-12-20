using System.Diagnostics;
using System.Globalization;
using Koukei.Mpv;
using LibMpv.Managed.Interop;

namespace Koukei.Video;

public sealed partial class MpvVideoPlaybackService : IVideoColorOutput
{
    // The mpv event loop cannot wait on _gate (a command may be waiting for its
    // reply on that loop). Serialize only changes to the output and its target.
    private readonly object _colorGate = new();
    private VideoDisplayCapabilities _monitor = new();
    private VideoColorOptions _colorOptions = new();
    private VideoSignal _signal = VideoSignal.From(null, null, null);
    private volatile VideoColorStatus _colorStatus = VideoColorStatus.Empty;
    private ColorTarget _target = ColorTarget.Default;
    private bool _hdrRejected;
    private bool _comparing;
    private IDisposable? _transitionHold;

    public event EventHandler? ColorStatusChanged;
    public VideoColorStatus ColorStatus => _colorStatus;

    // Preview changes the target of the paused surface only, never the saved profile.
    internal Task CompareAsync(Guid session, bool enabled) => ExecuteAsync(() =>
    {
        lock (_colorGate)
        {
            if (session != SessionId || _renderer == null || _comparing == enabled) return;
            if (enabled && (_signal.Transfer is not (VideoTransfer.Pq or VideoTransfer.Hlg) ||
                !TryGetPropertyFlag(_handle, "pause", out var paused) || !paused || _displayPause != null)) return;
            _comparing = enabled;
            try { UpdateColorOutput(); }
            catch { _comparing = !enabled; throw; }
        }
    }, CancellationToken.None);

    // Only queried while diagnostics are visible. Counters belong to this file, not the window.
    internal Task<(long? Decoder, long? Output)> ReadVideoDropsAsync(Guid session, CancellationToken token) =>
        ExecuteAsync<(long?, long?)>(() =>
        {
            if (session == Guid.Empty || session != SessionId || _renderer is null) return default;
            long? Count(string key) => TryGetPropertyInt64(_handle, key, out var n) && n >= 0 ? n : null;
            return (Count("decoder-frame-drop-count"), Count("frame-drop-count"));
        }, token);

    public Task SetDisplayAsync(VideoDisplayCapabilities display, CancellationToken token = default) =>
        ExecuteAsync(() =>
        {
            lock (_colorGate)
            {
                if (_monitor == display) return;
                var previous = (_monitor, _hdrRejected);
                _comparing = false;
                _monitor = display;
                _hdrRejected = false;
                try { UpdateColorOutput(); }
                catch { (_monitor, _hdrRejected) = previous; throw; }
            }
        }, token);

    public Task SetColorOptionsAsync(VideoColorOptions options, CancellationToken token = default) =>
        ExecuteAsync(() =>
        {
            lock (_colorGate)
            {
                var previous = _colorOptions;
                var rejected = _hdrRejected;
                _colorOptions = options.Normalize();
                if (previous == _colorOptions) return;
                if (previous.ForDisplay(_monitor.MonitorKey).ForceSdr != _colorOptions.ForDisplay(_monitor.MonitorKey).ForceSdr)
                {
                    _hdrRejected = false;
                    _comparing = false;
                }
                try { UpdateColorOutput(); }
                catch { _colorOptions = previous; _hdrRejected = rejected; throw; }
            }
        }, token);

    public Task<bool> RejectHdrSurfaceAsync(Guid sessionId, long generation) =>
        ExecuteAsync(() =>
        {
            lock (_colorGate)
            {
                if (sessionId != SessionId || generation != OutputGeneration || !_colorStatus.Hdr10) return false;
                _hdrRejected = true;
                UpdateColorOutput();
                return !_colorStatus.Hdr10;
            }
        }, CancellationToken.None);

    private void BeginColorTransition()
    {
        lock (_colorGate)
        {
            _comparing = false;
            // A playlist can reuse a PQ chain. Never show the next file through
            // that target until mpv has supplied the new signal description.
            if (_renderer is { IsHdr10: true } renderer)
                _transitionHold ??= renderer.SuspendPresentation();
            _signal = VideoSignal.From(null, null, null);
            _hdrRejected = false;
            PublishColor(VideoColorStatus.Empty);
        }
    }

    private void EndColorTransition()
    {
        lock (_colorGate)
        {
            _transitionHold?.Dispose();
            _transitionHold = null;
        }
    }

    private void ResetVideoColor()
    {
        _comparing = false;
        EndColorTransition();
        _target = ColorTarget.Default;
        _hdrRejected = false;
        _signal = VideoSignal.From(null, null, null);
        PublishColor(VideoColorStatus.Empty);
    }

    private void RefreshVideoSignal(MpvHandle handle, bool final = false)
    {
        if (_renderer is null) return;
        lock (_colorGate)
        {
            string? Read(string key) => TryGetPropertyString(handle, "video-params/" + key, out var value) ? value : null;
            var transfer = Read("gamma");
            if (transfer is null && !final) return;
            var signal = VideoSignal.From(transfer, Read("hw-pixelformat") ?? Read("pixelformat"), Read("primaries"));
            int? profile = TryGetPropertyInt64(handle, "current-tracks/video/dolby-vision-profile", out var dv)
                && dv is > 0 and <= 127 ? (int)dv : null;
            if (signal.Transfer is VideoTransfer.Pq or VideoTransfer.Hlg || profile != null)
            {
                double? Nits(string key) => TryGetPropertyDouble(handle, "video-params/" + key, out var n)
                    && n is > 0 and <= 10000 ? n : null;
                // Scene MaxRGB is HDR10+ metadata. Ordinary mastering data and
                // the renderer's own measured PQ peak are not format indicators.
                signal = signal with { Metadata = new(Nits("max-luma"), Nits("max-cll"), Nits("max-fall"))
                {
                    DolbyVisionProfile = profile,
                    Hdr10Plus = transfer is "pq" or "smpte2084" &&
                        (Nits("scene-max-r") ?? Nits("scene-max-g") ?? Nits("scene-max-b")) != null
                } };
            }
            if (_signal == signal && _transitionHold is null) return;
            _signal = signal;
            try { UpdateColorOutput(); }
            finally { EndColorTransition(); }
        }
    }

    private void PublishColor(VideoColorStatus status)
    {
        if (status == _colorStatus) return;
        _colorStatus = status;
        RaiseEventSafely(ColorStatusChanged, EventArgs.Empty);
    }

    private void RecoverRejectedColorSpace(MpvHandle handle)
    {
        lock (_colorGate)
        {
            if (_handle.Handle != handle.Handle || _renderer is not { RequiresSdrFallback: true }) return;
            // ResizeBuffers can complete while Windows is withdrawing PQ support.
            // Keep the session and switch both mpv and the surface before presenting.
            _hdrRejected = true;
            UpdateColorOutput();
        }
    }

    private void UpdateColorOutput()
    {
        if (_renderer is not { } renderer || _isShutdown) return;
        var options = _colorOptions.ForDisplay(_monitor.MonitorKey);
        if (_comparing)
            options = _monitor.HdrEnabled && !_hdrRejected
                ? options with { ForceSdr = !options.ForceSdr, Displays = null }
                : options with { ToneMapping = "auto", CurvePercent = 0, PeakDetection = "no", Displays = null };
        var status = _signal.Decide(_monitor, options) with { Comparing = _comparing };
        if (status.Hdr10 && _hdrRejected)
            status = status with { Hdr10 = false, PeakNits = 0, Fallback = HdrFallback.Unsupported };

        if (status.Hdr10) ApplyRendering(_renderOptions, hdr: true);
        var next = TargetFor(status);
        if (next != _target || renderer.RequiresSdrFallback)
        {
            // The render thread continues serving libmpv while intermediate
            // primaries, transfer function and chain combinations are withheld.
            using var hold = renderer.SuspendPresentation();
            try
            {
                WriteTarget(next);
                if (!renderer.TrySetHdr10(status.Hdr10))
                {
                    renderer.ThrowIfFailed();
                    if (!status.Hdr10) throw new MpvException("Could not restore the SDR swap chain.");
                    _hdrRejected = true;
                    status = status with { Hdr10 = false, PeakNits = 0, Fallback = HdrFallback.Unsupported };
                    next = TargetFor(status);
                    WriteTarget(next);
                    if (!renderer.TrySetHdr10(false)) throw new MpvException("Could not restore the SDR swap chain.");
                }
            }
            catch (MpvException error) when (status.Hdr10)
            {
                Trace.TraceWarning("HDR target unavailable: {0}", error.Message);
                status = status with { Hdr10 = false, PeakNits = 0, Fallback = HdrFallback.RenderFailed };
                next = TargetFor(status);
                WriteTarget(next);
                if (!renderer.TrySetHdr10(false)) throw;
            }
            catch
            {
                WriteTarget(_target);
                throw;
            }
            _target = next;
            QueueCaptionRefresh();
            renderer.RequestRedraw();
        }

        if (!status.Hdr10) ApplyRendering(_renderOptions, hdr: false);
        PublishColor(status);
        TryNotifyDisplaySwapChainChanged(_handle);
    }

    private readonly record struct ColorTarget(string Primaries, string Transfer, string Peak, SdrMapping Mapping,
        int SubtitleWhite = 0)
    {
        public static readonly ColorTarget Default = new("auto", "auto", "auto", SdrMapping.Auto with { PeakDetection = "auto" });
    }

    private ColorTarget TargetFor(VideoColorStatus status) =>
        // mpv's auto peak detection can run a full-frame compute pass even on
        // native PQ output. Honor the display preference in both output modes.
        status.Hdr10 ? new("bt.2020", "pq", status.PeakNits.ToString(CultureInfo.InvariantCulture),
            SdrMapping.Auto with { PeakDetection = status.Mapping.PeakDetection },
            status.SubtitleWhiteNits) :
        status.Source is VideoTransfer.Pq or VideoTransfer.Hlg ? new("bt.709", "gamma2.2", "auto", status.Mapping) :
        ColorTarget.Default;

    // vo_libmpv composites OSD and ordinary subtitles as sRGB at a 203-nit
    // reference white. Scale in linear light, leaving authored ASS styles alone.
    internal static string SubtitleColor(string color, int white)
    {
        if (white is <= 0 or >= 203 || color.Length != 7 || color[0] != '#' ||
            !int.TryParse(color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return color;
        int Scale(int channel)
        {
            double v = (channel & 255) / 255d;
            double linear = (v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4)) * white / 203;
            return (int)Math.Round(255 * (linear <= .0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1 / 2.4) - .055));
        }
        return $"#{Scale(rgb >> 16):X2}{Scale(rgb >> 8):X2}{Scale(rgb):X2}";
    }

    private void WriteTarget(ColorTarget target)
    {
        Property("target-prim", target.Primaries);
        Property("target-trc", target.Transfer);
        Property("target-peak", target.Peak);
        target.Mapping.Apply(Property);
        Property("sub-color", SubtitleColor(_display.Appearance.Color, target.SubtitleWhite));
    }

    // mpv's screenshot target is separate but inherits the current transfer and
    // gamut. Do not export PQ codes into an untagged 8-bit file or clipboard.
    private T CaptureSdr<T>(Func<T> capture)
    {
        lock (_colorGate)
        {
            if (_renderer is not { IsHdr10: true } renderer) return capture();
            using var hold = renderer.SuspendPresentation();
            try
            {
                WriteTarget(new("bt.709", "gamma2.2", "auto", _colorStatus.Mapping));
                return capture();
            }
            finally { WriteTarget(_target); }
        }
    }
}
