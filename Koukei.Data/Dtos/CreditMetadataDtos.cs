namespace Koukei.Data.Dtos;

internal sealed record CreditLinkValue(string Label, string Url);
internal sealed record CreditProviderIdentity(string ProviderKey, string ResourceType, string ExternalId, string CanonicalUrl);
internal sealed record CreditFieldValue(int Field, bool IsLocked, bool IsManual, string? ProviderKey);
internal sealed record CreditProfileValue(string Name, long Revision, string? Overview, string? PortraitPath,
    string? BackgroundPath, IReadOnlyList<CreditLinkValue> Links, IReadOnlyList<CreditProviderIdentity> Identities,
    IReadOnlyList<CreditFieldValue> Fields);
internal sealed record CreditProfileWrite(long ExpectedRevision, IReadOnlySet<int> ChangedFields,
    string? Overview, IReadOnlyList<CreditLinkValue> Links, CreditImageValue? Portrait, CreditImageValue? Background,
    IReadOnlyDictionary<int, bool> Locks, CreditProviderIdentity? Identity = null, bool OverwriteProtected = false);
internal sealed record CreditImageValue(string Path, string ContentType, int? Width, int? Height);
