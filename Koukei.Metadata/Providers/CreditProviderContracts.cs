using Koukei.Metadata.Models;

namespace Koukei.Metadata.Providers;

public sealed record CreditProviderCandidate(string ProviderKey, string ResourceType, string ExternalId,
    string Name, string? Description, string CanonicalUrl);
public sealed record CreditProviderLink(string Label, string Url);
public sealed record CreditProviderDocument(CreditProviderCandidate Identity, string? Overview,
    IReadOnlyList<CreditProviderLink> Links, MetadataImageCandidate? Portrait, MetadataImageCandidate? Background);

public interface ICreditMetadataProvider
{
    string Key { get; }
    Task<IReadOnlyList<CreditProviderCandidate>> SearchCreditsAsync(bool person, string query, string language, CancellationToken token = default);
    Task<CreditProviderDocument> FetchCreditAsync(bool person, string externalId, string language, CancellationToken token = default);
}
