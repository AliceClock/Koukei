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

    // Two physical inputs cannot share a resampler. Decode a short tail twice,
    // switch on a point common to both sample grids, and discard the new
    // resampler's warm-up after conversion. The overlap is never a queue item.
    internal sealed record Overlap(string File, long Start, long Count, int Priming, double Cut, int OutputRate, double Warmup)
    {
        internal MpvSourceBitDepth.AudioFrames? DsdSource { get; private init; }

        public static Overlap? Plan(string path, CueTrack? cue, MpvSourceBitDepth.AudioFrames source,
            AudioTimeline? timeline, int outputRate, double position)
        {
            // Even without resampling the DSD decoder needs preceding bits.
            if ((!source.StereoDsd && source.Rate == outputRate) || outputRate <= 0 || source.Rate <= 0 || source.Count <= 0) return null;
            var (first, length) = cue?.Range(source.Rate, source.Count) ?? (0L, source.Count);
            var total = timeline?._frames ?? length;
            int a = source.Rate, b = outputRate;
            while (b > 0) (a, b) = (b, a % b);
            // Use a guard of about 10 ms, extended backwards for lossy decoder
            // history. Leave already buffered samples and earlier tracks alone.
            if (a < 50) return null;
            long unit = source.Rate / a;
            long guard = unit * Math.Max(1, a / 100);
            long cut = total / unit * unit - guard;
            long warmup = source.Lossless || source.StereoDsd ? guard : guard * 20;
            long count = total - cut + warmup;
            double cutTime = (double)cut / source.Rate;
            if (length <= count || cutTime - position < .35) return null;
            return new(path, first + length - count, count, source.Priming, cutTime, outputRate, (double)warmup / source.Rate)
                { DsdSource = source.StereoDsd ? source : null };
        }
    }

    private long _frames;
    internal Overlap? Preroll { get; private init; }
    public string? PackedFormat { get; private set; }
    public string Source { get; private set; } = "";
    private DsdAlbum? _album;
    internal int? DsdRate => _album?.Parts[0].Audio.Rate;
    internal double? CarrierCut { get; private set; }

    internal void ContinueMarkers(AudioTimeline previous)
    {
        // A physical DoP frame must contain two consecutive bytes per channel.
        // On a half-frame boundary move the last pair of channel bytes to the
        // new stream and omit the preceding stream's padded carrier word.
        var prior = previous._album!;
        var current = _album!;
        long frames = previous._frames / 2;
        current.InvertMarker = prior.InvertMarker ^ (frames % 2 != 0);
        if (previous._frames % 2 == 0) return;
        double rate = current.Parts[0].Audio.Rate;
        CarrierCut = (frames + .125) * 2 / rate;
        current.PrependTail(prior.Parts[^1]);
        _frames++;
        for (int i = 0; i < _segments.Count; i++)
            _segments[i] = _segments[i] with { Start = _segments[i].Start + 1 / rate };
    }

    // The EDL already accounts for the AAC media edit. Scope the demuxer
    // option to this playlist entry so subsequent files keep their own edits.
    public static string[] LoadCommand(string path, AudioTimeline? timeline, string mode, string? filter = null,
        IMpvPlaybackSession? native = null)
    {
        if (timeline?._album is { } album && native is MpvPlaybackSession session) session.Register(album);
        var options = timeline is { _useAacEdits: true } ? "demuxer-lavf-o=ignore_editlist=1" : "";
        if (filter != null)
        {
            if (options.Length != 0) options += ",";
            options += $"af=%{Encoding.UTF8.GetByteCount(filter)}%{filter}";
        }
        var input = timeline?.Source ?? Path.GetFullPath(path);
        return options.Length == 0 ? ["loadfile", input, mode] : ["loadfile", input, mode, "-1", options];
    }

    public int Remaining => _segments.Count - _index - 1;
    public double Start => _segments[_index].Start;
    public double Duration => _segments[_index].Duration;
    public PreparedAudio? Next => _index + 1 < _segments.Count ? _segments[_index + 1].Entry : null;
    public double End => Start + Duration;
    public void Advance() => _index++;

    public static AudioTimeline? Create(AudioPlaybackRequest request, CancellationToken token, Overlap? overlap = null,
        DsdTransport transport = DsdTransport.Pcm)
    {
        var first = MpvSourceBitDepth.ReadFrames(request.FilePath, token);
        if (first is not { Rate: > 0, Channels: > 0, Count: > 0 } format)
        {
            if (request.Cue != null) throw new InvalidDataException(request.Cue.Sheet);
            return null;
        }
        var timeline = new AudioTimeline(format.Format == "aac") { Preroll = overlap };
        var edl = new StringBuilder("edl://!delay_open,media_type=audio");
        if (format.StereoDsd) timeline._album = new(transport == DsdTransport.PackedDoP);
        // mpv truncates fractional samples when clipping decoded packets. A
        // block starting before a nonzero CUE cut can land a fraction short
        // after its timestamp is converted to the codec time base. Give the
        // first cut the same quarter-sample margin as subsequent boundaries.
        // The leading range decodes to zero samples and has no logical track.
        const double losslessMargin = 0.25;
        bool leadingCut = format.Lossless && (overlap != null || request.Cue is { Start: > 0 });
        if (leadingCut) WriteRange(request.FilePath, 0, losslessMargin / format.Rate);
        long offset = 0;
        if (overlap?.DsdSource is { } prior && timeline._album != null)
        {
            timeline._album.Add(overlap.File, prior, overlap.Start, overlap.Count);
            offset = overlap.Count;
        }
        else if (overlap != null)
        {
            var bias = format.Format == "aac" ? -0.499 : format.Lossless ? losslessMargin : 0;
            var margin = format.Format switch { "mp3" => 1d / 256, "aac" => .00025, _ => 0 };
            WriteRange(overlap.File, (overlap.Start + overlap.Priming + bias) / format.Rate,
                (overlap.Count + margin) / format.Rate);
            offset = overlap.Count;
        }
        string? previousFile = null;
        long previousEnd = -1, rangeStart = 0;
        int commandStart = 0;
        double rangeMargin = 0;
        Append(request.FilePath, null, format, request.Cue);
        int limit = format.Lossless ? MaxTracks : CompressedTracks;
        foreach (var entry in request.Following)
        {
            if (timeline._segments.Count >= limit) break;
            // Only raw ADTS requires walking packet headers. Bound the amount
            // of I/O for each batch as well as the per-file reader budget.
            if (format.Format == "adts" && offset >= 16384L * 1024) break;
            token.ThrowIfCancellationRequested();
            var frames = entry.Path == request.FilePath ? format : MpvSourceBitDepth.ReadFrames(entry.Path, token);
            if (frames is not { Count: > 0 } source || !format.SameFormat(source)) break;
            // Planar and packed decoder outputs can alternate across codecs.
            // Normalize before lavfi so it never drains apad at an internal cut.
            if (timeline._album == null && format.Format != source.Format)
                timeline.PackedFormat = format.Bits <= 16 ? "s16" : "s32";
            try { Append(entry.Path, entry, source, entry.Cue); }
            catch (InvalidDataException) { break; }
        }
        // Even a single M4A between two rate changes must honor its media
        // edit. Native playlist handoff otherwise plays its final padding.
        if (transport == DsdTransport.Pcm && timeline.Next is null && !timeline._useAacEdits && request.Cue == null && overlap == null) return null;
        timeline._frames = offset;
        timeline.Source = timeline._album?.Uri ?? edl.ToString();
        return timeline;

        void WriteRange(string path, double begin, double length)
        {
            var fullPath = Path.GetFullPath(path);
            edl.Append(FormattableString.Invariant($";%{Encoding.UTF8.GetByteCount(fullPath)}%{fullPath},{begin:0.############},{length:F12}"));
        }

        void Append(string path, PreparedAudio? entry, MpvSourceBitDepth.AudioFrames input, CueTrack? cue)
        {
            var (start, frames) = cue?.Range(input.Rate, input.Count) ?? (0L, input.Count);
            if (timeline._album != null) timeline._album.Add(path, input, start, frames);
            else WriteEdit(path, input, cue, start, frames);
            timeline._segments.Add(new(entry, (double)offset / format.Rate, (double)frames / format.Rate));
            offset += frames;
        }

        void WriteEdit(string path, MpvSourceBitDepth.AudioFrames input, CueTrack? cue, long start, long frames)
        {
            // Keep the displayed clock on integer frames. mpv truncates the
            // last frame count, so EDL ends must fall just above that boundary.
            // 1/256 sample exceeds one MP3 timestamp tick (1/14112000 s)
            // at 48 kHz, yet adds at most 1/4 sample across 64 parts.
            var margin = input.Format switch
            {
                "mp3" => 1d / 256,
                "aac" => offset == 0 ? 0.00025 : 0,
                _ => offset == 0 && !leadingCut ? losslessMargin : 0
            };
            // Keep contiguous CD tracks in one demuxer range. Their logical
            // clocks still advance independently, without seeking at each cut.
            if (cue != null && previousFile == path && previousEnd == start)
                edl.Length = commandStart;
            else
            {
                commandStart = edl.Length;
                rangeStart = start;
                rangeMargin = margin;
            }
            previousFile = path;
            previousEnd = start + frames;
            // Align a nonzero lossless cut with the fractional EDL boundary.
            // AAC needs the preceding packet for overlap decoding instead.
            double startBias = input.Format == "aac" ? -0.499 : input.Lossless && rangeStart > 0 ? losslessMargin : 0;
            double begin = (rangeStart + input.Priming + startBias) / input.Rate;
            var length = (previousEnd - rangeStart + rangeMargin) / input.Rate;
            WriteRange(path, begin, length);
        }
    }
}
