namespace Koukei.Video;

public enum RenderPreset { PowerSaving, Balanced, HighQuality }
public enum VideoSyncMode { Audio, Display, Interpolate }

public sealed record VideoRenderOptions
{
    public RenderPreset Preset { get; init; } = RenderPreset.Balanced;
    public string Upscale { get; init; } = "";
    public string Downscale { get; init; } = "";
    public string Chroma { get; init; } = "";
    public string Deband { get; init; } = "";
    public string Deinterlace { get; init; } = "no";
    public string Dither { get; init; } = "";
    public VideoSyncMode Sync { get; init; }
    public bool DisplayIcc { get; init; }

    internal VideoRenderOptions Normalize() => this with
    {
        Preset = Enum.IsDefined(Preset) ? Preset : RenderPreset.Balanced,
        Upscale = Upscale is "bilinear" or "lanczos" or "spline36" or "ewa_lanczossharp" ? Upscale : "",
        Downscale = Downscale is "bilinear" or "hermite" or "mitchell" or "lanczos" ? Downscale : "",
        Chroma = Chroma is "bilinear" or "bicubic_fast" or "spline36" or "lanczos" ? Chroma : "",
        Deband = Deband is "yes" or "no" ? Deband : "",
        Deinterlace = Deinterlace is "auto" or "yes" ? Deinterlace : "no",
        Dither = Dither is "auto" or "no" or "8" or "10" ? Dither : "",
        Sync = Enum.IsDefined(Sync) ? Sync : VideoSyncMode.Audio
    };

    internal Dictionary<string, string> Properties(VideoDisplayCapabilities monitor, bool hdr)
    {
        var (up, down, chroma, deband, dither) = Preset switch
        {
            RenderPreset.PowerSaving => ("bilinear", "bilinear", "bilinear", "no", "no"),
            RenderPreset.HighQuality => ("ewa_lanczossharp", "mitchell", "spline36", "yes", "auto"),
            _ => ("lanczos", "hermite", "", "no", "auto")
        };
        // libmpv can still infer 8-bit dithering from the initial SDR surface
        // on the paused first frame. The negotiated HDR swap chain is RGB10A2.
        var depth = Dither == "" ? dither : Dither;
        return new()
        {
            ["scale"] = Upscale == "" ? up : Upscale,
            ["dscale"] = Downscale == "" ? down : Downscale,
            ["cscale"] = Chroma == "" ? chroma : Chroma,
            ["deband"] = Deband == "" ? deband : Deband,
            ["deinterlace"] = Deinterlace,
            ["dither-depth"] = hdr && depth == "auto" ? "10" : depth,
            ["display-fps-override"] = Sync != VideoSyncMode.Audio && monitor.RefreshRate is >= 20 and <= 1000
                ? monitor.RefreshRate.ToString(System.Globalization.CultureInfo.InvariantCulture) : "0",
            ["video-sync"] = Sync == VideoSyncMode.Audio ? "audio" : "display-resample",
            ["interpolation"] = Sync == VideoSyncMode.Interpolate ? "yes" : "no",
            ["icc-profile"] = DisplayIcc && !hdr ? monitor.ProfilePath : ""
        };
    }
}

internal sealed record VideoTransform(int Rotation = 0, bool MirrorX = false, bool MirrorY = false,
    double Zoom = 0, double PanX = 0, double PanY = 0, string Crop = "")
{
    internal Dictionary<string, string> Properties()
    {
        static string Number(double value, double limit) =>
            Math.Clamp(value, -limit, limit).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        // Mirroring happens in source axes before the VO rotates the picture.
        var sideways = Rotation is 90 or 270;
        var flipX = sideways ? MirrorY : MirrorX;
        var flipY = sideways ? MirrorX : MirrorY;
        var shaders = new List<string>();
        if (flipX) shaders.Add(Path.Combine(AppContext.BaseDirectory, "Shaders", "MirrorX.glsl"));
        if (flipY) shaders.Add(Path.Combine(AppContext.BaseDirectory, "Shaders", "MirrorY.glsl"));
        return new()
        {
            ["video-rotate"] = Rotation.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["video-zoom"] = Number(Zoom, 2),
            ["video-pan-x"] = Number(PanX, 1),
            ["video-pan-y"] = Number(PanY, 1),
            ["video-crop"] = Crop,
            ["glsl-shaders"] = string.Join(Path.PathSeparator, shaders)
        };
    }
}
