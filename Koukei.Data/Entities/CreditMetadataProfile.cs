namespace Koukei.Data.Entities;

// Profiles are optional: an existing person/studio remains valid without one.
public sealed class CreditMetadataProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? PersonId { get; set; }
    public Guid? StudioId { get; set; }
    public string? Overview { get; set; }
    public long Revision { get; set; }
    public long? LastRefreshedAt { get; set; }
    public ICollection<CreditExternalIdentity> Identities { get; set; } = [];
    public ICollection<CreditExternalLink> Links { get; set; } = [];
    public ICollection<CreditFieldState> Fields { get; set; } = [];
}

public sealed class CreditExternalIdentity
{
    public Guid ProfileId { get; set; }
    public string ProviderKey { get; set; } = "";
    public string ResourceType { get; set; } = "";
    public string ExternalId { get; set; } = "";
    public string CanonicalUrl { get; set; } = "";
}

public sealed class CreditExternalLink
{
    public Guid ProfileId { get; set; }
    public int SortOrder { get; set; }
    public string Label { get; set; } = "";
    public string Url { get; set; } = "";
}

public sealed class CreditFieldState
{
    public Guid ProfileId { get; set; }
    public int Field { get; set; }
    public bool IsLocked { get; set; }
    public bool IsManual { get; set; }
    public string? ProviderKey { get; set; }
    public long AppliedAt { get; set; }
}
