using System.Globalization;
using System.Text;
using System.Text.Json;
using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Providers;

public sealed record MusicBrainzProviderOptions(
    string UserAgent,
    Uri? ApiBaseUri = null,
    TimeSpan? CacheLifetime = null)
{
    public Uri EffectiveApiBaseUri => ApiBaseUri ?? new Uri("https://musicbrainz.org/ws/2/");

    public TimeSpan EffectiveCacheLifetime => CacheLifetime ?? TimeSpan.FromDays(14);
}

public sealed partial class MusicBrainzMetadataProvider :
    ICreditMetadataProvider,
    IMetadataSearchProvider,
    IMetadataFetchProvider,
    IMetadataStructureProvider
{
    public const string ProviderKey = "musicbrainz";

    private static readonly IReadOnlySet<MetadataMediaKind> MediaKinds = new HashSet<MetadataMediaKind>
    {
        MetadataMediaKind.MusicAlbum,
        MetadataMediaKind.MusicTrack
    };

    private readonly ProviderJsonClient _client;
    private readonly MusicBrainzProviderOptions _options;

    public MusicBrainzMetadataProvider(ProviderJsonClient client, MusicBrainzProviderOptions options)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        ArgumentException.ThrowIfNullOrWhiteSpace(_options.UserAgent);
        if (!_options.EffectiveApiBaseUri.IsAbsoluteUri ||
            !_options.EffectiveApiBaseUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("MusicBrainz endpoint must use HTTPS.", nameof(options));
        }
    }

    public string Key => ProviderKey;

    public string DisplayName => "MusicBrainz";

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
        var resource = request.MediaKind == MetadataMediaKind.MusicAlbum ? "release-group" : "recording";
        var field = request.MediaKind == MetadataMediaKind.MusicAlbum ? "releasegroup" : "recording";
        var luceneQuery = $"{field}:\"{EscapeLucene(request.Query)}\"";
        if (request.Year is not null)
        {
            luceneQuery += $" AND date:{request.Year.Value.ToString(CultureInfo.InvariantCulture)}";
        }

        var limit = Math.Clamp(request.Limit, 1, 100);
        var query = Query(
            ("query", luceneQuery),
            ("fmt", "json"),
            ("limit", limit.ToString(CultureInfo.InvariantCulture)));
        var response = await GetAsync(
            resource,
            $"search:{resource}:{request.Query}:{request.Year}:{limit}",
            query,
            cancellationToken).ConfigureAwait(false);
        using (response.Document)
        {
            var property = request.MediaKind == MetadataMediaKind.MusicAlbum ? "release-groups" : "recordings";
            var candidates = response.Document.RootElement.Array(property)
                .Take(limit)
                .Select(element => ParseCandidate(element, request.MediaKind, request.Hierarchy))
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
        var resource = request.MediaKind == MetadataMediaKind.MusicAlbum ? "release-group" : "recording";
        var includes = request.MediaKind == MetadataMediaKind.MusicAlbum
            ? "artists+genres+releases"
            : "artists+genres+releases+isrcs";
        var path = $"{resource}/{Uri.EscapeDataString(request.ProviderItemId)}";
        var response = await GetAsync(
            path,
            $"fetch:{resource}:{request.ProviderItemId}",
            Query(("fmt", "json"), ("inc", includes)),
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
        if (lookup.MediaKind != MetadataMediaKind.MusicTrack)
        {
            return new MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>([]);
        }

        var releaseGroupId = GetExternalId(lookup.ExternalIds, "musicbrainz-release-group");
        if (!string.IsNullOrWhiteSpace(releaseGroupId))
        {
            var fetched = await FetchAsync(
                new MetadataFetchRequest(
                    MetadataMediaKind.MusicAlbum,
                    releaseGroupId,
                    lookup.Language,
                    lookup.Region),
                cancellationToken).ConfigureAwait(false);
            var name = fetched.Value?[MetadataField.Name].Get<string>() ?? lookup.StructureName;
            var result = string.IsNullOrWhiteSpace(name)
                ? []
                : new[] { ExactAlbum(releaseGroupId, name) };
            return new MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>(
                result,
                fetched.IsFromCache,
                fetched.IsStale,
                fetched.Warning);
        }

        var releaseId = GetExternalId(lookup.ExternalIds, "musicbrainz-release");
        var recordingId = GetExternalId(lookup.ExternalIds, ProviderKey);
        if (!string.IsNullOrWhiteSpace(releaseId) || !string.IsNullOrWhiteSpace(recordingId))
        {
            var resource = !string.IsNullOrWhiteSpace(releaseId) ? "release" : "recording";
            var id = releaseId ?? recordingId!;
            var path = $"{resource}/{Uri.EscapeDataString(id)}";
            var response = await GetAsync(
                path,
                $"structure:{resource}:{id}",
                Query(("fmt", "json"), ("inc", "releases+release-groups")),
                cancellationToken).ConfigureAwait(false);
            using (response.Document)
            {
                var root = response.Document.RootElement;
                var group = root.Object("release-group") ?? root.Array("releases")
                    .Select(value => value.Object("release-group"))
                    .FirstOrDefault(value => value is not null);
                var groupId = group?.String("id");
                var name = group?.String("title");
                IReadOnlyList<MetadataStructureCandidate> result =
                    string.IsNullOrWhiteSpace(groupId) || string.IsNullOrWhiteSpace(name)
                        ? []
                        : [ExactAlbum(groupId, name)];
                return new MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>(
                    result,
                    response.IsFromCache,
                    response.IsStale);
            }
        }

        var query = lookup.StructureName;
        if (string.IsNullOrWhiteSpace(query))
        {
            return new MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>([]);
        }

        var searched = await SearchAsync(
            new MetadataSearchRequest(
                MetadataMediaKind.MusicAlbum,
                query,
                lookup.ProductionYear,
                lookup.Language,
                lookup.Region,
                Limit: Math.Clamp(lookup.Limit, 1, 20)),
            cancellationToken).ConfigureAwait(false);
        var mapped = searched.Value?.Select(candidate => new MetadataStructureCandidate(
            Key,
            candidate.ProviderItemId,
            MetadataStructureKind.MusicAlbum,
            candidate.Title,
            Confidence: Math.Clamp(0.5 + candidate.ProviderScore * 0.45, 0, 0.95),
            Evidence:
            [
                new MetadataStructureEvidence(
                    MetadataStructureEvidenceKind.ProviderSearch,
                    "MusicBrainz matched the embedded album title to a release group.",
                    query)
            ])).ToArray() ?? [];
        return new MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>(
            mapped,
            searched.IsFromCache,
            searched.IsStale,
            searched.Warning);
    }

    private static MetadataStructureCandidate ExactAlbum(string id, string name) => new(
        ProviderKey,
        id,
        MetadataStructureKind.MusicAlbum,
        name,
        Confidence: 1,
        IsExactIdentifierMatch: true,
        Evidence:
        [
            new MetadataStructureEvidence(
                MetadataStructureEvidenceKind.ProviderIdentifier,
                "MusicBrainz links this recording or release to an exact release group.",
                id)
        ]);

    private static string? GetExternalId(IReadOnlyDictionary<string, string>? ids, string key) =>
        ids?.FirstOrDefault(entry => entry.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;

    private MetadataCandidate? ParseCandidate(
        JsonElement element,
        MetadataMediaKind kind,
        MetadataHierarchyContext? hierarchy)
    {
        var id = element.String("id");
        var title = element.String("title");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var date = FirstDate(element.String("first-release-date"), element.Array("releases").Select(item => item.String("date")));
        var artist = ArtistCredit(element);
        var overview = string.IsNullOrWhiteSpace(artist) ? null : $"{title} — {artist}";
        return new MetadataCandidate(
            Key,
            id,
            kind,
            title,
            Year: Year(date),
            Overview: overview,
            ExternalIds: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Key] = id },
            Hierarchy: hierarchy,
            ProviderScore: Math.Clamp((element.Integer("score") ?? 0) / 100d, 0, 1));
    }

    private MetadataDocument ParseDocument(JsonElement root, MetadataMediaKind kind, string requestedId)
    {
        var id = root.String("id") ?? requestedId;
        var source = new MetadataSource(MetadataSourceKind.RemoteProvider, Key, id, DateTimeOffset.UtcNow);
        var fields = new Dictionary<MetadataField, MetadataValue>();
        Add(fields, MetadataField.Name, root.String("title"));
        var date = FirstDate(root.String("first-release-date"), root.Array("releases").Select(item => item.String("date")));
        if (ParseDate(date) is { } parsedDate)
        {
            fields[MetadataField.ReleaseDate] = MetadataValue.Provided(parsedDate);
            fields[MetadataField.ProductionYear] = MetadataValue.Provided(parsedDate.Year);
        }

        var genres = root.Array("genres")
            .OrderByDescending(item => item.Integer("count") ?? 0)
            .Select(item => item.String("name"))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        if (genres.Length > 0)
        {
            fields[MetadataField.Genres] = MetadataValue.Provided(genres);
        }

        var people = ArtistPeople(root, kind);
        if (people.Count > 0)
        {
            fields[MetadataField.People] = MetadataValue.Provided(people);
        }

        if (kind == MetadataMediaKind.MusicTrack)
        {
            Add(fields, MetadataField.Artist, ArtistCredit(root));
            Add(
                fields,
                MetadataField.Album,
                root.Array("releases")
                    .Select(release => release.String("title"))
                    .FirstOrDefault(title => !string.IsNullOrWhiteSpace(title)));
        }

        var length = root.Integer("length");
        if (length is > 0)
        {
            fields[MetadataField.Runtime] = MetadataValue.Provided(TimeSpan.FromMilliseconds(length.Value));
        }

        var externalIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Key] = id };
        var releaseId = root.Array("releases").Select(item => item.String("id")).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        if (!string.IsNullOrWhiteSpace(releaseId))
        {
            externalIds["musicbrainz-release"] = releaseId;
        }

        var isrc = root.Array("isrcs")
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString())
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        if (!string.IsNullOrWhiteSpace(isrc))
        {
            externalIds["isrc"] = isrc;
        }

        return new MetadataDocument(kind, source, fields, externalIds);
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
            request => request.Headers.TryAddWithoutValidation("User-Agent", _options.UserAgent),
            cancellationToken).ConfigureAwait(false);
    }

    private static string ArtistCredit(JsonElement element)
    {
        var builder = new StringBuilder();
        foreach (var credit in element.Array("artist-credit"))
        {
            var name = credit.String("name") ?? credit.Object("artist")?.String("name");
            if (!string.IsNullOrWhiteSpace(name))
            {
                builder.Append(name);
            }

            builder.Append(credit.String("joinphrase"));
        }

        return builder.ToString();
    }

    private static IReadOnlyList<MetadataPerson> ArtistPeople(JsonElement element, MetadataMediaKind kind)
    {
        return element.Array("artist-credit")
            .Select((credit, index) =>
            {
                var artist = credit.Object("artist");
                var name = artist?.String("name") ?? credit.String("name") ?? string.Empty;
                var id = artist?.String("id");
                IReadOnlyDictionary<string, string>? ids = string.IsNullOrWhiteSpace(id)
                    ? null
                    : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [ProviderKey] = id };
                return new MetadataPerson(name, kind == MetadataMediaKind.MusicTrack ? MetadataPersonKind.Artist : MetadataPersonKind.AlbumArtist, SortOrder: index, ProviderIds: ids, CreditedAs: credit.String("name"));
            })
            .Where(person => person.Name.Length > 0)
            .ToArray();
    }

    private static string EscapeLucene(string value)
    {
        var bounded = value.Length > 300 ? value[..300] : value;
        var builder = new StringBuilder(bounded.Length);
        foreach (var character in bounded)
        {
            if ("+!(){}[]^\"~*?:\\/-".Contains(character))
            {
                builder.Append('\\');
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    private static string? FirstDate(string? primary, IEnumerable<string?> fallback) =>
        !string.IsNullOrWhiteSpace(primary)
            ? primary
            : fallback.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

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

    private static int? Year(string? value) => ParseDate(value)?.Year;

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
