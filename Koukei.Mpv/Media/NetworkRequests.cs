using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Koukei.Mpv;

internal enum StreamFailure { Retry, Timeout, Certificate, Access, Expired, Missing, Format, Subtitle, Dash, Stale }

internal sealed class StreamException(StreamFailure reason) : Exception(reason.ToString())
{
    internal StreamFailure Reason => reason;
}

internal sealed partial class NetworkMedia
{
    private readonly string _headers, _agent, _referer;
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    }) { Timeout = Timeout.InfiniteTimeSpan };
    private Uri? _subtitle;
    private DashPlaylist? _dash;
    internal bool IsDash => Extension == ".mpd" || _dash != null;
    internal string? ExplicitTitle { get; private set; }
    internal bool HasSubtitle => _subtitle != null;
    internal TimeSpan? Start { get; init; }

    internal bool InheritsSubtitle { get; private set; }

    internal void InheritPresentation(NetworkMedia previous)
    {
        if (ExplicitTitle == null && previous.ExplicitTitle != null) Title = ExplicitTitle = previous.ExplicitTitle;
        if (_subtitle == null && previous._subtitle != null)
        {
            _subtitle = previous._subtitle;
            InheritsSubtitle = true;
        }
    }

    private void SetSubtitle(string address)
    {
        if (!TryAddress(address, out var uri)) throw new FormatException("URL");
        _subtitle = uri;
    }

    internal bool SameOrigin(Uri uri) => new Uri(_url).GetLeftPart(UriPartial.Authority) == uri.GetLeftPart(UriPartial.Authority);
    internal bool HasPrivateHeaders => _headers.Length > 0 || _referer.Length > 0;

    // Only the original origin receives caller credentials, even after a redirect.
    private async Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken token)
    {
        for (var redirects = 0; redirects <= 5; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (SameOrigin(uri))
            {
                if (_agent.Length > 0) request.Headers.TryAddWithoutValidation("User-Agent", _agent);
                if (_referer.Length > 0) request.Headers.TryAddWithoutValidation("Referer", _referer);
                foreach (var line in _headers.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                {
                    var colon = line.IndexOf(':');
                    request.Headers.TryAddWithoutValidation(line[..colon], line[(colon + 1)..].Trim());
                }
            }
            var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } next &&
                    Uri.TryCreate(uri, next, out var target) && TryAddress(target.AbsoluteUri, out _) &&
                    !(uri.Scheme == "https" && target.Scheme != "https"))
                {
                    uri = target;
                    continue;
                }
                throw new StreamException(Classify((int)response.StatusCode, uri));
            }
        }
        throw new StreamException(StreamFailure.Retry);
    }

    internal static StreamFailure Classify(int status, Uri uri) => status switch
    {
        410 => StreamFailure.Expired,
        401 or 403 when Regex.IsMatch(uri.Query, @"[?&](?:expires?|exp|x-amz-expires|x-goog-expires|se|signature|sig)=", RegexOptions.IgnoreCase) => StreamFailure.Expired,
        401 or 403 or 407 => StreamFailure.Access,
        404 => StreamFailure.Missing,
        408 or 504 => StreamFailure.Timeout,
        415 => StreamFailure.Format,
        _ => StreamFailure.Retry
    };

    private static async Task<T> FetchAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken token)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
        timer.CancelAfter(TimeSpan.FromSeconds(8));
        try { return await action(timer.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new StreamException(StreamFailure.Timeout); }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.SecureConnectionError)
        { throw new StreamException(StreamFailure.Certificate); }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        { throw new StreamException(StreamFailure.Retry); }
    }

    internal async Task<StreamFailure?> DiagnoseAsync(CancellationToken token)
    {
        try
        {
            return await FetchAsync<StreamFailure?>(async ct =>
            {
                using var response = await GetAsync(new Uri(_url), ct).ConfigureAwait(false);
                return null;
            }, token);
        }
        catch (StreamException ex) { return ex.Reason; }
    }

    // Known direct links keep their single open. Probe opaque endpoints without
    // opening a render device. Real tracks take precedence over a MIME hint.
    internal async Task<bool> ResolveAudioAsync(bool? forced, CancellationToken token)
    {
        if (!IsDash && (forced != null || AudioHint || IsHls ||
            Extension is ".mp4" or ".mkv" or ".webm" or ".mov" or ".avi" or ".ts" or ".m4v"))
            return forced ?? AudioHint;
        var mime = await FetchAsync(async ct =>
        {
            using var response = await GetAsync(new Uri(_url), ct).ConfigureAwait(false);
            var type = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
            if (IsDash || type == "application/dash+xml")
            {
                var bytes = await ReadLimitedAsync(response, 4 * 1024 * 1024, StreamFailure.Dash, ct).ConfigureAwait(false);
                _dash = DashPlaylist.Parse(bytes, response.RequestMessage!.RequestUri!, this);
            }
            return type;
        }, token);
        if (_dash != null) return _dash.AudioOnly;
        if (mime is "text/html" or "application/json") throw new StreamException(StreamFailure.Format);
        if (mime is "application/vnd.apple.mpegurl" or "application/x-mpegurl") return false;
        try { return await MpvMediaProbe.IsAudioStreamAsync(this, token); }
        catch (Exception ex) when (ex is MpvException or InvalidDataException or TimeoutException)
        {
            return mime?.StartsWith("audio/", StringComparison.Ordinal) == true;
        }
    }

    private static async Task<byte[]> ReadLimitedAsync(HttpResponseMessage response, int max, StreamFailure error, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > max) throw new StreamException(error);
        await using var input = await response.Content.ReadAsStreamAsync(token);
        using var bytes = new MemoryStream();
        byte[] buffer = new byte[32768];
        int count;
        while ((count = await input.ReadAsync(buffer, token)) != 0)
        {
            if (bytes.Length + count > max) throw new StreamException(error);
            bytes.Write(buffer, 0, count);
        }
        return bytes.ToArray();
    }

    internal Task<(byte[] Bytes, string Extension)> SubtitleAsync(CancellationToken token, Uri? address = null) => FetchAsync(async ct =>
    {
        using var response = await GetAsync(address ?? _subtitle!, ct).ConfigureAwait(false);
        var bytes = await ReadLimitedAsync(response, 8 * 1024 * 1024, StreamFailure.Subtitle, ct).ConfigureAwait(false);
        var sample = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 8192)).TrimStart('\uFEFF', ' ', '\r', '\n');
        if (sample.StartsWith("WEBVTT", StringComparison.Ordinal)) return (bytes, ".vtt");
        if (sample.Contains("[Script Info]", StringComparison.OrdinalIgnoreCase))
            return (bytes, sample.Contains("[V4 Styles]", StringComparison.OrdinalIgnoreCase) ? ".ssa" : ".ass");
        if (Regex.IsMatch(sample, @"(?m)^\s*\d{1,3}:\d\d:\d\d[.,]\d+\s*-->")) return (bytes, ".srt");
        throw new StreamException(StreamFailure.Subtitle);
    }, token);
}
