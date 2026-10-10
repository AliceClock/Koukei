using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public sealed class MediaOrganizationSuggestion
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ItemId { get; set; }

    public MediaItem Item { get; set; } = null!;

    public string EvidenceFingerprint { get; set; } = string.Empty;

    public MediaItemKind TargetKind { get; set; }

    public Guid? ExistingCollectionId { get; set; }

    public string? CollectionDraftKey { get; set; }

    public string? CollectionName { get; set; }

    public Guid? ExistingSeasonId { get; set; }

    public string? SeasonDraftKey { get; set; }

    public string? SeasonName { get; set; }

    public int? IndexNumber { get; set; }

    public int? ParentIndexNumber { get; set; }

    public MediaOrganizationConfidence Confidence { get; set; }

    public string Reason { get; set; } = string.Empty;

    public string ReasonCode { get; set; } = "organization.candidate";

    public string EvidenceJson { get; set; } = "{}";

    public string? ProviderKey { get; set; }

    public string? ProviderExternalId { get; set; }

    public string? SeasonProviderKey { get; set; }

    public string? SeasonProviderExternalId { get; set; }

    public int SortOrder { get; set; }

    public DateTimeOffset DateCreated { get; set; } = DateTimeOffset.UtcNow;
}
