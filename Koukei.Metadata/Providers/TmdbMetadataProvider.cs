using System.Net.Http.Headers;
using System.Text.Json;
using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Providers;

public sealed record TmdbProviderOptions(
    Uri? ApiBaseUri = null,
    Uri? ImageBaseUri = null,
    TimeSpan? CacheLifetime = null)
{
    public Uri EffectiveApiBaseUri => ApiBaseUri ?? new Uri("https://api.themoviedb.org/3/");

    public Uri EffectiveImageBaseUri => ImageBaseUri ?? new Uri("https://image.tmdb.org/t/p/original/");

    public TimeSpan EffectiveCacheLifetime => CacheLifetime ?? TimeSpan.FromDays(3);
}

public sealed partial class TmdbMetadataProvider :
    ICreditMetadataProvider,
    IMetadataSearchProvider,
    IMetadataFetchProvider,
    IMetadataImageProvider,
    IMetadataStructureProvider
{
    public const string ProviderKey = "tmdb";

    private static readonly IReadOnlySet<MetadataMediaKind> MediaKinds = new HashSet<MetadataMediaKind>
    {
        MetadataMediaKind.Movie,
        MetadataMediaKind.MovieSeries,
        MetadataMediaKind.TvSeries,
        MetadataMediaKind.TvSeason,
        MetadataMediaKind.TvEpisode
    };

    private readonly ProviderJsonClient _client;
    private readonly IMetadataCredentialProvider _credentials;
    private readonly TmdbProviderOptions _options;

    public TmdbMetadataProvider(
        ProviderJsonClient client,
        IMetadataCredentialProvider credentials,
        TmdbProviderOptions? options = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _options = options ?? new TmdbProviderOptions();
        ValidateUri(_options.EffectiveApiBaseUri, nameof(options));
        ValidateUri(_options.EffectiveImageBaseUri, nameof(options));
    }

    public string Key => ProviderKey;

    public string DisplayName => "The Movie Database";

    public MetadataProviderCapabilities Capabilities =>
        MetadataProviderCapabilities.Search |
        MetadataProviderCapabilities.Fetch |
        MetadataProviderCapabilities.Images |
        MetadataProviderCapabilities.StructureCandidates;

    public IReadOnlySet<MetadataMediaKind> SupportedMediaKinds => MediaKinds;

    public async ValueTask<MetadataProviderResult<IReadOnlyList<MetadataCandidate>>> SearchAsync(
        MetadataSearchRequest request,
        CancellationToken cancellationToken = default)
    {
        EnsureSupported(request.MediaKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Query);
        var token = await RequireTokenAsync(cancellationToken).ConfigureAwait(false);

        if (request.MediaKind is MetadataMediaKind.TvSeason or MetadataMediaKind.TvEpisode)
        {
            var path = BuildHierarchyPath(request.MediaKind, request.Hierarchy);
            var response = await GetAsync(path, $"search:{path}:{request.Language}", token,
                Query(("language", request.Language)), cancellationToken).ConfigureAwait(false);
            using (response.Document)
            {
                var candidate = ParseCandidate(response.Document.RootElement, request.MediaKind, request.Hierarchy, 1);
                IReadOnlyList<MetadataCandidate> items = candidate is null ? [] : [candidate];
                return new MetadataProviderResult<IReadOnlyList<MetadataCandidate>>(
                    items,
                    response.IsFromCache,
                    response.IsStale);
            }
        }

        var resource = request.MediaKind switch
        {
            MetadataMediaKind.TvSeries => "tv",
            MetadataMediaKind.MovieSeries => "collection",
            _ => "movie"
        };
        var query = Query(
            ("query", request.Query),
            ("language", request.Language),
            ("region", request.Region),
            (resource == "movie" ? "year" : resource == "tv" ? "first_air_date_year" : "unused", resource == "collection" ? null : request.Year?.ToString()),
            ("include_adult", "false"),
            ("page", "1"));
        var cacheKey = $"search:{resource}:{request.Query}:{request.Year}:{request.Language}:{request.Region}";
        var result = await GetAsync($"search/{resource}", cacheKey, token, query, cancellationToken)
            .ConfigureAwait(false);
        using (result.Document)
        {
            var candidates = result.Document.RootElement.Array("results")
                .Take(Math.Clamp(request.Limit, 1, 100))
                .Select((element, index) => ParseCandidate(element, request.MediaKind, request.Hierarchy, 1d / (index + 1)))
                .Where(candidate => candidate is not null)
                .Cast<MetadataCandidate>()
                .ToArray();
            return new MetadataProviderResult<IReadOnlyList<MetadataCandidate>>(
                candidates,
                result.IsFromCache,
                result.IsStale);
        }
    }

    public async ValueTask<MetadataProviderResult<MetadataDocument>> FetchAsync(
        MetadataFetchRequest request,
        CancellationToken cancellationToken = default)
    {
        EnsureSupported(request.MediaKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ProviderItemId);
        var token = await RequireTokenAsync(cancellationToken).ConfigureAwait(false);
        var path = request.MediaKind switch
        {
            MetadataMediaKind.Movie or MetadataMediaKind.MusicVideo =>
                $"movie/{Uri.EscapeDataString(request.ProviderItemId)}",
            MetadataMediaKind.MovieSeries => $"collection/{Uri.EscapeDataString(request.ProviderItemId)}",
            MetadataMediaKind.TvSeries => $"tv/{Uri.EscapeDataString(request.ProviderItemId)}",
            MetadataMediaKind.TvSeason or MetadataMediaKind.TvEpisode =>
                BuildHierarchyPath(request.MediaKind, request.Hierarchy),
            _ => throw new NotSupportedException()
        };
        var query = Query(
            ("language", request.Language),
            ("region", request.Region),
            ("append_to_response", request.MediaKind switch
            {
                MetadataMediaKind.Movie or MetadataMediaKind.MusicVideo => "credits,external_ids,release_dates",
                MetadataMediaKind.TvSeries => "credits,external_ids,content_ratings",
                MetadataMediaKind.TvSeason or MetadataMediaKind.TvEpisode => "external_ids",
                _ => null
            }));
        var response = await GetAsync(path, $"fetch:{path}:{request.Language}:{request.Region}", token, query, cancellationToken)
            .ConfigureAwait(false);
        using (response.Document)
        {
            var document = ParseDocument(
                response.Document.RootElement,
                request.MediaKind,
                request.ProviderItemId,
                request.Region);
            return new MetadataProviderResult<MetadataDocument>(document, response.IsFromCache, response.IsStale);
        }
    }

    public async ValueTask<MetadataProviderResult<IReadOnlyList<MetadataImageCandidate>>> GetImagesAsync(
        MetadataImageRequest request,
        CancellationToken cancellationToken = default)
    {
        EnsureSupported(request.MediaKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ProviderItemId);
        var token = await RequireTokenAsync(cancellationToken).ConfigureAwait(false);
        var path = request.MediaKind switch
        {
            MetadataMediaKind.Movie or MetadataMediaKind.MusicVideo =>
                $"movie/{Uri.EscapeDataString(request.ProviderItemId)}/images",
            MetadataMediaKind.MovieSeries => $"collection/{Uri.EscapeDataString(request.ProviderItemId)}/images",
            MetadataMediaKind.TvSeries => $"tv/{Uri.EscapeDataString(request.ProviderItemId)}/images",
            MetadataMediaKind.TvSeason or MetadataMediaKind.TvEpisode =>
                $"{BuildHierarchyPath(request.MediaKind, request.Hierarchy)}/images",
            _ => throw new NotSupportedException()
        };
        var response = await GetAsync(path, $"images:{path}:{request.Language}", token,
            Query(("include_image_language", JoinImageLanguages(request.Language))), cancellationToken)
            .ConfigureAwait(false);
        using (response.Document)
        {
            var root = response.Document.RootElement;
            var images = new List<MetadataImageCandidate>();
            AddImages(root.Array("posters"), MetadataImageType.Primary, images);
            AddImages(root.Array("backdrops"), MetadataImageType.Backdrop, images);
            AddImages(root.Array("logos"), MetadataImageType.Logo, images);
            return new MetadataProviderResult<IReadOnlyList<MetadataImageCandidate>>(
                images,
                response.IsFromCache,
                response.IsStale);
        }
    }

    public async ValueTask<MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>> GetStructureCandidatesAsync(
        MetadataStructureLookup lookup,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        EnsureSupported(lookup.MediaKind);
        var token = await RequireTokenAsync(cancellationToken).ConfigureAwait(false);

        if (lookup.MediaKind == MetadataMediaKind.Movie &&
            GetExternalId(lookup.ExternalIds, ProviderKey) is { Length: > 0 } movieId)
        {
            var path = $"movie/{Uri.EscapeDataString(movieId)}";
            var response = await GetAsync(
                path,
                $"structure:{path}:{lookup.Language}",
                token,
                Query(("language", lookup.Language)),
                cancellationToken).ConfigureAwait(false);
            using (response.Document)
            {
                var collection = response.Document.RootElement.Object("belongs_to_collection");
                var collectionId = collection?.Integer("id")?.ToString();
                var name = collection?.String("name");
                IReadOnlyList<MetadataStructureCandidate> candidates =
                    string.IsNullOrWhiteSpace(collectionId) || string.IsNullOrWhiteSpace(name)
                        ? []
                        :
                        [
                            new MetadataStructureCandidate(
                                Key,
                                collectionId,
                                MetadataStructureKind.MovieSeries,
                                name,
                                Confidence: 1,
                                IsExactIdentifierMatch: true,
                                Evidence:
                                [
                                    new MetadataStructureEvidence(
                                        MetadataStructureEvidenceKind.ProviderHierarchy,
                                        "TMDb identifies this movie as a member of a collection.",
                                        movieId)
                                ])
                        ];
                return new MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>(
                    candidates,
                    response.IsFromCache,
                    response.IsStale);
            }
        }

        if (lookup.MediaKind == MetadataMediaKind.TvEpisode)
        {
            var seriesId = GetExternalId(lookup.Hierarchy?.ParentExternalIds, ProviderKey);
            if (!string.IsNullOrWhiteSpace(seriesId))
            {
                var seriesName = First(lookup.Hierarchy?.ParentName, lookup.StructureName, "TV Series");
                var candidates = new List<MetadataStructureCandidate>
                {
                    new(
                        Key,
                        seriesId,
                        MetadataStructureKind.TvSeries,
                        seriesName!,
                        Confidence: 1,
                        IsExactIdentifierMatch: true,
                        Evidence:
                        [
                            new MetadataStructureEvidence(
                                MetadataStructureEvidenceKind.ProviderHierarchy,
                                "The episode hierarchy contains an exact TMDb series identifier.",
                                seriesId)
                        ])
                };

                if (lookup.Hierarchy?.SeasonNumber is { } seasonNumber)
                {
                    var path = $"tv/{Uri.EscapeDataString(seriesId)}/season/{seasonNumber}";
                    var response = await GetAsync(
                        path,
                        $"structure:{path}:{lookup.Language}",
                        token,
                        Query(("language", lookup.Language)),
                        cancellationToken).ConfigureAwait(false);
                    using (response.Document)
                    {
                        var root = response.Document.RootElement;
                        var seasonId = root.Integer("id")?.ToString() ?? $"{seriesId}:season:{seasonNumber}";
                        candidates.Add(new MetadataStructureCandidate(
                            Key,
                            seasonId,
                            MetadataStructureKind.TvSeason,
                            First(root.String("name"), $"Season {seasonNumber}")!,
                            ParentProviderItemId: seriesId,
                            IndexNumber: seasonNumber,
                            Confidence: 1,
                            IsExactIdentifierMatch: true,
                            Evidence:
                            [
                                new MetadataStructureEvidence(
                                    MetadataStructureEvidenceKind.ProviderHierarchy,
                                    "TMDb confirms the season within the identified series.",
                                    seasonNumber.ToString())
                            ]));
                        return new MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>(
                            candidates,
                            response.IsFromCache,
                            response.IsStale);
                    }
                }

                return new MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>(candidates);
            }
        }

        var query = First(lookup.StructureName, lookup.Name);
        var targetKind = lookup.MediaKind switch
        {
            MetadataMediaKind.Movie => MetadataMediaKind.MovieSeries,
            MetadataMediaKind.TvEpisode => MetadataMediaKind.TvSeries,
            _ => MetadataMediaKind.Unknown
        };
        if (targetKind == MetadataMediaKind.Unknown || string.IsNullOrWhiteSpace(query))
        {
            return new MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>([]);
        }

        var searched = await SearchAsync(
            new MetadataSearchRequest(
                targetKind,
                query,
                lookup.ProductionYear,
                lookup.Language,
                lookup.Region,
                Limit: Math.Clamp(lookup.Limit, 1, 20)),
            cancellationToken).ConfigureAwait(false);
        var structureKind = targetKind == MetadataMediaKind.MovieSeries
            ? MetadataStructureKind.MovieSeries
            : MetadataStructureKind.TvSeries;
        var mapped = searched.Value?.Select(candidate => new MetadataStructureCandidate(
            Key,
            candidate.ProviderItemId,
            structureKind,
            candidate.Title,
            Confidence: Math.Clamp(0.45 + candidate.ProviderScore * 0.25, 0, 0.7),
            Evidence:
            [
                new MetadataStructureEvidence(
                    MetadataStructureEvidenceKind.ProviderSearch,
                    "TMDb returned a possible parent structure for the supplied title.",
                    query)
            ])).ToArray() ?? [];
        return new MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>(
            mapped,
            searched.IsFromCache,
            searched.IsStale,
            searched.Warning);
    }

    private MetadataDocument ParseDocument(
        JsonElement root,
        MetadataMediaKind kind,
        string requestedId,
        string? region)
    {
        var id = root.Integer("id")?.ToString() ?? requestedId;
        var source = new MetadataSource(MetadataSourceKind.RemoteProvider, Key, id, DateTimeOffset.UtcNow);
        var fields = new Dictionary<MetadataField, MetadataValue>();
        Add(fields, MetadataField.Name, First(root.String("title"), root.String("name")));
        Add(fields, MetadataField.OriginalTitle, First(root.String("original_title"), root.String("original_name")));
        Add(fields, MetadataField.Overview, root.String("overview"));
        Add(fields, MetadataField.Tagline, root.String("tagline"));
        Add(fields, MetadataField.OfficialRating, ResolveOfficialRating(root, kind, region));
        Add(fields, MetadataField.Status, root.String("status"));
        var date = FirstDate(root.Date("release_date"), root.Date("first_air_date"), root.Date("air_date"));
        if (date is not null)
        {
            fields[MetadataField.ProductionYear] = MetadataValue.Provided(date.Value.Year);
            fields[kind is MetadataMediaKind.Movie or MetadataMediaKind.TvEpisode
                ? MetadataField.PremiereDate
                : MetadataField.ReleaseDate] = MetadataValue.Provided(date.Value);
        }

        var runtime = root.Integer("runtime");
        if (runtime is not null)
        {
            fields[MetadataField.Runtime] = MetadataValue.Provided(TimeSpan.FromMinutes(runtime.Value));
        }

        Add(fields, MetadataField.CommunityRating, root.Double("vote_average"));
        Add(fields, MetadataField.SeasonNumber, root.Integer("season_number"));
        Add(fields, MetadataField.EpisodeNumber, root.Integer("episode_number"));
        AddStringList(fields, MetadataField.Genres, root.Array("genres").Select(item => item.String("name")));
        var studios = root.Array("production_companies").Where(item => !string.IsNullOrWhiteSpace(item.String("name")) && item.Integer("id") is > 0)
            .Select(item => new MetadataStudio(item.String("name")!, ProviderKey: "tmdb", ResourceType: "company", ExternalId: item.Integer("id")!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        if (studios.Length > 0) fields[MetadataField.Studios] = MetadataValue.Provided(studios);

        var people = new List<MetadataPerson>();
        var credits = root.Object("credits");
        if (credits is not null)
        {
            people.AddRange(credits.Value.Array("cast").Take(100).Select((person, index) =>
                new MetadataPerson(
                    person.String("name") ?? string.Empty,
                    MetadataPersonKind.Actor,
                    person.String("character"),
                    index,
                    ProviderId(person.Integer("id"))))
                .Where(person => person.Name.Length > 0));
            people.AddRange(credits.Value.Array("crew").Take(100).Select(person =>
                new MetadataPerson(
                    person.String("name") ?? string.Empty,
                    MapCrewKind(person.String("job")),
                    person.String("job"),
                    ProviderIds: ProviderId(person.Integer("id"))))
                .Where(person => person.Name.Length > 0));
        }

        if (people.Count > 0)
        {
            fields[MetadataField.People] = MetadataValue.Provided(people);
        }

        var externalIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Key] = id };
        var external = root.Object("external_ids");
        var imdbId = First(root.String("imdb_id"), external?.String("imdb_id"));
        if (!string.IsNullOrWhiteSpace(imdbId))
        {
            externalIds["imdb"] = imdbId;
        }

        return new MetadataDocument(kind, source, fields, externalIds);
    }

    /// <summary>
    /// TMDb gives different content classifications for each region. Prefer the
    /// media-library region, then US, then the first non-empty classification.
    /// </summary>
    private static string? ResolveOfficialRating(JsonElement root, MetadataMediaKind kind, string? region)
    {
        var preferredRegions = new[] { NormalizeRegion(region), "US" }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Cast<string>()
            .ToArray();
        var results = kind is MetadataMediaKind.Movie or MetadataMediaKind.MusicVideo
            ? root.Object("release_dates")?.Array("results") ?? []
            : kind == MetadataMediaKind.TvSeries
                ? root.Object("content_ratings")?.Array("results") ?? []
                : [];
        foreach (var preferred in preferredRegions)
        {
            var rating = results
                .Where(result => string.Equals(result.String("iso_3166_1"), preferred, StringComparison.OrdinalIgnoreCase))
                .Select(result => ReadRating(result, kind))
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
            if (!string.IsNullOrWhiteSpace(rating))
            {
                return rating;
            }
        }

        return results.Select(result => ReadRating(result, kind))
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
    }

    private static string? ReadRating(JsonElement result, MetadataMediaKind kind) =>
        kind is MetadataMediaKind.Movie or MetadataMediaKind.MusicVideo
            ? result.Array("release_dates")
                .Select(release => release.String("certification"))
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim()
            : result.String("rating")?.Trim();

    private static string? NormalizeRegion(string? region)
    {
        if (string.IsNullOrWhiteSpace(region))
        {
            return null;
        }

        var segments = region.Trim().Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var value = segments.LastOrDefault() ?? region.Trim();
        return value.Length == 2 ? value.ToUpperInvariant() : null;
    }

    private MetadataCandidate? ParseCandidate(
        JsonElement element,
        MetadataMediaKind kind,
        MetadataHierarchyContext? hierarchy,
        double providerScore)
    {
        var id = element.Integer("id")?.ToString();
        var title = First(element.String("title"), element.String("name"));
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var original = First(element.String("original_title"), element.String("original_name"));
        var date = FirstDate(element.Date("release_date"), element.Date("first_air_date"), element.Date("air_date"));
        return new MetadataCandidate(
            Key,
            id,
            kind,
            title,
            original,
            date?.Year,
            element.String("overview"),
            ImageUri(element.String("poster_path") ?? element.String("still_path")),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Key] = id },
            hierarchy,
            providerScore);
    }

    private async ValueTask<ProviderJsonResponse> GetAsync(
        string path,
        string cacheKey,
        string token,
        IEnumerable<KeyValuePair<string, string?>> query,
        CancellationToken cancellationToken)
    {
        var uri = ProviderJsonHelpers.BuildUri(_options.EffectiveApiBaseUri, path, query);
        return await _client.GetAsync(
            Key,
            uri,
            cacheKey,
            _options.EffectiveCacheLifetime,
            request => request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token),
            cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<string> RequireTokenAsync(CancellationToken cancellationToken)
    {
        var value = await _credentials.GetCredentialAsync(Key, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(value)
            ? throw new MetadataProviderException(Key, "TMDb access token is not configured.")
            : value;
    }

    private void AddImages(
        IEnumerable<JsonElement> source,
        MetadataImageType type,
        ICollection<MetadataImageCandidate> target)
    {
        foreach (var image in source)
        {
            var uri = ImageUri(image.String("file_path"));
            if (uri is null)
            {
                continue;
            }

            target.Add(new MetadataImageCandidate(
                type,
                uri,
                Key,
                image.String("iso_639_1"),
                image.Integer("width"),
                image.Integer("height"),
                image.Double("vote_average")));
        }
    }

    private Uri? ImageUri(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        return new Uri(_options.EffectiveImageBaseUri, path.TrimStart('/'));
    }

    private static string BuildHierarchyPath(
        MetadataMediaKind kind,
        MetadataHierarchyContext? hierarchy)
    {
        var seriesId = GetExternalId(hierarchy?.ParentExternalIds, ProviderKey);
        if (string.IsNullOrWhiteSpace(seriesId) || hierarchy?.SeasonNumber is null)
        {
            throw new ArgumentException("TMDb season and episode lookups require a parent TMDb ID and season number.");
        }

        var path = $"tv/{Uri.EscapeDataString(seriesId)}/season/{hierarchy.SeasonNumber.Value}";
        if (kind == MetadataMediaKind.TvEpisode)
        {
            if (hierarchy.EpisodeNumber is null)
            {
                throw new ArgumentException("TMDb episode lookups require an episode number.");
            }

            path += $"/episode/{hierarchy.EpisodeNumber.Value}";
        }

        return path;
    }

    private static string? GetExternalId(IReadOnlyDictionary<string, string>? ids, string key) =>
        ids?.FirstOrDefault(entry => entry.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;

    private static IEnumerable<KeyValuePair<string, string?>> Query(params (string Key, string? Value)[] items) =>
        items.Select(item => new KeyValuePair<string, string?>(item.Key, item.Value));

    private static string JoinImageLanguages(string? language)
    {
        var neutral = language?.Split('-', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.IsNullOrWhiteSpace(neutral) ? "null" : $"{neutral},null";
    }

    private static string? First(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static DateOnly? FirstDate(params DateOnly?[] values) =>
        values.FirstOrDefault(value => value.HasValue);

    private static void Add(Dictionary<MetadataField, MetadataValue> fields, MetadataField field, object? value)
    {
        if (value is string text && string.IsNullOrWhiteSpace(text) || value is null)
        {
            return;
        }

        fields[field] = MetadataValue.Provided(value);
    }

    private static void AddStringList(
        IDictionary<MetadataField, MetadataValue> fields,
        MetadataField field,
        IEnumerable<string?> values)
    {
        var result = values.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!.Trim()).Distinct().ToArray();
        if (result.Length > 0)
        {
            fields[field] = MetadataValue.Provided(result);
        }
    }

    private static MetadataPersonKind MapCrewKind(string? job) => job?.ToLowerInvariant() switch
    {
        "director" => MetadataPersonKind.Director,
        "writer" or "screenplay" or "story" or "teleplay" => MetadataPersonKind.Writer,
        "producer" or "executive producer" => MetadataPersonKind.Producer,
        "composer" or "original music composer" => MetadataPersonKind.Composer,
        "editor" => MetadataPersonKind.Editor,
        "lyricist" => MetadataPersonKind.Lyricist,
        "conductor" => MetadataPersonKind.Conductor,
        _ => MetadataPersonKind.Other
    };

    private static IReadOnlyDictionary<string, string>? ProviderId(int? id) => id is null
        ? null
        : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [ProviderKey] = id.Value.ToString() };

    private void EnsureSupported(MetadataMediaKind mediaKind)
    {
        if (!SupportedMediaKinds.Contains(mediaKind))
        {
            throw new NotSupportedException($"{DisplayName} does not support {mediaKind}.");
        }
    }

    private static void ValidateUri(Uri uri, string parameterName)
    {
        if (!uri.IsAbsoluteUri || !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("TMDb endpoints must use HTTPS.", parameterName);
        }
    }
}

