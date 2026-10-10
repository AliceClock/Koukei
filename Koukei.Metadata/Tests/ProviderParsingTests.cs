using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Models;
using Koukei.Metadata.Providers;

namespace Koukei.Metadata.Tests;

public sealed class ProviderParsingTests
{
    [Theory]
    [InlineData(true, "person", "biography", "profile_path")]
    [InlineData(false, "company", "description", "logo_path")]
    public async Task Tmdb_credit_lookup_preserves_identity_and_never_uses_work_backdrops(bool person, string resource, string overview, string artwork)
    {
        var handler = new RecordingHandler(request => Json(request.RequestUri!.AbsolutePath.Contains("search/")
            ? """{"results":[{"id":42,"name":"Candidate"}]}"""
            : $$"""{"id":42,"name":"Candidate","{{overview}}":"Description","{{artwork}}":"/image.png","homepage":"https://example.com","backdrop_path":"/work.jpg"}"""));
        var provider = new TmdbMetadataProvider(new ProviderJsonClient(new HttpClient(handler)), new Credential("secret"));
        var candidate = Assert.Single(await provider.SearchCreditsAsync(person, "Candidate", "zh-CN"));
        Assert.Equal(resource, candidate.ResourceType);
        var detail = await provider.FetchCreditAsync(person, candidate.ExternalId, "zh-CN");
        Assert.Equal("Description", detail.Overview); Assert.Equal(2, detail.Links.Count);
        Assert.NotNull(detail.Portrait); Assert.Null(detail.Background);
        Assert.Contains(resource + "/42", handler.RequestUri!.AbsolutePath);
        Assert.Equal("secret", handler.Authorization?.Parameter);
    }

    [Theory]
    [InlineData(true, "artist")]
    [InlineData(false, "label")]
    public async Task MusicBrainz_credit_lookup_keeps_annotations_out_of_biography_and_does_not_follow_links(bool person, string resource)
    {
        const string id = "f257e8b2-d6d3-41a5-9065-493796b1bb11";
        var requests = 0;
        var handler = new RecordingHandler(_ => { requests++; return Json("""{"id":"f257e8b2-d6d3-41a5-9065-493796b1bb11","name":"Artist","annotation":"An editorial note","relations":[{"type":"official homepage","url":{"resource":"https://example.com/"}}]}"""); });
        var provider = new MusicBrainzMetadataProvider(new ProviderJsonClient(new HttpClient(handler)), new MusicBrainzProviderOptions("Koukei/1.0 (contact@example.invalid)"));
        var detail = await provider.FetchCreditAsync(person, id, "en-US");
        Assert.Null(detail.Overview); Assert.Null(detail.Portrait); Assert.Null(detail.Background);
        Assert.Equal(2, detail.Links.Count); Assert.Equal(1, requests);
        Assert.Contains(resource + "/" + id, handler.RequestUri!.AbsolutePath);
        Assert.Contains("url-rels", handler.RequestUri.Query);
    }

    [Fact]
    public async Task TmdbSearch_UsesBearerCredentialAndParsesCandidate()
    {
        var handler = new RecordingHandler(_ => Json("""
            {"results":[{"id":42,"title":"Example","original_title":"Original","release_date":"2024-01-02","poster_path":"/poster.jpg","overview":"Plot"}]}
            """));
        var provider = new TmdbMetadataProvider(
            new ProviderJsonClient(new HttpClient(handler)),
            new Credential("secret"));

        var result = await provider.SearchAsync(new MetadataSearchRequest(MetadataMediaKind.Movie, "Example", 2024));

        var candidate = Assert.Single(result.Value!);
        Assert.Equal("42", candidate.ProviderItemId);
        Assert.Equal(2024, candidate.Year);
        Assert.Equal("secret", handler.Authorization?.Parameter);
        Assert.DoesNotContain("secret", handler.RequestUri!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TmdbFetch_Maps_tagline_roles_external_ids_and_prefers_library_region_rating()
    {
        var handler = new RecordingHandler(_ => Json("""
            {
              "id":42,"title":"Example","tagline":"An impossible return.","imdb_id":"tt1234567",
              "credits":{"cast":[{"id":5,"name":"Lead","character":"Captain"}]},
              "release_dates":{"results":[
                {"iso_3166_1":"DE","release_dates":[{"certification":"FSK 12"}]},
                {"iso_3166_1":"US","release_dates":[{"certification":"PG-13"}]},
                {"iso_3166_1":"GB","release_dates":[{"certification":"15"}]}
              ]}
            }
            """));
        var provider = new TmdbMetadataProvider(
            new ProviderJsonClient(new HttpClient(handler)),
            new Credential("secret"));

        var result = await provider.FetchAsync(new MetadataFetchRequest(
            MetadataMediaKind.Movie,
            "42",
            Region: "GB"));

        var document = Assert.IsType<MetadataDocument>(result.Value);
        Assert.Equal("An impossible return.", document[MetadataField.Tagline].Get<string>());
        Assert.Equal("15", document[MetadataField.OfficialRating].Get<string>());
        Assert.Equal("tt1234567", document.ExternalIds["imdb"]);
        var credit = Assert.Single(document[MetadataField.People].Get<IReadOnlyCollection<MetadataPerson>>()!);
        Assert.Equal("Captain", credit.Role);
        Assert.Contains("release_dates", handler.RequestUri!.Query, StringComparison.Ordinal);
        Assert.Contains("region=GB", handler.RequestUri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MusicBrainzSearch_ParsesAlbumAndSendsRequiredUserAgent()
    {
        var handler = new RecordingHandler(_ => Json("""
            {"release-groups":[{"id":"mbid","title":"Album","first-release-date":"2020-03-01","score":97,"artist-credit":[{"name":"Artist"}]}]}
            """));
        var provider = new MusicBrainzMetadataProvider(
            new ProviderJsonClient(new HttpClient(handler)),
            new MusicBrainzProviderOptions("Koukei/1.0 (contact@example.invalid)"));

        var result = await provider.SearchAsync(new MetadataSearchRequest(MetadataMediaKind.MusicAlbum, "Album"));

        var candidate = Assert.Single(result.Value!);
        Assert.Equal("mbid", candidate.ProviderItemId);
        Assert.Equal(2020, candidate.Year);
        Assert.Contains("Koukei/1.0", handler.UserAgent!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MusicBrainzFetch_MapsTrackArtistAndAlbum()
    {
        var handler = new RecordingHandler(_ => Json("""
            {"id":"recording-id","title":"Track","artist-credit":[{"name":"Artist"}],"releases":[{"id":"release-id","title":"Album","date":"2021-01-02"}]}
            """));
        var provider = new MusicBrainzMetadataProvider(
            new ProviderJsonClient(new HttpClient(handler)),
            new MusicBrainzProviderOptions("Koukei/1.0 (contact@example.invalid)"));

        var result = await provider.FetchAsync(
            new MetadataFetchRequest(MetadataMediaKind.MusicTrack, "recording-id"));

        Assert.NotNull(result.Value);
        Assert.Equal("Artist", result.Value[MetadataField.Artist].Get<string>());
        Assert.Equal("Album", result.Value[MetadataField.Album].Get<string>());
        Assert.Equal("release-id", result.Value.ExternalIds["musicbrainz-release"]);
    }

    [Theory]
    [InlineData(MetadataMediaKind.MusicTrack, MetadataPersonKind.Artist)]
    [InlineData(MetadataMediaKind.MusicAlbum, MetadataPersonKind.AlbumArtist)]
    public async Task MusicBrainz_preserves_identity_name_and_work_credit_separately(MetadataMediaKind kind, MetadataPersonKind role)
    {
        var handler = new RecordingHandler(_ => Json("""{"id":"work","title":"Work","artist-credit":[{"name":"Stage name","artist":{"id":"person-id","name":"Identity"}}]}"""));
        var provider = new MusicBrainzMetadataProvider(new ProviderJsonClient(new HttpClient(handler)),
            new MusicBrainzProviderOptions("Koukei/1.0 (contact@example.invalid)"));
        var result = await provider.FetchAsync(new MetadataFetchRequest(kind, "work"));
        var credit = Assert.Single(result.Value![MetadataField.People].Get<IReadOnlyList<MetadataPerson>>()!);
        Assert.Equal(role, credit.Kind); Assert.Equal("Identity", credit.Name); Assert.Equal("Stage name", credit.CreditedAs);
        Assert.Equal("person-id", credit.ProviderIds!["musicbrainz"]);
    }

    [Fact]
    public async Task CoverArtArchive_UpgradesKnownHttpImageToHttps()
    {
        var handler = new RecordingHandler(_ => Json("""
            {"images":[{"image":"http://coverartarchive.org/release/example/front.jpg","front":true},{"image":"https://127.0.0.1/private.jpg","front":false}]}
            """));
        var provider = new CoverArtArchiveImageProvider(new ProviderJsonClient(new HttpClient(handler)));

        var result = await provider.GetImagesAsync(new MetadataImageRequest(MetadataMediaKind.MusicAlbum, "mbid"));

        var image = Assert.Single(result.Value!);
        Assert.Equal(Uri.UriSchemeHttps, image.Uri.Scheme);
        Assert.Equal(MetadataImageType.Primary, image.Type);
    }

    [Fact]
    public async Task GoogleBooksFetch_MapsAuthorsGenresAndIsbn()
    {
        var handler = new RecordingHandler(_ => Json("""
            {"id":"book1","volumeInfo":{"title":"Book","authors":["Author"],"publishedDate":"2019","categories":["Fiction"],"imageLinks":{"thumbnail":"https://127.0.0.1/private.jpg"},"industryIdentifiers":[{"type":"ISBN_13","identifier":"9780000000000"}]}}
            """));
        var provider = new GoogleBooksMetadataProvider(new ProviderJsonClient(new HttpClient(handler)));

        var result = await provider.FetchAsync(new MetadataFetchRequest(MetadataMediaKind.AudioBook, "book1"));

        Assert.NotNull(result.Value);
        Assert.Equal("Book", result.Value[MetadataField.Name].Get<string>());
        Assert.False(result.Value[MetadataField.Artist].IsProvided);
        Assert.Equal(MetadataPersonKind.Author, Assert.Single(result.Value[MetadataField.People].Get<IReadOnlyList<MetadataPerson>>()!).Kind);
        Assert.Equal("9780000000000", result.Value.ExternalIds["isbn-13"]);
        Assert.False(result.Value[MetadataField.PrimaryImage].IsProvided);
        var author = Assert.Single(result.Value[MetadataField.People].Get<IReadOnlyCollection<MetadataPerson>>()!);
        Assert.Equal(MetadataPersonKind.Author, author.Kind);
    }

    [Fact]
    public async Task TmdbStructureLookup_ReturnsExactMovieCollectionWithoutApplyingMetadata()
    {
        var handler = new RecordingHandler(_ => Json("""
            {"id":42,"title":"Film","belongs_to_collection":{"id":7,"name":"Example Collection"}}
            """));
        var provider = new TmdbMetadataProvider(
            new ProviderJsonClient(new HttpClient(handler)),
            new Credential("secret"));

        var result = await provider.GetStructureCandidatesAsync(new MetadataStructureLookup(
            Guid.NewGuid(),
            MetadataMediaKind.Movie,
            "Film",
            ExternalIds: new Dictionary<string, string> { [TmdbMetadataProvider.ProviderKey] = "42" }));

        var candidate = Assert.Single(result.Value!);
        Assert.Equal(MetadataStructureKind.MovieSeries, candidate.StructureKind);
        Assert.Equal("7", candidate.ProviderItemId);
        Assert.Equal("Example Collection", candidate.Name);
        Assert.True(candidate.IsExactIdentifierMatch);
        Assert.Contains("movie/42", handler.RequestUri!.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MusicBrainzStructureLookup_UsesRecordingReleaseGroupAsExactAlbum()
    {
        var handler = new RecordingHandler(_ => Json("""
            {"id":"recording-id","releases":[{"id":"release-id","release-group":{"id":"group-id","title":"Album"}}]}
            """));
        var provider = new MusicBrainzMetadataProvider(
            new ProviderJsonClient(new HttpClient(handler)),
            new MusicBrainzProviderOptions("Koukei/1.0 (contact@example.invalid)"));

        var result = await provider.GetStructureCandidatesAsync(new MetadataStructureLookup(
            Guid.NewGuid(),
            MetadataMediaKind.MusicTrack,
            "Track",
            ExternalIds: new Dictionary<string, string>
            {
                [MusicBrainzMetadataProvider.ProviderKey] = "recording-id"
            }));

        var candidate = Assert.Single(result.Value!);
        Assert.Equal(MetadataStructureKind.MusicAlbum, candidate.StructureKind);
        Assert.Equal("group-id", candidate.ProviderItemId);
        Assert.True(candidate.IsExactIdentifierMatch);
    }

    [Fact]
    public async Task GoogleBooksStructureLookup_OnlyReturnsExplicitSeries()
    {
        var explicitSeries = true;
        var handler = new RecordingHandler(_ => Json(explicitSeries ? """
            {"id":"book1","volumeInfo":{"title":"Book","seriesInfo":{"seriesId":"series-1","seriesName":"Saga","bookDisplayNumber":2}}}
            """ : """{"id":"book2","volumeInfo":{"title":"Saga","description":"Book 2 of Saga"}}"""));
        var provider = new GoogleBooksMetadataProvider(new ProviderJsonClient(new HttpClient(handler)));

        var result = await provider.GetStructureCandidatesAsync(new MetadataStructureLookup(
            Guid.NewGuid(),
            MetadataMediaKind.AudioBook,
            "Book",
            ExternalIds: new Dictionary<string, string>
            {
                [GoogleBooksMetadataProvider.ProviderKey] = "book1"
            }));

        var candidate = Assert.Single(result.Value!);
        Assert.Equal(MetadataStructureKind.AudioBookSeries, candidate.StructureKind);
        Assert.Equal("Saga", candidate.Name);
        Assert.Equal(2, candidate.IndexNumber);
        Assert.True(candidate.IsExactIdentifierMatch);
        explicitSeries = false;
        var ordinaryBook = await provider.GetStructureCandidatesAsync(new MetadataStructureLookup(
            Guid.NewGuid(), MetadataMediaKind.AudioBook, "Saga",
            ExternalIds: new Dictionary<string, string> { [GoogleBooksMetadataProvider.ProviderKey] = "book2" }));
        Assert.Empty(ordinaryBook.Value!);
    }

    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(content, Encoding.UTF8, "application/json")
    };

    private sealed class Credential(string value) : IMetadataCredentialProvider
    {
        public ValueTask<string?> GetCredentialAsync(string providerKey, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<string?>(value);
        }
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        public AuthenticationHeaderValue? Authorization { get; private set; }

        public string? UserAgent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization;
            UserAgent = string.Join(' ', request.Headers.UserAgent.Select(value => value.ToString()));
            return Task.FromResult(responseFactory(request));
        }
    }
}
