using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Koukei.Metadata.Providers;

namespace Koukei.Metadata.Infrastructure;

public sealed record MetadataHttpCacheEntry(
    byte[] Content,
    string? ContentType,
    string? ETag,
    DateTimeOffset? LastModified,
    DateTimeOffset StoredAt,
    DateTimeOffset ExpiresAt);

public interface IMetadataHttpCache
{
    ValueTask<MetadataHttpCacheEntry?> GetAsync(string key, CancellationToken cancellationToken = default);

    ValueTask SetAsync(string key, MetadataHttpCacheEntry entry, CancellationToken cancellationToken = default);
}

public sealed class MemoryMetadataHttpCache : IMetadataHttpCache
{
    private readonly ConcurrentDictionary<string, MetadataHttpCacheEntry> _entries = new(StringComparer.Ordinal);

    public ValueTask<MetadataHttpCacheEntry?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _entries.TryGetValue(key, out var entry);
        return ValueTask.FromResult(entry is null ? null : Clone(entry));
    }

    public ValueTask SetAsync(string key, MetadataHttpCacheEntry entry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _entries[key] = Clone(entry);
        return ValueTask.CompletedTask;
    }

    private static MetadataHttpCacheEntry Clone(MetadataHttpCacheEntry entry) =>
        entry with { Content = entry.Content.ToArray() };
}

public interface IProviderRateLimiter
{
    ValueTask AcquireAsync(string providerKey, CancellationToken cancellationToken = default);
}

public sealed class NoOpProviderRateLimiter : IProviderRateLimiter
{
    public static NoOpProviderRateLimiter Instance { get; } = new();

    private NoOpProviderRateLimiter()
    {
    }

    public ValueTask AcquireAsync(string providerKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Enforces a minimum interval per provider and serializes its reservation operation. The wait is
/// cancellation-aware. Use a one-second interval for MusicBrainz public API clients.
/// </summary>
public sealed class FixedIntervalProviderRateLimiter : IProviderRateLimiter, IDisposable
{
    private readonly TimeSpan _minimumInterval;
    private readonly ConcurrentDictionary<string, ProviderGate> _gates = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public FixedIntervalProviderRateLimiter(TimeSpan minimumInterval)
    {
        if (minimumInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumInterval));
        }

        _minimumInterval = minimumInterval;
    }

    public async ValueTask AcquireAsync(string providerKey, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerKey);
        var gate = _gates.GetOrAdd(providerKey, static _ => new ProviderGate());
        await gate.Mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var delay = gate.NextPermit - now;
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                now = DateTimeOffset.UtcNow;
            }

            gate.NextPermit = now + _minimumInterval;
        }
        finally
        {
            gate.Mutex.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var gate in _gates.Values)
        {
            gate.Mutex.Dispose();
        }
    }

    private sealed class ProviderGate
    {
        public SemaphoreSlim Mutex { get; } = new(1, 1);

        public DateTimeOffset NextPermit { get; set; } = DateTimeOffset.MinValue;
    }
}

public sealed record ProviderJsonResponse(JsonDocument Document, bool IsFromCache, bool IsStale);

/// <summary>
/// Shared bounded HTTP reader with conditional caching and stale-on-transient-failure behavior.
/// The cache key is supplied separately so API keys never have to appear in persisted cache keys.
/// </summary>
public sealed class ProviderJsonClient
{
    private readonly HttpClient _httpClient;
    private readonly IMetadataHttpCache _cache;
    private readonly IProviderRateLimiter _rateLimiter;
    private readonly int _maximumResponseBytes;

    public ProviderJsonClient(
        HttpClient httpClient,
        IMetadataHttpCache? cache = null,
        IProviderRateLimiter? rateLimiter = null,
        int maximumResponseBytes = 4 * 1024 * 1024)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _cache = cache ?? new MemoryMetadataHttpCache();
        _rateLimiter = rateLimiter ?? NoOpProviderRateLimiter.Instance;
        _maximumResponseBytes = maximumResponseBytes > 0
            ? maximumResponseBytes
            : throw new ArgumentOutOfRangeException(nameof(maximumResponseBytes));
    }

    public async ValueTask<ProviderJsonResponse> GetAsync(
        string providerKey,
        Uri requestUri,
        string cacheKey,
        TimeSpan cacheLifetime,
        Action<HttpRequestMessage>? configureRequest = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheKey);
        ValidateRemoteUri(requestUri);

        var fullCacheKey = HashCacheKey(providerKey, cacheKey);
        var cached = await _cache.GetAsync(fullCacheKey, cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        if (cached is not null && cached.ExpiresAt > now)
        {
            return CreateResponse(cached.Content, isFromCache: true, isStale: false);
        }

        await _rateLimiter.AcquireAsync(providerKey, cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(cached?.ETag) && EntityTagHeaderValue.TryParse(cached.ETag, out var etag))
        {
            request.Headers.IfNoneMatch.Add(etag);
        }

        if (cached?.LastModified is not null)
        {
            request.Headers.IfModifiedSince = cached.LastModified;
        }

        configureRequest?.Invoke(request);

        try
        {
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotModified && cached is not null)
            {
                var refreshed = cached with
                {
                    StoredAt = now,
                    ExpiresAt = now + cacheLifetime
                };
                await _cache.SetAsync(fullCacheKey, refreshed, cancellationToken).ConfigureAwait(false);
                return CreateResponse(refreshed.Content, isFromCache: true, isStale: false);
            }

            if (!response.IsSuccessStatusCode)
            {
                if (cached is not null && IsTransient(response.StatusCode))
                {
                    return CreateResponse(cached.Content, isFromCache: true, isStale: true);
                }

                throw CreateHttpException(providerKey, response);
            }

            EnsureJson(response.Content.Headers.ContentType?.MediaType, providerKey);
            var content = await ReadBoundedAsync(response.Content, _maximumResponseBytes, cancellationToken)
                .ConfigureAwait(false);
            using (JsonDocument.Parse(content))
            {
                // Validate before caching. Each caller gets its own JsonDocument below.
            }

            var entry = new MetadataHttpCacheEntry(
                content,
                response.Content.Headers.ContentType?.MediaType,
                response.Headers.ETag?.ToString(),
                response.Content.Headers.LastModified,
                now,
                now + cacheLifetime);
            await _cache.SetAsync(fullCacheKey, entry, cancellationToken).ConfigureAwait(false);
            return CreateResponse(content, isFromCache: false, isStale: false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (cached is not null)
            {
                return CreateResponse(cached.Content, isFromCache: true, isStale: true);
            }

            throw new MetadataProviderException(providerKey, $"{providerKey} request timed out.");
        }
        catch (HttpRequestException) when (cached is not null)
        {
            return CreateResponse(cached.Content, isFromCache: true, isStale: true);
        }
        catch (HttpRequestException exception)
        {
            throw new MetadataProviderException(providerKey, $"{providerKey} request failed.", innerException: exception);
        }
        catch (Exception exception) when (cached is not null &&
                                           exception is JsonException or InvalidDataException)
        {
            return CreateResponse(cached.Content, isFromCache: true, isStale: true);
        }
    }

    private static ProviderJsonResponse CreateResponse(byte[] content, bool isFromCache, bool isStale) =>
        new(JsonDocument.Parse(content), isFromCache, isStale);

    private static string HashCacheKey(string providerKey, string cacheKey)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{providerKey}\u001f{cacheKey}"));
        return $"{providerKey}:{Convert.ToHexString(bytes)}";
    }

    private static void ValidateRemoteUri(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Metadata provider requests must use an absolute HTTPS URI.", nameof(uri));
        }
    }

    private static void EnsureJson(string? mediaType, string providerKey)
    {
        if (mediaType is null ||
            !(mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
              mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase)))
        {
            throw new MetadataProviderException(providerKey, "Provider returned a non-JSON response.");
        }
    }

    private static bool IsTransient(HttpStatusCode statusCode) =>
        statusCode == HttpStatusCode.RequestTimeout ||
        statusCode == HttpStatusCode.TooManyRequests ||
        (int)statusCode >= 500;

    private static MetadataProviderException CreateHttpException(string providerKey, HttpResponseMessage response)
    {
        TimeSpan? retryAfter = response.Headers.RetryAfter?.Delta;
        if (retryAfter is null && response.Headers.RetryAfter?.Date is { } retryDate)
        {
            retryAfter = retryDate - DateTimeOffset.UtcNow;
        }

        return new MetadataProviderException(
            providerKey,
            $"{providerKey} returned HTTP {(int)response.StatusCode}.",
            (int)response.StatusCode,
            retryAfter);
    }

    private static async Task<byte[]> ReadBoundedAsync(
        HttpContent content,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is > 0 && content.Headers.ContentLength > maximumBytes)
        {
            throw new InvalidDataException($"Provider response exceeded the {maximumBytes}-byte limit.");
        }

        await using var source = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var destination = new MemoryStream(Math.Min(maximumBytes, 64 * 1024));
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (destination.Length + read > maximumBytes)
            {
                throw new InvalidDataException($"Provider response exceeded the {maximumBytes}-byte limit.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return destination.ToArray();
    }
}
