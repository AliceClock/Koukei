using System.Text;
using Koukei.Data.Dtos;
using Koukei.Data.Services;
using Koukei.Metadata.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Services;

/// <summary>
/// Bridges the provider HTTP cache to the durable Data store. The adapter is a
/// singleton, but every operation creates a short-lived scope so DbContext
/// instances never escape their intended lifetime.
/// </summary>
internal sealed class DataMetadataHttpCache(IServiceScopeFactory scopeFactory) : IMetadataHttpCache
{
    private const string NeutralCulture = "neutral";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public async ValueTask<MetadataHttpCacheEntry?> GetAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        var (providerKey, requestKey) = ParseKey(key);
        await using var scope = scopeFactory.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<MetadataStore>();
        var cached = await store.GetProviderCacheAsync(
            providerKey,
            requestKey,
            NeutralCulture,
            allowExpired: true,
            cancellationToken).ConfigureAwait(false);
        if (cached is null)
        {
            return null;
        }

        return new MetadataHttpCacheEntry(
            StrictUtf8.GetBytes(cached.PayloadJson),
            "application/json",
            cached.ETag,
            cached.ResponseLastModified,
            cached.DateModified ?? DateTimeOffset.MinValue,
            cached.ExpiresAt);
    }

    public async ValueTask SetAsync(
        string key,
        MetadataHttpCacheEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var (providerKey, requestKey) = ParseKey(key);
        var payload = StrictUtf8.GetString(entry.Content);
        await using var scope = scopeFactory.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<MetadataStore>();
        await store.PutProviderCacheAsync(
            new MetadataProviderCacheValue(
                providerKey,
                requestKey,
                NeutralCulture,
                payload,
                entry.ExpiresAt,
                entry.ETag,
                entry.LastModified,
                DateModified: entry.StoredAt),
            cancellationToken).ConfigureAwait(false);
    }

    private static (string ProviderKey, string RequestKey) ParseKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var separator = key.IndexOf(':');
        if (separator <= 0 || separator == key.Length - 1)
        {
            throw new ArgumentException("A provider-prefixed metadata cache key is required.", nameof(key));
        }

        return (key[..separator].Trim().ToLowerInvariant(), key.Trim());
    }
}
