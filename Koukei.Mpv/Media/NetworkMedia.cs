using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LibMpv.Managed.Interop;

namespace Koukei.Mpv;

// The address and HTTP fields live only in the queue entry. Shell surfaces,
// diagnostics and resume records use a non-playable identifier instead.
internal sealed partial class NetworkMedia
{
    private readonly string _url;
    private readonly string _options;
    internal string Key { get; }
    internal string Fingerprint { get; }
    internal string Title { get; private set; }
    internal string Host { get; }
    internal string Extension { get; }
    internal bool IsHls => Extension == ".m3u8";
    internal bool LiveHint { get; }
    internal bool AudioHint => Extension is ".aac" or ".ac3" or ".aif" or ".aiff" or ".alac" or ".flac" or ".m4a" or ".mp3" or ".oga" or ".ogg" or ".opus" or ".wav" or ".wma" or ".weba";
    internal static string DisplayPath(string path) => IsKey(path) ? new Uri(path).Host : path;
    internal static bool IsKey(string path) => path.StartsWith("koukei-net://", StringComparison.Ordinal);
    internal static bool TryAddress(string? value, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 16384 || value.Any(char.IsControl) ||
            value.Contains('\\') || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var address) ||
            address.Scheme is not ("http" or "https") || address.Host.Length == 0 || address.UserInfo.Length != 0) return false;
        uri = address;
        return true;
    }

    internal NetworkMedia(string address, string userAgent = "", string referrer = "", string fields = "", bool live = false, bool radio = false, string? title = null, string? subtitle = null)
    {
        if (!TryAddress(address, out var uri)) throw new FormatException("URL");
        _url = uri.GetLeftPart(UriPartial.Query);
        Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_url)));
        Host = uri.Host;
        Extension = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        Key = $"koukei-net://{Host}/{Fingerprint}";
        string label = Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(uri.AbsolutePath));
        Title = label.Length is > 0 and <= 180 && !label.Any(char.IsControl) && label is not ("index" or "master" or "playlist") ? label : Host;
        if (title is { Length: > 256 } || title?.Any(char.IsControl) == true) throw new FormatException("Title");
        if (!string.IsNullOrWhiteSpace(title)) Title = ExplicitTitle = title.Trim();
        if (!string.IsNullOrWhiteSpace(subtitle)) SetSubtitle(subtitle);
        LiveHint = live || radio;
        live = LiveHint;
        var options = new List<string>();
        // mpv parses the outer key/value list separately from nested header
        // and libavformat lists. Prefix the exact UTF-8 length at each layer.
        static string Quote(string value) => $"%{Encoding.UTF8.GetByteCount(value)}%{value}";
        void Set(string key, string value) => options.Add(key + "=" + Quote(value));
        Set("tls-verify", "yes");
        Set("network-timeout", "8");
        Set("cache", "yes");
        Set("cache-on-disk", "no");
        Set("cache-pause", "yes");
        Set("cache-pause-initial", "yes");
        Set("cache-pause-wait", live ? "0.5" : "1.5");
        Set("cache-secs", live ? "6" : "30");
        Set("demuxer-readahead-secs", live ? "6" : "30");
        Set("demuxer-max-bytes", live ? "32MiB" : "128MiB");
        Set("demuxer-max-back-bytes", live ? "4MiB" : "16MiB");
        Set("ytdl", "no");
        Set("autoload-files", "no");
        var reconnect = $"reconnect=1,reconnect_streamed=1,reconnect_on_network_error=1,reconnect_on_http_error={Quote("408,429,5xx")},reconnect_delay_max=3,reconnect_max_retries=3,reconnect_delay_total_max=7";
        Set("stream-lavf-o", radio && !IsHls ? reconnect + ",reconnect_at_eof=1" : reconnect);
        Set("demuxer-lavf-o", reconnect + (IsHls || live ? ",live_start_index=-1" : ""));
        if (userAgent.Length > 512 || userAgent.Any(char.IsControl) || fields.Length > 8192) throw new FormatException("HTTP");
        if (userAgent.Trim().Length > 0) Set("user-agent", userAgent.Trim());
        if (referrer.Trim().Length > 0)
        {
            if (!TryAddress(referrer, out var referer)) throw new FormatException("Referer");
            Set("referrer", referer.GetLeftPart(UriPartial.Query));
        }
        var headers = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Host", "Content-Length", "Connection", "Transfer-Encoding", "Range", "User-Agent", "Referer", "Proxy-Authorization", "Upgrade" };
        foreach (var line in fields.Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0 || line.Any(char.IsControl) || !names.Add(line[..colon]) ||
                !line[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c == '-') || string.IsNullOrWhiteSpace(line[(colon + 1)..]))
                throw new FormatException("HTTP");
            headers.Add(line.Replace("\\", "\\\\").Replace(",", "\\,"));
        }
        if (headers.Count > 0) Set("http-header-fields", string.Join(',', headers));
        _headers = fields;
        _agent = userAgent.Trim();
        _referer = referrer.Trim();
        _options = string.Join(',', options);
    }

    internal string[] LoadCommand() => _dash?.Command(_options) ?? ["loadfile", _url, "replace", "-1", _options];

    internal static readonly string[] Properties = ["paused-for-cache", "cache-speed", "demuxer-cache-duration",
        "cache-buffering-state", "media-title", "metadata/by-key/title", "metadata/by-key/icy-title", "metadata/by-key/artist", "metadata/by-key/album", "file-format"];

    internal NetworkStatus Connecting => new(LiveHint, false, 0, 0, 0, Title, null, null, Connecting: true);

    internal NetworkStatus Read(Func<string, string?> get, double duration)
    {
        double Number(string key) => double.TryParse(get(key), CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? Math.Max(0, n) : 0;
        string? Tag(string key)
        {
            var s = get(key)?.Trim();
            return s is { Length: > 0 and <= 256 } && !s.Any(char.IsControl) && !s.Contains("://") && !s.Contains('?') ? s : null;
        }
        var hls = IsHls || IsDash || get("file-format") == "hls";
        return new(LiveHint || (duration <= 0 || get("seekable") == "no") && hls,
            // For HLS, cache-speed measures the manifest alone. Only show measured media rates.
            get("paused-for-cache") == "yes", hls ? null : (long)Number("cache-speed"), Number("demuxer-cache-duration"),
            (int)Math.Min(100, Number("cache-buffering-state")),
            ExplicitTitle ?? Tag("metadata/by-key/icy-title") ?? Tag("metadata/by-key/title") ?? (hls ? Title : Tag("media-title") ?? Title), Tag("metadata/by-key/artist"), Tag("metadata/by-key/album"),
            HighRate: duration > 0 && (_dash?.Bandwidth > 20_000_000 || Number("file-size") / duration > 2_500_000 ||
                Number("video-bitrate") > 20_000_000));
    }
}

internal sealed record NetworkStatus(bool Live, bool Buffering, long? BytesPerSecond, double Seconds, int Percent,
    string Title, string? Artist, string? Album, bool Connecting = false, bool HighRate = false)
{
    internal bool IsInterrupted(double position, double duration) => Live ||
        duration > 0 && position + Math.Max(1.5, Math.Min(5, duration * .001)) < duration;

    internal bool NeedsBufferUpdate(NetworkStatus? previous, double position) =>
        Live != previous?.Live || HighRate != previous?.HighRate ||
        (!Live && position > 0.5 && Buffering && previous?.Buffering == false);

    // A sliding manifest becomes identifiable only after demuxing. Keep its
    // latency low. After a VOD underrun require a larger refill before resuming.
    internal void AdjustBuffer(MpvHandle handle, double position)
    {
        var seconds = Live ? "6" : "30";
        MpvNative.MpvSetPropertyString(handle, "file-local-options/demuxer-max-bytes", Live ? "32MiB" : HighRate ? "384MiB" : "128MiB");
        MpvNative.MpvSetPropertyString(handle, "file-local-options/demuxer-max-back-bytes", Live ? "4MiB" : HighRate ? "48MiB" : "16MiB");
        MpvNative.MpvSetPropertyString(handle, "file-local-options/cache-secs", seconds);
        MpvNative.MpvSetPropertyString(handle, "file-local-options/demuxer-readahead-secs", seconds);
        MpvNative.MpvSetPropertyString(handle, "file-local-options/cache-pause-wait",
            Live ? "0.5" : Buffering && position > 0.5 ? "3" : "1.5");
    }
}
