// Test-only access to the active renderer and mpv statistics. Compiled in the
// isolated Koukei.Video build by WinUIRegression.targets.
namespace Koukei.Video;

public sealed partial class MpvVideoPlaybackService
{
    internal Task<CapturedPicture> TestNativeSubtitleFrameAsync(bool clean) => ExecuteAsync(() =>
    {
        if (HasCaptionLayers) throw new InvalidOperationException("Test needs centered subtitles");
        try
        {
            if (clean)
            {
                Property("sub-visibility", "no");
                Property("secondary-sub-visibility", "no");
            }
            return CaptureSdr(() => Koukei.Mpv.MpvRawFrame.Read(_handle, 16384, (data, w, h, stride) =>
                new CapturedPicture(w, h, Koukei.Mpv.MpvRawFrame.CopyRows(data, w, h, stride)), window: true));
        }
        finally
        {
            if (clean)
            {
                Property("sub-visibility", "yes");
                Property("secondary-sub-visibility", "yes");
            }
        }
    }, CancellationToken.None);

    internal string? TestPrimaryEvent => _primaryLayer.Event;
    internal string? TestSecondaryEvent => _secondaryLayer.Event;
    public long TestPresentCount => _renderer?.PresentedFrameCount ?? -1;
    internal NvidiaVideoBoost TestBoost => _videoBoost ?? throw new InvalidOperationException("Missing video event loop");
    internal string TestBoostStatus => $"boost={TestBoost.Active} result={TestBoost.Result}";

    internal Task<string> TestOptionAsync(string name) => ExecuteAsync(() =>
    {
        // Options such as hdr-compute-peak can be flags or "auto" in an mpv node.
        var p = LibMpv.Managed.Interop.MpvNative.MpvGetPropertyStringPointer(_handle, name);
        if (p == 0) throw new InvalidOperationException($"Unavailable mpv option: {name}");
        try { return System.Runtime.InteropServices.Marshal.PtrToStringUTF8(p)!; }
        finally { LibMpv.Managed.Interop.MpvNative.MpvFree(p); }
    }, CancellationToken.None);

    public Task<string> ReadTestRenderAsync() => ExecuteAsync(() =>
    {
        string Read(string key) => TryGetPropertyString(_handle, key, out var value) ? value ?? "" : "";
        string Flag(string key) => TryGetPropertyFlag(_handle, key, out var value) ? value.ToString() : "unknown";
        string Rate(string key) => TryGetPropertyDouble(_handle, key, out var value) ? value.ToString("F2") : "unknown";
        return $"sync={Read("video-sync")} active={Flag("display-sync-active")} interpolation={Flag("interpolation")} " +
            $"display={Rate("display-fps")} target={Rate("display-fps-override")} scale={Read("scale")} icc={Read("icc-profile").Length > 0} " +
            $"cscale={Read("cscale")} src={Rate("video-params/w")}x{Rate("video-params/h")} fps={Rate("container-fps")}";
    }, CancellationToken.None);

    public Task StartFrameLogAsync(string path) => ExecuteAsync(() =>
        ThrowIfError("mpv frame log", LibMpv.Managed.Interop.MpvNative.MpvSetPropertyString(_handle, "log-file", path)),
        CancellationToken.None);

    public Task<string> ReadTestFrameCountersAsync(bool includePause = false) => ExecuteAsync(() =>
    {
        string Count(string name) => TryGetPropertyInt64(_handle, name, out var n) ? n.ToString() : "";
        string Time(string name) => TryGetPropertyDouble(_handle, name, out var t)
            ? t.ToString("F5", System.Globalization.CultureInfo.InvariantCulture) : "";
        var result = string.Join(",", Time("time-pos"), Time("avsync"), Count("decoder-frame-drop-count"),
            Count("frame-drop-count"), Count("vo-delayed-frame-count"), Count("mistimed-frame-count"));
        if (!includePause) return result;
        var paused = TryGetPropertyFlag(_handle, "pause", out var value) ? value.ToString() : "";
        return $"{result},{paused},{_displayPause != null}";
    }, CancellationToken.None);
}
