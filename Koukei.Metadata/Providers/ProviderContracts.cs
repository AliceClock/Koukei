using Koukei.Metadata.Models;

namespace Koukei.Metadata.Providers;

[Flags]
public enum MetadataProviderCapabilities
{
    None = 0,
    LocalMetadata = 1,
    Search = 2,
    Fetch = 4,
    Images = 8,
    StructureCandidates = 16
}

public interface IMetadataProvider
{
    string Key { get; }

    string DisplayName { get; }

    MetadataProviderCapabilities Capabilities { get; }

    IReadOnlySet<MetadataMediaKind> SupportedMediaKinds { get; }
}

public interface ILocalMetadataProvider : IMetadataProvider
{
    ValueTask<MetadataProviderResult<MetadataDocument>> ReadAsync(
        MetadataLookup lookup,
        CancellationToken cancellationToken = default);
}

public interface IMetadataSearchProvider : IMetadataProvider
{
    ValueTask<MetadataProviderResult<IReadOnlyList<MetadataCandidate>>> SearchAsync(
        MetadataSearchRequest request,
        CancellationToken cancellationToken = default);
}

public interface IMetadataFetchProvider : IMetadataProvider
{
    ValueTask<MetadataProviderResult<MetadataDocument>> FetchAsync(
        MetadataFetchRequest request,
        CancellationToken cancellationToken = default);
}

public interface IMetadataImageProvider : IMetadataProvider
{
    ValueTask<MetadataProviderResult<IReadOnlyList<MetadataImageCandidate>>> GetImagesAsync(
        MetadataImageRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Discovers parent structures without changing either metadata or collection
/// relationships. Results must always be reviewed by the organization flow.
/// </summary>
public interface IMetadataStructureProvider : IMetadataProvider
{
    ValueTask<MetadataProviderResult<IReadOnlyList<MetadataStructureCandidate>>> GetStructureCandidatesAsync(
        MetadataStructureLookup lookup,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Resolves credentials at request time. Implementations should use an OS-backed secret store;
/// providers never persist or log returned values.
/// </summary>
public interface IMetadataCredentialProvider
{
    ValueTask<string?> GetCredentialAsync(string providerKey, CancellationToken cancellationToken = default);
}

public sealed class NullMetadataCredentialProvider : IMetadataCredentialProvider
{
    public static NullMetadataCredentialProvider Instance { get; } = new();

    private NullMetadataCredentialProvider()
    {
    }

    public ValueTask<string?> GetCredentialAsync(string providerKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<string?>(null);
    }
}

public sealed class MetadataProviderException : Exception
{
    public MetadataProviderException(
        string providerKey,
        string message,
        int? statusCode = null,
        TimeSpan? retryAfter = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ProviderKey = providerKey;
        StatusCode = statusCode;
        RetryAfter = retryAfter;
    }

    public string ProviderKey { get; }

    public int? StatusCode { get; }

    public TimeSpan? RetryAfter { get; }
}
