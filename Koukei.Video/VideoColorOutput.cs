using Koukei.Mpv;

namespace Koukei.Video;

public sealed record VideoDisplayCapabilities(bool HdrEnabled = false, double PeakNits = 0, double SdrWhiteNits = 0)
{
    // A rejected HDR surface belongs to one connected display, even if another
    // display reports identical luminance values or Windows reuses its ID.
    public long DisplayGeneration { get; init; }
    internal string MonitorKey { get; init; } = "";
    internal string MonitorName { get; init; } = "";
    internal bool QueryFailed { get; init; }
    internal bool HasPeak => PeakNits is >= 100 and <= 10000;
    internal int RefreshRate { get; init; }
    internal string ProfilePath { get; init; } = "";
}

public sealed record VideoDisplayProfile(bool ForceSdr, string ToneMapping, int PeakNits, int SubtitleWhiteNits)
{
    public bool Enabled { get; init; } = true;
    public int CurvePercent { get; init; }
    public string PeakDetection { get; init; } = "no";
    internal VideoColorOptions Options() => new VideoColorOptions(ForceSdr, ToneMapping, PeakNits, SubtitleWhiteNits)
        { CurvePercent = CurvePercent, PeakDetection = PeakDetection }.Normalize();
}

public sealed record VideoColorOptions(bool ForceSdr = false, string ToneMapping = "auto", int PeakNits = 0,
    int SubtitleWhiteNits = 0)
{
    public int CurvePercent { get; init; }
    public string PeakDetection { get; init; } = "no";
    internal SdrMapping Mapping => SdrMapping.Resolve(ToneMapping, CurvePercent, PeakDetection);

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, VideoDisplayProfile>? Displays { get; init; }

    internal bool HasProfile(string key) => key.Length > 0 && Displays?.GetValueOrDefault(key) is { Enabled: true };

    internal VideoColorOptions ForDisplay(string key) =>
        key.Length > 0 && Displays?.GetValueOrDefault(key) is { Enabled: true } profile ? profile.Options() : this;

    internal VideoColorOptions UseProfile(string key, bool enabled)
    {
        if (key.Length == 0) return this;
        if (Displays?.GetValueOrDefault(key) is not { } current) return enabled ? WithProfile(key, this) : this;
        return this with { Displays = new Dictionary<string, VideoDisplayProfile>(Displays)
            { [key] = current with { Enabled = enabled } } };
    }

    internal VideoColorOptions WithProfile(string key, VideoColorOptions? value)
    {
        if (key.Length == 0) return this;
        var profiles = Displays is null ? new Dictionary<string, VideoDisplayProfile>() : new(Displays);
        if (value is null) profiles.Remove(key);
        else
        {
            var profile = new VideoDisplayProfile(value.ForceSdr, value.ToneMapping, value.PeakNits, value.SubtitleWhiteNits)
                { CurvePercent = value.CurvePercent, PeakDetection = value.PeakDetection };
            if (profiles.GetValueOrDefault(key) == profile) return this;
            profiles[key] = profile;
        }
        return this with { Displays = profiles.Count == 0 ? null : profiles };
    }

    public VideoColorOptions Normalize() => this with
    {
        ToneMapping = ToneMapping is "balanced" or "highlights" or "bright" or "mobius" or "reinhard" or "hable" or "clip" ? ToneMapping : "auto",
        CurvePercent = ToneMapping is "mobius" or "reinhard" && CurvePercent is >= 1 and <= 99 ? CurvePercent : 0,
        PeakDetection = PeakDetection == "yes" ? "yes" : "no",
        PeakNits = PeakNits is >= 100 and <= 10000 ? PeakNits : 0,
        SubtitleWhiteNits = SubtitleWhiteNits is 80 or 120 or 160 or 203 ? SubtitleWhiteNits : 0
    };

    internal int SubtitleWhite(VideoDisplayCapabilities display) =>
        SubtitleWhiteNits != 0 ? SubtitleWhiteNits :
        display.SdrWhiteNits is > 0 and < 203 ? (int)Math.Round(Math.Max(80, display.SdrWhiteNits)) : 203;
}

public enum VideoTransfer { Unknown, Sdr, Pq, Hlg }
public enum HdrFallback { None, ForcedSdr, SystemSdr, Unsupported, RenderFailed, DisplayUnavailable }
internal readonly record struct HdrMetadata(double? MasteringPeak, double? MaxCll, double? MaxFall)
{
    internal int? DolbyVisionProfile { get; init; }
    internal bool Hdr10Plus { get; init; }
}
public sealed record VideoColorStatus(VideoTransfer Source, bool Hdr10, HdrFallback Fallback, int PeakNits,
    int SourceDepth, string Primaries)
{
    internal static readonly VideoColorStatus Empty = new(VideoTransfer.Unknown, false, HdrFallback.None, 0, 0, "");
    internal VideoDisplayCapabilities Display { get; init; } = new();
    internal HdrMetadata Metadata { get; init; }
    internal bool ManualPeak { get; init; }
    internal int SubtitleWhiteNits { get; init; }
    internal string ToneMapping { get; init; } = "auto";
    internal SdrMapping Mapping { get; init; } = SdrMapping.Auto;
    internal bool Comparing { get; init; }
    internal bool CanExportHdr => Source is VideoTransfer.Pq or VideoTransfer.Hlg && Primaries == "bt.2020" &&
        SourceDepth >= 10 && Metadata.DolbyVisionProfile != 5;
}

public interface IVideoColorOutput
{
    VideoColorStatus ColorStatus { get; }
    event EventHandler? ColorStatusChanged;
    Task SetDisplayAsync(VideoDisplayCapabilities display, CancellationToken token = default);
    Task SetColorOptionsAsync(VideoColorOptions options, CancellationToken token = default);
    Task<bool> RejectHdrSurfaceAsync(Guid sessionId, long generation);
}

internal readonly record struct VideoSignal(VideoTransfer Transfer, int Depth, string Primaries)
{
    internal HdrMetadata Metadata { get; init; }
    internal static VideoSignal From(string? transfer, string? format, string? primaries) => new(transfer switch
    {
        "pq" or "smpte2084" => VideoTransfer.Pq,
        "hlg" or "arib-std-b67" => VideoTransfer.Hlg,
        null or "" or "unknown" or "auto" => VideoTransfer.Unknown,
        _ => VideoTransfer.Sdr
    }, ComponentDepth(format), primaries ?? "");

    // Hardware frames advertise their underlying layout in hw-pixelformat. Average
    // bits per pixel includes chroma subsampling and is not the signal bit depth.
    private static int ComponentDepth(string? format)
    {
        if (string.IsNullOrEmpty(format)) return 0;
        var name = format.AsSpan();
        if (name.EndsWith("le") || name.EndsWith("be")) name = name[..^2];
        if (name is "p010" or "p210" or "p410" or "y210" or "x2rgb10" or "x2bgr10" || name.EndsWith("p10")) return 10;
        if (name is "p012" or "p212" or "p412" || name.EndsWith("p12")) return 12;
        if (name is "p016" or "p216" or "p416" || name.EndsWith("p16")) return 16;
        if (name.EndsWith("p9")) return 9;
        if (name.EndsWith("p14")) return 14;
        return name is "nv12" or "nv21" or "rgb24" or "bgr24" or "rgba" or "bgra" or "gbrp" ||
            (name.StartsWith("yuv") && name.EndsWith("p")) ? 8 : 0;
    }

    internal VideoColorStatus Decide(VideoDisplayCapabilities display, VideoColorOptions options)
    {
        options = options.ForDisplay(display.MonitorKey);
        var hdr = Transfer is VideoTransfer.Pq or VideoTransfer.Hlg;
        var fallback = !hdr ? HdrFallback.None :
            options.ForceSdr ? HdrFallback.ForcedSdr :
            display.QueryFailed ? HdrFallback.DisplayUnavailable :
            !display.HdrEnabled ? HdrFallback.SystemSdr : HdrFallback.None;
        var output = hdr && fallback == HdrFallback.None;
        // Some drivers expose no useful luminance metadata even with HDR enabled.
        var peak = options.PeakNits != 0 ? options.PeakNits :
            display.HasPeak ? (int)Math.Round(display.PeakNits) : 1000;
        return new(Transfer, output, fallback, output ? peak : 0, Depth, Primaries)
        {
            Display = display, Metadata = Metadata, ManualPeak = options.PeakNits > 0,
            SubtitleWhiteNits = options.SubtitleWhite(display), ToneMapping = options.ToneMapping,
            Mapping = options.Mapping
        };
    }
}
