using Koukei.Metadata.Models;
using Koukei.Metadata.Providers;

namespace Koukei.Metadata.Tests;

public sealed class MetadataProviderRegistryTests
{
    [Fact]
    public void Find_IsCaseInsensitiveAndReturnsRegisteredInstance()
    {
        var provider = new StubProvider(
            "tmdb",
            MetadataProviderCapabilities.Search,
            new HashSet<MetadataMediaKind> { MetadataMediaKind.Movie });
        var registry = new MetadataProviderRegistry([provider]);

        Assert.Same(provider, registry.Find("TMDB"));
        Assert.Null(registry.Find("missing"));
    }

    [Fact]
    public void CapabilityQueries_RequireBothCapabilityAndSupportedMediaKind()
    {
        var movieSearch = new StubProvider(
            "movie-search",
            MetadataProviderCapabilities.Search,
            new HashSet<MetadataMediaKind> { MetadataMediaKind.Movie });
        var tvSearch = new StubProvider(
            "tv-search",
            MetadataProviderCapabilities.Search,
            new HashSet<MetadataMediaKind> { MetadataMediaKind.TvSeries });
        var registry = new MetadataProviderRegistry([movieSearch, tvSearch]);

        Assert.Equal([movieSearch], registry.SearchProviders(MetadataMediaKind.Movie));
        Assert.Empty(registry.SearchProviders(MetadataMediaKind.TvEpisode));
        Assert.Empty(registry.FetchProviders(MetadataMediaKind.Movie));
    }

    [Fact]
    public void Constructor_RejectsDuplicateKeysIgnoringCase()
    {
        var first = new StubProvider(
            "tmdb",
            MetadataProviderCapabilities.Search,
            new HashSet<MetadataMediaKind> { MetadataMediaKind.Movie });
        var duplicate = new StubProvider(
            "TMDB",
            MetadataProviderCapabilities.Search,
            new HashSet<MetadataMediaKind> { MetadataMediaKind.Movie });

        var exception = Assert.Throws<ArgumentException>(() =>
            new MetadataProviderRegistry([first, duplicate]));

        Assert.Contains("registered more than once", exception.Message, StringComparison.Ordinal);
    }

    private sealed class StubProvider(
        string key,
        MetadataProviderCapabilities capabilities,
        IReadOnlySet<MetadataMediaKind> supportedMediaKinds) :
        IMetadataSearchProvider,
        IMetadataFetchProvider
    {
        public string Key => key;

        public string DisplayName => key;

        public MetadataProviderCapabilities Capabilities => capabilities;

        public IReadOnlySet<MetadataMediaKind> SupportedMediaKinds => supportedMediaKinds;

        public ValueTask<MetadataProviderResult<IReadOnlyList<MetadataCandidate>>> SearchAsync(
            MetadataSearchRequest request,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new MetadataProviderResult<IReadOnlyList<MetadataCandidate>>([]));

        public ValueTask<MetadataProviderResult<MetadataDocument>> FetchAsync(
            MetadataFetchRequest request,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new MetadataProviderResult<MetadataDocument>(null));
    }
}
