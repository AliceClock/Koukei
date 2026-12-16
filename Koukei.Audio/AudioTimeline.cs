using System.Text;
using Koukei.Mpv;

namespace Koukei.Audio;

// A single mpv input keeps the filter and resampler history across file boundaries.
// Adjacent sources need compatible PCM and an exact sample count.
internal sealed class AudioTimeline
{
    // Lossless tracks have integer PCM lengths and one initial EDL end bias.
    // Bound file opens even for a large folder. Other codecs use a smaller
    // window because their individual timestamp margins can accumulate.
    internal const int MaxTracks = 1024;
    private const int CompressedTracks = 64;

    private readonly record struct Segment(PreparedAudio? Entry, double Start, double Duration);
    private readonly List<Segment> _segments = [];
    private int _index;

    private readonly bool _useAacEdits;
    private AudioTimeline(bool useAacEdits) => _useAacEdits = useAacEdits;

    public string? PackedFormat { get; private set; }
    public string Source { get; private set; } = "";

    // The EDL already accounts for the AAC media edit. Scope the demuxer
    // option to this playlist entry so subsequent files keep their own edits.
    public static string[] LoadCommand(string path, AudioTimeline? timeline, string mode) =>
        timeline is { _useAacEdits: true }
            ? ["loadfile", timeline.Source, mode, "-1", "demuxer-lavf-o=ignore_editlist=1"]
            : ["loadfile", timeline?.Source ?? Path.GetFullPath(path), mode];

    public int Remaining => _segments.Count - _index - 1;
    public double Start => _segments[_index].Start;
    public double Duration => _segments[_index].Duration;
    public PreparedAudio? Next => _index + 1 < _segments.Count ? _segments[_index + 1].Entry : null;
    public double End => Start + Duration;
    public void Advance() => _index++;

    public static AudioTimeline? Create(AudioPlaybackRequest request, CancellationToken token)
    {
        var first = MpvSourceBitDepth.ReadFrames(request.FilePath, token);
        if (first is not { Rate: > 0, Channels: > 0, Count: > 0 } format) return null;
        var timeline = new AudioTimeline(format.Format == "aac");
        var edl = new StringBuilder("edl://!delay_open,media_type=audio");
        long offset = 0;
        Append(request.FilePath, null, format);
        int limit = format.Lossless ? MaxTracks : CompressedTracks;
        foreach (var entry in request.Following)
        {
            if (timeline._segments.Count >= limit) break;
            // Only raw ADTS requires walking packet headers. Bound the amount
            // of I/O for each batch as well as the per-file reader budget.
            if (format.Format == "adts" && offset >= 16384L * 1024) break;
            var frames = MpvSourceBitDepth.ReadFrames(entry.Path, token);
            if (frames is not { Count: > 0 } source || !format.SameFormat(source)) break;
            // Planar and packed decoder outputs can alternate across codecs.
            // Normalize before lavfi so it never drains apad at an internal cut.
            if (format.Format != source.Format)
                timeline.PackedFormat = format.Bits <= 16 ? "s16" : "s32";
            Append(entry.Path, entry, source);
        }
        // Even a single M4A between two rate changes must honor its media
        // edit. Native playlist handoff otherwise plays its final padding.
        if (timeline.Next is null && !timeline._useAacEdits) return null;
        timeline.Source = edl.ToString();
        return timeline;

        void Append(string path, PreparedAudio? entry, MpvSourceBitDepth.AudioFrames input)
        {
            // Keep the displayed clock on integer frames. mpv truncates the
            // last frame count, so EDL ends must fall just above that boundary.
            // 1/256 sample exceeds one MP3 timestamp tick (1/14112000 s)
            // at 48 kHz, yet adds at most 1/4 sample across 64 parts.
            var margin = input.Format switch
            {
                "mp3" => 1d / 256,
                "aac" => offset == 0 ? 0.00025 : 0,
                _ => offset == 0 ? 0.25 : 0
            };
            // Seek into the preceding packet for AAC overlap decoding. lavf
            // truncates the seek to microseconds while the decoder rounds to
            // samples. Stay just inside half a sample, including the end bias.
            double begin = (input.Priming - (input.Format == "aac" ? 0.499 : 0)) / input.Rate;
            var frames = input.Count;
            var length = (frames + margin) / input.Rate;
            var fullPath = Path.GetFullPath(path);
            edl.Append(FormattableString.Invariant($";%{Encoding.UTF8.GetByteCount(fullPath)}%{fullPath},{begin:0.############},{length:F12}"));
            timeline._segments.Add(new(entry, (double)offset / format.Rate, (double)frames / format.Rate));
            offset += frames;
        }
    }
}
