using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Koukei.Mpv;

// Convert the index only. libmpv still fetches and decodes the original fMP4
// segments. A memory:// playlist never writes signed segment URLs to disk.
internal sealed class DashPlaylist(string primary, string? audio, bool audioOnly, long bandwidth)
{
    internal long Bandwidth => bandwidth;
    internal bool AudioOnly => audioOnly;
    private const int MaxSegments = 50000;

    internal string[] Command(string options)
    {
        options += ",demuxer=lavf,demuxer-lavf-format=hls";
        if (audio != null) options += $",audio-file=%{Encoding.UTF8.GetByteCount(audio)}%{audio}";
        return ["loadfile", primary, "replace", "-1", options];
    }

    internal static DashPlaylist Parse(byte[] data, Uri origin, NetworkMedia media)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(data), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4 * 1024 * 1024
            });
            var root = XElement.Load(reader);
            var ns = root.Name.Namespace;
            var periods = root.Elements(ns + "Period").Take(2).ToArray();
            if (root.Name.LocalName != "MPD" || periods.Length != 1 || (string?)root.Attribute("type") == "dynamic" ||
                root.Descendants(ns + "ContentProtection").Any()) throw Invalid();
            var period = periods[0];
            var length = (string?)period.Attribute("duration") ?? (string?)root.Attribute("mediaPresentationDuration");
            var seconds = length == null ? 0 : XmlConvert.ToTimeSpan(length).TotalSeconds;
            var tracks = period.Elements(ns + "AdaptationSet").SelectMany(s => s.Elements(ns + "Representation")).ToList();
            XElement? Best(string kind) => tracks.Where(r =>
            {
                var mime = Attribute(r, "mimeType");
                return mime == kind + "/mp4" || mime == null && Attribute(r, "contentType") == kind;
            }).MaxBy(r => (long?)r.Attribute("bandwidth") ?? 0);
            var video = Best("video");
            var sound = Best("audio");
            string? Build(XElement? track) => track == null ? null : Manifest(track, origin, media, seconds);
            var main = Build(video ?? sound) ?? throw Invalid();
            return new(main, video == null ? null : Build(sound), video == null, (long?)video?.Attribute("bandwidth") ?? 0);
        }
        catch (Exception ex) when (ex is XmlException or FormatException or OverflowException or ArgumentException)
        { throw Invalid(); }
    }

    private static StreamException Invalid() => new(StreamFailure.Dash);
    private static string? Attribute(XElement node, string key) =>
        (string?)node.Attribute(key) ?? (string?)node.Parent?.Attribute(key);

    private static string Manifest(XElement track, Uri origin, NetworkMedia media, double seconds)
    {
        var ns = track.Name.Namespace;
        var baseUri = origin;
        foreach (var node in track.AncestorsAndSelf().Reverse())
            if (node.Element(ns + "BaseURL") is { } location) baseUri = new Uri(baseUri, location.Value.Trim());
        string Address(string path)
        {
            var link = new Uri(baseUri, path);
            if (!NetworkMedia.TryAddress(link.AbsoluteUri, out _) || link.AbsoluteUri.Length > 8192 ||
                (origin.Scheme == "https" && link.Scheme != "https") || media.HasPrivateHeaders && !media.SameOrigin(link))
                throw Invalid();
            return link.GetLeftPart(UriPartial.Query);
        }

        var templates = track.AncestorsAndSelf().Select(e => e.Element(ns + "SegmentTemplate") ?? e.Element(ns + "SegmentList"))
            .OfType<XElement>().ToArray();
        if (templates.Length == 0) throw Invalid();
        string? Value(string key) => templates.Select(t => (string?)t.Attribute(key)).FirstOrDefault(s => s != null);
        long Number(string key, long fallback) => Value(key) is { } value ? XmlConvert.ToInt64(value) : fallback;
        var timescale = Number("timescale", 1);
        var first = Number("startNumber", 1);
        var offset = Number("presentationTimeOffset", 0);
        if (timescale <= 0 || first < 0 || offset < 0) throw Invalid();
        var id = (string?)track.Attribute("id") ?? "";
        var bandwidth = (long?)track.Attribute("bandwidth") ?? 0;
        if (id.Length > 256) throw Invalid();
        string Expand(string pattern, long number, long time)
        {
            if (pattern.Length > 8192) throw Invalid();
            return Regex.Replace(pattern, @"\$\$|\$(RepresentationID|Number|Time|Bandwidth)(?:%0([1-9])d)?\$", match =>
            {
                if (match.Value == "$$") return "$";
                var name = match.Groups[1].Value;
                if (name == "RepresentationID") return id;
                var value = name switch { "Time" => time, "Bandwidth" => bandwidth, _ => number };
                return value.ToString("D" + match.Groups[2].Value, CultureInfo.InvariantCulture);
            });
        }

        var init = templates[0].Element(ns + "Initialization");
        var map = Value("initialization") ?? (string?)init?.Attribute("sourceURL") ?? throw Invalid();
        var pattern = Value("media");
        var list = templates[0].Elements(ns + "SegmentURL").ToArray();
        var body = new StringBuilder();
        body.Append("#EXT-X-MAP:URI=\"").Append(Address(Expand(map, first, 0))).Append("\"\n");
        var count = 0;
        double longest = 0;
        void Add(long time, long duration)
        {
            if (count >= MaxSegments || duration <= 0 || time < 0 || body.Length > 12 * 1024 * 1024) throw Invalid();
            var path = pattern != null ? Expand(pattern, checked(first + count), time) :
                count < list.Length ? (string?)list[count].Attribute("media") : null;
            if (path == null) throw Invalid();
            var span = (double)duration / timescale;
            longest = Math.Max(longest, span);
            body.Append("#EXTINF:").Append(span.ToString("0.#########", CultureInfo.InvariantCulture))
                .Append(",\n").Append(Address(path)).Append('\n');
            count++;
        }

        var timeline = templates.Select(t => t.Element(ns + "SegmentTimeline")).FirstOrDefault(t => t != null);
        checked
        {
            var end = offset + (long)Math.Round(seconds * timescale);
            if (timeline != null)
            {
                long time = 0;
                var steps = timeline.Elements(ns + "S").ToArray();
                for (int i = 0; i < steps.Length; i++)
                {
                    var step = steps[i];
                    time = (long?)step.Attribute("t") ?? time;
                    var d = (long?)step.Attribute("d") ?? 0;
                    var repeat = (long?)step.Attribute("r") ?? 0;
                    if (d <= 0 || repeat < -1) throw Invalid();
                    if (repeat == -1)
                    {
                        long boundary = (long?)steps.ElementAtOrDefault(i + 1)?.Attribute("t") ?? end;
                        if (boundary <= time) throw Invalid();
                        repeat = (boundary - time - 1) / d;
                    }
                    for (long j = 0; j <= repeat; j++, time += d) Add(time, d);
                }
            }
            else
            {
                var d = Number("duration", 0);
                if (d <= 0) throw Invalid();
                var total = list.Length > 0 ? list.Length : (end - offset + d - 1) / d;
                for (int i = 0; i < total; i++)
                {
                    var time = offset + i * d;
                    Add(time, end > time ? Math.Min(d, end - time) : d);
                }
            }
        }
        if (count == 0 || list.Length > 0 && count != list.Length) throw Invalid();
        var target = Math.Max(1, Math.Ceiling(longest)).ToString(CultureInfo.InvariantCulture);
        return $"memory://#EXTM3U\n#EXT-X-VERSION:7\n#EXT-X-TARGETDURATION:{target}\n#EXT-X-PLAYLIST-TYPE:VOD\n{body}#EXT-X-ENDLIST\n";
    }
}
