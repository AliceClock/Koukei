namespace Koukei.Audio;

public sealed record AudioEffects(int ReplayGain = 0, int Bass = 0, int Mid = 0, int Treble = 0)
{
    internal string Gain => ReplayGain switch { 1 => "track", 2 => "album", _ => "no" };
    internal bool Enabled => Gain != "no" || Bass != 0 || Mid != 0 || Treble != 0;
    internal string Filter(bool drain, double? stopAt = null, string? packedFormat = null, AudioTimeline.Overlap? overlap = null)
    {
        var bands = new[] { (100, Bass), (1000, Mid), (8000, Treble) };
        var filters = bands.Where(b => b.Item2 != 0)
            .Select(b => FormattableString.Invariant($"equalizer=f={b.Item1}:t=q:w=0.8:g={Math.Clamp(b.Item2, -12, 12)}"));
        // Keep WASAPI supplied while its last buffer drains. Pad only at
        // physical EOF, never between segments of a continuous input.
        if (stopAt is { } end) filters = filters.Append(FormattableString.Invariant($"atrim=end={end:F9}"));
        if (drain) filters = filters.Append("apad=pad_dur=0.1");
        if (overlap != null)
        {
            // Mirror mpv's conversion, then trim by timestamp so a later seek
            // into this batch does not remove the warm-up a second time.
            filters = filters.Append("aformat=sample_fmts=flt")
                .Append($"aresample={overlap.OutputRate}:filter_size=16:cutoff=0.8:linear_interp=0")
                .Append(FormattableString.Invariant($"atrim=start={overlap.Warmup:F12}"));
        }
        var chain = string.Join(",", filters);
        var filter = chain.Length == 0 ? "" : $"lavfi=[{chain}]:fix-pts=no";
        if (packedFormat is null) return filter;
        var pack = $"format=format={packedFormat}";
        return filter.Length == 0 ? pack : $"{pack},{filter}";
    }
}
