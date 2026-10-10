using System.Globalization;
using System.Text.Json;
using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Providers;

public sealed record GoogleBooksProviderOptions(
    Uri? ApiBaseUri = null,
    TimeSpan? CacheLifetime = null)
{
    public Uri EffectiveApiBaseUri => ApiBaseUri ?? new Uri("https://www.googleapis.com/books/v1/");

    public TimeSpan EffectiveCacheLifetime => CacheLifetime ?? TimeSpan.FromDays(14);
}

public sealed class GoogleBooksMetadataProvider :
    IMetadataSearchProvider,
    IMetadataFetchProvider,
    IMetadataStructureProvider
{
    public const string ProviderKey = "googlebooks";

    private static readonly IReadOnlySet<MetadataMediaKind> MediaKinds = new HashSet<MetadataMediaKind>
    {
        MetadataMediaKind.AudioBook,
        MetadataMediaKind.AudioBookSeries
    };

    private readonly ProviderJsonClient _client;
    private readonly IMetadataCredentialProvider _credentials;
    private readonly GoogleBooksProviderOptions _options;

    public GoogleBooksMetadataProvider(
        ProviderJsonClient client,
        IMetadataCredentialProvider? credentials = null,
        GoogleBooksProviderOptions? options = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _credentials = credentials ?? NullMetadataCredentialProvider.Instance;
        _options = options ?? new GoogleBooksProviderOptions();
        if (!_options.EffectiveApiBaseUri.IsAbsoluteUri ||
            !_options.EffectiveApiBaseUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Google Books endpoint must use HTTPS.", nameof(options));
        }
    }

    public string Key => ProviderKey;

    public string DisplayName => "Google Books";

    public MetadataProviderCapabilities Capabilities =>
        MetadataProviderCapabilities.Search |
        MetadataProviderCapabilities.Fetch |
        MetadataProviderCapabilities.StructureCandidates;

    public IReadOnlySet<MetadataMediaKind> SupportedMediaKinds => MediaKinds;

    public async ValueTask<MetadataProviderResult<IReadOnlyList<MetadataCandidate>>> SearchAsync(
        MetadataSearchRequest request,
        CancellationToken cancellationToken = default)
    {
        EnsureSupported(request.MediaKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Query);
        var limit = Math.Clamp(request.Limit, 1, 40);
        var apiKey = await _credentials.GetCredentialAsync(Key, cancellationToken).ConfigureAwait(false);
        var queryText = $"intitle:{Bound(request.Query)}";
        var query = Query(
            ("q", queryText),
            ("maxResults", limit.ToString(CultureInfo.InvariantCulture)),
            ("printType", "books"),
            ("langRestrict", NeutralLanguage(request.Language)),
            ("key", apiKey));
        var response = await GetAsync(
            "volumes",
            $"search:{request.Query}:{request.Language}:{limit}",
            query,
            cancellationToken).ConfigureAwait(false);
        using (response.Document)
        {
            var candidates = response.Document.RootElement.Array("items")
                .Select((element, index) => ParseCandidate(element, request.MediaKind, request.Hierarchy, 1d / (index + 1)))
                .Where(candidate => candidate is not null)
                .Cast<MetadataCandidate>()
                .ToArray();
            return new MetadataProviderResult<IReadOnlyList<MetadataCandidate>>(
                candidates,
                response.IsFromCache,
                response.IsStale);
        }
    }

    public async ValueTask<MetadataProviderResult<MetadataDocument>> FetchAsync(
        MetadataFetchRequest request,
        CancellationToken cancellationToken = default)
    {
        EnsureSupported(request.MediaKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ProviderItemId);
        var apiKey = await _credentials.GetCredentialAsync(Key, cancellationToken).ConfigureAwait(false);
        var path = $"volumes/{Uri.EscapeDataString(request.ProviderItemId)}";
        var response = await GetAsync(
            path,
            $"fetch:{request.ProviderItemId}",
            Query(("key", apiKey)),
            cancellationToken).ConfigureAwait(false);
        using (response.Document)
        {
            var document = ParseDocument(response.Document.RootElement, request.MediaKind, request.ProviderItemId);
            return new MetadataProviderResult<MetadataDocument>(document, response.IsFromCache, response.IsStale);
        }
    }

    public async ValueTask<MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>> GetStructureCandidatesAsync(
        MetadataStructureLookup lookup,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        EnsureSupported(lookup.MediaKind);
        if (lookup.MediaKind != MetadataMediaKind.AudioBook)
        {
            return new MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>([]);
        }

        var volumeId = lookup.ExternalIds?
            .FirstOrDefault(entry => entry.Key.Equals(ProviderKey, StringComparison.OrdinalIgnoreCase)).Value;
        if (string.IsNullOrWhiteSpace(volumeId))
        {
            return new MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>([]);
        }

        var apiKey = await _credentials.GetCredentialAsync(Key, cancellationToken).ConfigureAwait(false);
        var path = $"volumes/{Uri.EscapeDataString(volumeId)}";
        var response = await GetAsync(
            path,
            $"structure:{volumeId}",
            Query(("key", apiKey)),
            cancellationToken).ConfigureAwait(false);
        using (response.Document)
        {
            var root = response.Document.RootElement;
            var info = root.Object("volumeInfo");
            var series = info?.Object("seriesInfo") ?? root.Object("seriesInfo");
            JsonElement? volumeSeries = null;
            if (series is { } seriesValue)
            {
                foreach (var entry in seriesValue.Array("volumeSeries"))
                {
                    if (entry.ValueKind == JsonValueKind.Object)
                    {
                        volumeSeries = entry;
                        break;
                    }
                }
            }
            var seriesId = First(
                series?.String("seriesId"),
                volumeSeries?.String("seriesId"));
            var name = First(
                series?.String("seriesName"),
                series?.String("seriesTitle"),
                series?.String("title"),
                series?.String("shortSeriesBookTitle"),
                volumeSeries?.String("seriesName"),
                volumeSeries?.String("seriesTitle"));
            var index = series?.Integer("bookDisplayNumber") ?? volumeSeries?.Integer("orderNumber");
            IReadOnlyList<MetadataStructureCandidate> result =
                string.IsNullOrWhiteSpace(seriesId) || string.IsNullOrWhiteSpace(name)
                    ? []
                    :
                    [
                        new MetadataStructureCandidate(
                            Key,
                            seriesId,
                            MetadataStructureKind.AudioBookSeries,
                            name,
                            IndexNumber: index,
                            Confidence: 1,
                            IsExactIdentifierMatch: true,
                            Evidence:
                            [
                                new MetadataStructureEvidence(
                                    MetadataStructureEvidenceKind.ExplicitSeries,
                                    "Google Books explicitly identifies the volume series.",
                                    seriesId)
                            ])
                    ];
            return new MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>(
                result,
                response.IsFromCache,
                response.IsStale);
        }
    }

    private static string? First(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private MetadataCandidate? ParseCandidate(
        JsonElement element,
        MetadataMediaKind kind,
        MetadataHierarchyContext? hierarchy,
        double providerScore)
    {
        var id = element.String("id");
        var info = element.Object("volumeInfo");
        var title = info?.String("title");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title) || info is null)
        {
            return null;
        }

        var externalIds = ExternalIds(info.Value, id);
        return new MetadataCandidate(
            Key,
            id,
            kind,
            title,
            Year: ParseDate(info.Value.String("publishedDate"))?.Year,
            Overview: info.Value.String("description"),
            ImageUri: ImageUri(info.Value),
            ExternalIds: externalIds,
            Hierarchy: hierarchy,
            ProviderScore: providerScore);
    }

    private MetadataDocument ParseDocument(JsonElement root, MetadataMediaKind kind, string requestedId)
    {
        var id = root.String("id") ?? requestedId;
        var info = root.Object("volumeInfo") ?? throw new MetadataProviderException(Key, "Google Books result has no volumeInfo object.");
        var fields = new Dictionary<MetadataField, MetadataValue>();
        Add(fields, MetadataField.Name, info.String("title"));
        Add(fields, MetadataField.Overview, info.String("description"));
        var language = info.String("language");
        if (!string.IsNullOrWhiteSpace(language))
        {
            fields[MetadataField.SpokenLanguages] = MetadataValue.Provided(new[] { language });
        }
        var date = ParseDate(info.String("publishedDate"));
        if (date is not null)
        {
            fields[MetadataField.ReleaseDate] = MetadataValue.Provided(date.Value);
            fields[MetadataField.ProductionYear] = MetadataValue.Provided(date.Value.Year);
        }

        var categories = info.Array("categories")
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToArray();
        if (categories.Length > 0)
        {
            fields[MetadataField.Genres] = MetadataValue.Provided(categories);
        }

        var publisher = info.String("publisher");
        if (!string.IsNullOrWhiteSpace(publisher))
        {
            fields[MetadataField.Studios] = MetadataValue.Provided(new[] { new MetadataStudio(publisher, NewDraftId: Guid.NewGuid()) });
        }

        var people = info.Array("authors")
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select((item, index) => new MetadataPerson(
                item.GetString() ?? string.Empty,
                MetadataPersonKind.Author,
                SortOrder: index))
            .Where(person => person.Name.Length > 0)
            .ToArray();
        if (people.Length > 0)
        {
            fields[MetadataField.People] = MetadataValue.Provided(people);

        }

        var image = ImageUri(info);
        if (image is not null)
        {
            fields[MetadataField.PrimaryImage] = MetadataValue.Provided(
                new MetadataImageCandidate(MetadataImageType.Primary, image, Key));
        }

        var source = new MetadataSource(MetadataSourceKind.RemoteProvider, Key, id, DateTimeOffset.UtcNow);
        return new MetadataDocument(kind, source, fields, ExternalIds(info, id));
    }

    private async ValueTask<ProviderJsonResponse> GetAsync(
        string path,
        string cacheKey,
        IEnumerable<KeyValuePair<string, string?>> query,
        CancellationToken cancellationToken)
    {
        var uri = ProviderJsonHelpers.BuildUri(_options.EffectiveApiBaseUri, path, query);
        return await _client.GetAsync(
            Key,
            uri,
            cacheKey,
            _options.EffectiveCacheLifetime,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static IReadOnlyDictionary<string, string> ExternalIds(JsonElement info, string id)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [ProviderKey] = id };
        foreach (var identifier in info.Array("industryIdentifiers"))
        {
            var type = identifier.String("type")?.ToLowerInvariant();
            var value = identifier.String("identifier");
            if (!string.IsNullOrWhiteSpace(type) && !string.IsNullOrWhiteSpace(value))
            {
                values[type.Replace('_', '-')] = value;
            }
        }

        return values;
    }

    private static Uri? ImageUri(JsonElement info)
    {
        var images = info.Object("imageLinks");
        var value = images?.String("extraLarge") ?? images?.String("large") ?? images?.String("thumbnail");
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var trustedHost = uri.Host.Equals("google.com", StringComparison.OrdinalIgnoreCase) ||
                          uri.Host.EndsWith(".google.com", StringComparison.OrdinalIgnoreCase) ||
                          uri.Host.Equals("googleusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                          uri.Host.EndsWith(".googleusercontent.com", StringComparison.OrdinalIgnoreCase);
        if (!trustedHost)
        {
            return null;
        }

        if (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            uri.Host.EndsWith("google.com", StringComparison.OrdinalIgnoreCase))
        {
            uri = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
        }

        return uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? uri : null;
    }

    private static DateOnly? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        return int.TryParse(value.AsSpan(0, Math.Min(4, value.Length)), out var year) && year is >= 1 and <= 9999
            ? new DateOnly(year, 1, 1)
            : null;
    }

    private static string Bound(string value) => value.Trim().Length > 300 ? value.Trim()[..300] : value.Trim();

    private static string? NeutralLanguage(string? language) => language?.Split('-', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

    private static void Add(IDictionary<MetadataField, MetadataValue> fields, MetadataField field, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            fields[field] = MetadataValue.Provided(value.Trim());
        }
    }

    private static IEnumerable<KeyValuePair<string, string?>> Query(params (string Key, string? Value)[] items) =>
        items.Select(item => new KeyValuePair<string, string?>(item.Key, item.Value));

    private void EnsureSupported(MetadataMediaKind mediaKind)
    {
        if (!SupportedMediaKinds.Contains(mediaKind))
        {
            throw new NotSupportedException($"{DisplayName} does not support {mediaKind}.");
        }
    }
}

