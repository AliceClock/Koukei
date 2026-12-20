using System.Globalization;

namespace Koukei.Mpv;

// mpv's vo_libmpv renderer is shared by playback and offscreen frame extraction.
// A preset is resolved once, before it reaches any renderer or cache key.
internal readonly record struct SdrMapping(string Curve, string Parameter, string PeakDetection)
{
    internal static SdrMapping Auto => new("auto", "default", "no");
    internal string CacheKey => $"poster-v3-{Curve}-{Parameter}-{PeakDetection}";

    internal static SdrMapping Resolve(string mode, int percent, string detection)
    {
        var (curve, parameter) = mode switch
        {
            "balanced" => ("reinhard", "0.5"),
            "highlights" => ("hable", "default"),
            "bright" => ("mobius", "0.5"),
            "mobius" or "reinhard" when percent is >= 1 and <= 99 =>
                (mode, (percent / 100d).ToString("0.##", CultureInfo.InvariantCulture)),
            "mobius" or "reinhard" or "hable" or "clip" => (mode, "default"),
            _ => ("auto", "default")
        };
        return new(curve, parameter, detection == "yes" ? "yes" : "no");
    }

    internal void Apply(Action<string, string> set)
    {
        set("tone-mapping", Curve);
        set("tone-mapping-param", Parameter);
        set("hdr-compute-peak", PeakDetection);
    }

    internal void ConfigureThumbnail(Action<string, string> set)
    {
        set("target-prim", "bt.709");
        set("target-trc", "gamma2.2");
        set("screenshot-tag-colorspace", "no");
        Apply(set);
    }
}
