namespace Koukei.Application.Models;

public enum CreditEntityKind { Person, Studio }
public enum CreditMetadataField { Overview, Links, Portrait, Background }
public sealed record CreditTarget(CreditEntityKind Kind, Guid EntityId)
{
    public void Validate()
    {
        if (!Enum.IsDefined(Kind) || EntityId == Guid.Empty) throw new ArgumentException("A valid credit entity is required.");
    }
}
public sealed record CreditMetadataIdentity(string ProviderKey, string ResourceType, string ExternalId, string CanonicalUrl);
public sealed record CreditMetadataFieldState(CreditMetadataField Field, bool IsLocked, bool IsManual, string? ProviderKey);
public sealed record CreditMetadataEditor(CreditTarget Target, string Name, long Revision, string? Overview,
    string? PortraitPath, string? BackgroundPath, IReadOnlyList<CreditExternalLink> Links,
    IReadOnlyList<CreditMetadataIdentity> Identities, IReadOnlyList<CreditMetadataFieldState> Fields);
public sealed record CreditMetadataCandidate(CreditMetadataIdentity Identity, string Name, string? Description)
{
    public override string ToString() => string.IsNullOrWhiteSpace(Description) ? Name : $"{Name} · {Description}";
}
public sealed record CreditMetadataPreview(CreditTarget Target, long Revision, string Language,
    CreditMetadataCandidate Candidate, string? Overview, IReadOnlyList<CreditExternalLink> Links,
    string? PortraitUrl, string? BackgroundUrl, IReadOnlyList<CreditMetadataFieldState> CurrentFields, string Fingerprint);
public sealed record CreditMetadataEdit(long ExpectedRevision, IReadOnlySet<CreditMetadataField> ChangedFields,
    string? Overview, IReadOnlyList<CreditExternalLink> Links, string? PortraitPath, string? BackgroundPath,
    IReadOnlyDictionary<CreditMetadataField, bool> Locks);

/// <summary>An opaque prepared request. Dispose after commit/rollback or cancellation to release image leases.</summary>
public sealed class CreditMetadataPreparedWrite : IDisposable
{
    public CreditTarget Target { get; }
    public long ExpectedRevision { get; }
    internal object Payload { get; }
    private readonly IDisposable _lease;
    internal CreditMetadataPreparedWrite(CreditTarget target, long revision, object payload, IDisposable lease)
    { Target = target; ExpectedRevision = revision; Payload = payload; _lease = lease; }
    public void Dispose() => _lease.Dispose();
}
