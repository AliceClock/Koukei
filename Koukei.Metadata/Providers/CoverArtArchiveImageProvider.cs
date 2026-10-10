using System.Text.Json;
using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Providers;

public sealed record CoverArtArchiveOptions(
    Uri? ApiBaseUri = null,
    TimeSpan? CacheLifetime = null)
{
    public Uri EffectiveApiBaseUri => ApiBaseUri ?? new Uri("https://coverartarchive.org/");

    public TimeSpan EffectiveCacheLifetime => CacheLifetime ?? TimeSpan.FromDays(30);
}

public sealed class CoverArtArchiveImageProvider : IMetadataImageProvider
{
    public const string ProviderKey = "coverartarchive";

    private static readonly IReadOnlySet<MetadataMediaKind> MediaKinds = new HashSet<MetadataMediaKind>
    {
        MetadataMediaKind.MusicAlbum,
        MetadataMediaKind.MusicTrack
    };

    private readonly ProviderJsonClient _client;
    private readonly CoverArtArchiveOptions _options;

    public CoverArtArchiveImageProvider(ProviderJsonClient client, CoverArtArchiveOptions? options = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _options = options ?? new CoverArtArchiveOptions();
        if (!_options.EffectiveApiBaseUri.IsAbsoluteUri ||
            !_options.EffectiveApiBaseUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Cover Art Archive endpoint must use HTTPS.", nameof(options));
        }
    }

    public string Key => ProviderKey;

    public string DisplayName => "Cover Art Archive";

    public MetadataProviderCapabilities Capabilities => MetadataProviderCapabilities.Images;

    public IReadOnlySet<MetadataMediaKind> SupportedMediaKinds => MediaKinds;

    public async ValueTask<MetadataProviderResult<IReadOnlyList<MetadataImageCandidate>>> GetImagesAsync(
        MetadataImageRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!SupportedMediaKinds.Contains(request.MediaKind))
        {
            throw new NotSupportedException($"{DisplayName} does not support {request.MediaKind}.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.ProviderItemId);
        var releaseGroupId = request.MediaKind == MetadataMediaKind.MusicTrack
            ? GetParentReleaseGroupId(request.Hierarchy)
            : request.ProviderItemId;
        var path = $"release-group/{Uri.EscapeDataString(releaseGroupId)}";
        var uri = ProviderJsonHelpers.BuildUri(_options.EffectiveApiBaseUri, path);
        var response = await _client.GetAsync(
            Key,
            uri,
            $"release-group:{releaseGroupId}",
            _options.EffectiveCacheLifetime,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        using (response.Document)
        {
            var images = response.Document.RootElement.Array("images")
                .Select(ParseImage)
                .Where(image => image is not null)
                .Cast<MetadataImageCandidate>()
                .ToArray();
            return new MetadataProviderResult<IReadOnlyList<MetadataImageCandidate>>(
                images,
                response.IsFromCache,
                response.IsStale);
        }
    }

    private static string GetParentReleaseGroupId(MetadataHierarchyContext? hierarchy)
    {
        var id = hierarchy?.ParentExternalIds?
            .FirstOrDefault(entry => entry.Key.Equals(MusicBrainzMetadataProvider.ProviderKey, StringComparison.OrdinalIgnoreCase))
            .Value;
        return string.IsNullOrWhiteSpace(id)
            ? throw new ArgumentException("Track cover art requires the parent album MusicBrainz release-group ID.")
            : id;
    }

    private static MetadataImageCandidate? ParseImage(JsonElement image)
    {
        var uri = SafeImageUri(image.String("image"));
        if (uri is null)
        {
            return null;
        }

        var front = image.TryGetProperty("front", out var frontValue) && frontValue.ValueKind == JsonValueKind.True;
        var type = front ? MetadataImageType.Primary : MetadataImageType.Backdrop;
        return new MetadataImageCandidate(type, uri, ProviderKey, Score: front ? 1 : 0.5);
    }

    private static Uri? SafeImageUri(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var trustedHost = uri.Host.Equals("coverartarchive.org", StringComparison.OrdinalIgnoreCase) ||
                          uri.Host.EndsWith(".coverartarchive.org", StringComparison.OrdinalIgnoreCase) ||
                          uri.Host.Equals("archive.org", StringComparison.OrdinalIgnoreCase) ||
                          uri.Host.EndsWith(".archive.org", StringComparison.OrdinalIgnoreCase);
        if (!trustedHost)
        {
            return null;
        }

        if (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            (uri.Host.Equals("coverartarchive.org", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".archive.org", StringComparison.OrdinalIgnoreCase)))
        {
            uri = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
        }

        return uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? uri : null;
    }
}
