using Koukei.Metadata.Models;

namespace Koukei.Metadata.Providers;

/// <summary>
/// Immutable provider catalog used by application orchestration. A provider may implement several
/// capability interfaces, but provider keys are unique so settings and provenance remain stable.
/// </summary>
public sealed class MetadataProviderRegistry
{
    private readonly IReadOnlyList<IMetadataProvider> _providers;
    private readonly IReadOnlyDictionary<string, IMetadataProvider> _byKey;

    public MetadataProviderRegistry(IEnumerable<IMetadataProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = providers.ToArray();
        var byKey = new Dictionary<string, IMetadataProvider>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in _providers)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(provider.Key);
            if (!byKey.TryAdd(provider.Key, provider))
            {
                throw new ArgumentException($"Metadata provider key '{provider.Key}' is registered more than once.", nameof(providers));
            }
        }

        _byKey = byKey;
    }

    public IReadOnlyList<IMetadataProvider> Providers => _providers;

    public IMetadataProvider? Find(string providerKey) =>
        _byKey.TryGetValue(providerKey, out var provider) ? provider : null;

    public IReadOnlyList<ILocalMetadataProvider> LocalProviders(MetadataMediaKind kind) =>
        ForKind<ILocalMetadataProvider>(kind, MetadataProviderCapabilities.LocalMetadata);

    public IReadOnlyList<IMetadataSearchProvider> SearchProviders(MetadataMediaKind kind) =>
        ForKind<IMetadataSearchProvider>(kind, MetadataProviderCapabilities.Search);

    public IReadOnlyList<IMetadataFetchProvider> FetchProviders(MetadataMediaKind kind) =>
        ForKind<IMetadataFetchProvider>(kind, MetadataProviderCapabilities.Fetch);

    public IReadOnlyList<IMetadataImageProvider> ImageProviders(MetadataMediaKind kind) =>
        ForKind<IMetadataImageProvider>(kind, MetadataProviderCapabilities.Images);

    public IReadOnlyList<IMetadataStructureProvider> StructureProviders(MetadataMediaKind kind) =>
        ForKind<IMetadataStructureProvider>(kind, MetadataProviderCapabilities.StructureCandidates);

    private IReadOnlyList<TProvider> ForKind<TProvider>(
        MetadataMediaKind kind,
        MetadataProviderCapabilities capability)
        where TProvider : class, IMetadataProvider
    {
        return _providers
            .Where(provider => provider.Capabilities.HasFlag(capability) && provider.SupportedMediaKinds.Contains(kind))
            .OfType<TProvider>()
            .ToArray();
    }
}
