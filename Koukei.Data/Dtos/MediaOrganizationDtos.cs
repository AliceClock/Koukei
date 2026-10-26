using Koukei.Data.Entities;
using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public enum MediaOrganizationFamily
{
    Unknown = 0,
    Audio = 1,
    Video = 2
}

public sealed class MediaOrganizationQuery
{
    public string? PrimaryCategory { get; init; }
    public string? ContentForm { get; init; }
    public bool OnlyUnclassified { get; init; }
    public IReadOnlyCollection<Guid>? ItemIds { get; init; }

    public string? SearchText { get; init; }

    public Guid? LibraryId { get; init; }

    public Guid? RootId { get; init; }

    public bool OnlyUnmanaged { get; init; }

    public MediaOrganizationFamily? Family { get; init; }

    public IReadOnlyCollection<MediaItemKind>? Kinds { get; init; }

    public IReadOnlyCollection<MediaOrganizationConfidence>? Confidences { get; init; }

    public IReadOnlyCollection<MediaOrganizationIssueKind>? IssueKinds { get; init; }

    public bool IncludeResolved { get; init; }

    public bool IncludeAllPlayable { get; init; }

    public string? Cursor { get; init; }

    public int Take { get; init; } = 60;
}

public sealed class MediaOrganizationInboxSummary
{
    public int TotalCount { get; init; }

    public IReadOnlyDictionary<MediaOrganizationFamily, int> FamilyCounts { get; init; } =
        new Dictionary<MediaOrganizationFamily, int>();

    public IReadOnlyDictionary<MediaItemKind, int> KindCounts { get; init; } =
        new Dictionary<MediaItemKind, int>();

    public IReadOnlyDictionary<MediaOrganizationConfidence, int> ConfidenceCounts { get; init; } =
        new Dictionary<MediaOrganizationConfidence, int>();

    public IReadOnlyDictionary<MediaOrganizationIssueKind, int> IssueCounts { get; init; } =
        new Dictionary<MediaOrganizationIssueKind, int>();
}

public sealed class MediaOrganizationInboxItem
{
    public string? PrimaryCategory { get; init; }
    public string? ContentForm { get; init; }
    public Guid ItemId { get; init; }

    public string Name { get; init; } = string.Empty;

    public string? Path { get; init; }

    /// <summary>Cover shown in the management list; null when the item has no artwork.</summary>
    public string? ThumbnailPath { get; init; }

    public MediaItemKind ItemKind { get; init; }

    public MediaOrganizationFamily Family { get; init; }

    public IReadOnlyList<Guid> LibraryIds { get; init; } = [];

    public Guid? LibraryId => LibraryIds.Count == 1 ? LibraryIds[0] : null;

    public Guid? RootId { get; init; }

    public Guid? CollectionId { get; init; }

    public string? CollectionName { get; init; }

    public Guid? SeasonId { get; init; }

    public string? SeasonName { get; init; }

    public string? Artist { get; init; }

    public string? Album { get; init; }

    public int? IndexNumber { get; init; }

    public int? ParentIndexNumber { get; init; }

    public DateTimeOffset? DateLastSaved { get; init; }

    public string Revision { get; init; } = string.Empty;

    public string? EvidenceFingerprint { get; init; }

    public MediaOrganizationResolutionKind Resolution { get; init; }

    public MediaOrganizationResolutionOrigin ResolutionOrigin { get; init; }

    public IReadOnlyList<MediaOrganizationIssueKind> Issues { get; init; } = [];

    public IReadOnlyList<MediaOrganizationSuggestionValue> Suggestions { get; init; } = [];
}

public sealed class MediaOrganizationSuggestionInput
{
    public Guid ItemId { get; init; }

    public string Name { get; init; } = string.Empty;

    public string? Path { get; init; }

    public MediaItemKind ItemKind { get; init; }

    public IReadOnlyList<Guid> LibraryIds { get; init; } = [];

    public Guid? LibraryId => LibraryIds.Count == 1 ? LibraryIds[0] : null;

    public Guid? RootId { get; init; }

    public Guid? CollectionId { get; init; }

    public string? CollectionName { get; init; }

    public Guid? SeasonId { get; init; }

    public string? SeasonName { get; init; }

    public string? Artist { get; init; }

    public string? Album { get; init; }

    public int? ProductionYear { get; init; }

    public int? IndexNumber { get; init; }

    public int? ParentIndexNumber { get; init; }

    public DateTimeOffset? DateLastSaved { get; init; }

    public IReadOnlyList<string> Tags { get; init; } = [];

    public IReadOnlyList<MetadataExternalIdValue> ExternalIds { get; init; } = [];

    public IReadOnlyList<MediaOrganizationGroupedNeighborEvidence> GroupedNeighbors { get; init; } = [];

    public string Revision { get; init; } = string.Empty;

    public string? StoredEvidenceFingerprint { get; init; }
}

public sealed class MediaOrganizationGroupedNeighborEvidence
{
    public Guid CollectionId { get; init; }

    public bool SameDirectory { get; init; }

    public IReadOnlyList<string> SharedTags { get; init; } = [];
}

public sealed class MediaOrganizationSuggestionInputQuery
{
    public IReadOnlyCollection<Guid>? ItemIds { get; init; }

    public MediaOrganizationQuery? InboxQuery { get; init; }

    public string? Cursor { get; init; }

    public int Take { get; init; } = 200;
}

public sealed class MediaOrganizationSuggestionValue
{
    public Guid? Id { get; init; }

    public MediaItemKind TargetKind { get; init; }

    public Guid? ExistingCollectionId { get; init; }

    public string? CollectionDraftKey { get; init; }

    public string? CollectionName { get; init; }

    public Guid? ExistingSeasonId { get; init; }

    public string? SeasonDraftKey { get; init; }

    public string? SeasonName { get; init; }

    public int? IndexNumber { get; init; }

    public int? ParentIndexNumber { get; init; }

    public MediaOrganizationConfidence Confidence { get; init; }

    public string Reason { get; init; } = string.Empty;

    public string ReasonCode { get; init; } = "organization.candidate";

    public string EvidenceJson { get; init; } = "{}";

    public string? ProviderKey { get; init; }

    public string? ProviderExternalId { get; init; }

    public string? SeasonProviderKey { get; init; }

    public string? SeasonProviderExternalId { get; init; }

    public int SortOrder { get; init; }
}

public sealed class MediaOrganizationSuggestionRefreshRequest
{
    public Guid? TaskId { get; init; }

    public MediaOrganizationSuggestionTrigger Trigger { get; init; }

    public IReadOnlyList<MediaOrganizationSuggestionRefreshItem> Items { get; init; } = [];

    public bool CompleteTask { get; init; } = true;
}

public sealed class MediaOrganizationSuggestionRefreshItem
{
    public Guid ItemId { get; init; }

    public string EvidenceFingerprint { get; init; } = string.Empty;

    public string EvidencePayloadJson { get; init; } = "{}";

    public IReadOnlyList<MediaOrganizationSuggestionValue> Suggestions { get; init; } = [];

    public string? ErrorMessage { get; init; }
}

public sealed class MediaOrganizationSuggestionTaskResult
{
    public Guid TaskId { get; init; }

    public MediaOrganizationSuggestionTaskStatus Status { get; init; }

    public int ProcessedCount { get; init; }

    public int FailedCount { get; init; }
}

public sealed class MediaOrganizationTargetQuery
{
    public MediaItemKind? Kind { get; init; }

    public Guid? LibraryId { get; init; }

    public bool OnlyUnmanaged { get; init; }

    public Guid? ParentCollectionId { get; init; }

    public string? SearchText { get; init; }

    public string? Cursor { get; init; }

    public int Take { get; init; } = 100;
}

public sealed class MediaOrganizationTarget
{
    public Guid Id { get; init; }

    public MediaItemKind Kind { get; init; }

    public string Name { get; init; } = string.Empty;

    public MediaCollectionScopeKind ScopeKind { get; init; }

    public Guid? LibraryId { get; init; }

    public IReadOnlyList<Guid> LibraryIds { get; init; } = [];

    public Guid? ParentCollectionId { get; init; }

    public int? IndexNumber { get; init; }

    public IReadOnlyList<MetadataExternalIdValue> ExternalIds { get; init; } = [];
}

public sealed class MediaOrganizationTargetRef
{
    public Guid? ExistingId { get; init; }

    public string? DraftKey { get; init; }
}

public sealed class MediaOrganizationDraftTarget
{
    public string DraftKey { get; init; } = string.Empty;

    public MediaItemKind Kind { get; init; }

    public string Name { get; init; } = string.Empty;

    public MediaOrganizationTargetRef? Parent { get; init; }

    public int? IndexNumber { get; init; }

    public IReadOnlyList<MetadataExternalIdValue> ExternalIds { get; init; } = [];
}

public sealed class MediaOrganizationAssignment
{
    public Guid ItemId { get; init; }

    public string ExpectedRevision { get; init; } = string.Empty;

    public string? ExpectedEvidenceFingerprint { get; init; }

    public MediaItemKind TargetKind { get; init; }

    public MediaOrganizationTargetRef? CollectionTarget { get; init; }

    public MediaOrganizationTargetRef? SeasonTarget { get; init; }

    public int? IndexNumber { get; init; }

    public int? ParentIndexNumber { get; init; }

    public MediaOrganizationResolutionKind Resolution { get; init; } =
        MediaOrganizationResolutionKind.Applied;

    public MediaOrganizationResolutionOrigin ResolutionOrigin { get; init; } =
        MediaOrganizationResolutionOrigin.User;
}

public sealed class MediaOrganizationAutoResolveRequest
{
    public IReadOnlyCollection<Guid> ItemIds { get; init; } = [];
}

public sealed class MediaOrganizationAutoResolveResult
{
    public Guid? OperationId { get; init; }

    public int AppliedCount { get; init; }

    public int KeptIndependentCount { get; init; }

    public int NeedsAttentionCount { get; init; }

    public int ConflictCount { get; init; }
}

public sealed class MediaOrganizationPreviewRequest
{
    public IReadOnlyList<MediaOrganizationAssignment> Assignments { get; init; } = [];

    public IReadOnlyList<MediaOrganizationDraftTarget> DraftTargets { get; init; } = [];

    public string? Description { get; init; }
}

public sealed record MediaOrganizationPreviewItem
{
    public Guid ItemId { get; init; }

    public bool IsValid { get; init; }

    public MediaOrganizationConflictKind ConflictKind { get; init; }

    public string? ConflictMessage { get; init; }

    public MediaItemKind CurrentKind { get; init; }

    public MediaItemKind TargetKind { get; init; }

    public Guid? CurrentCollectionId { get; init; }

    public string? CurrentCollectionName { get; init; }

    public Guid? TargetCollectionId { get; init; }

    public string? TargetCollectionName { get; init; }

    public string? TargetCollectionDraftKey { get; init; }

    public Guid? CurrentSeasonId { get; init; }

    public string? CurrentSeasonName { get; init; }

    public Guid? TargetSeasonId { get; init; }

    public string? TargetSeasonName { get; init; }

    public string? TargetSeasonDraftKey { get; init; }

    public int? CurrentIndexNumber { get; init; }

    public int? TargetIndexNumber { get; init; }

    public int? CurrentParentIndexNumber { get; init; }

    public int? TargetParentIndexNumber { get; init; }

    public IReadOnlyList<string> Changes { get; init; } = [];
}

public sealed class MediaOrganizationPreviewResult
{
    public string PreviewToken { get; init; } = string.Empty;

    public IReadOnlyList<MediaOrganizationPreviewItem> Items { get; init; } = [];

    public IReadOnlyList<MediaOrganizationDraftTarget> DraftTargets { get; init; } = [];

    public int ValidCount => Items.Count(item => item.IsValid);

    public int ConflictCount => Items.Count(item => !item.IsValid);
}

public sealed class MediaOrganizationCommitRequest
{
    public string PreviewToken { get; init; } = string.Empty;

    public MediaOrganizationPreviewRequest PreviewRequest { get; init; } = new();
}

public sealed class MediaOrganizationCommitResult
{
    public Guid? OperationId { get; init; }

    public int CommittedCount { get; init; }

    public int ExcludedCount { get; init; }

    public IReadOnlyList<MediaOrganizationPreviewItem> Conflicts { get; init; } = [];

    public IReadOnlyDictionary<string, Guid> CreatedTargets { get; init; } =
        new Dictionary<string, Guid>();
}

public sealed class MediaOrganizationHistoryQuery
{
    public MediaOrganizationOperationKind? Kind { get; init; }

    public string? Cursor { get; init; }

    public int Take { get; init; } = 50;
}

public class MediaOrganizationOperationSummary
{
    public Guid Id { get; init; }

    public MediaOrganizationOperationKind Kind { get; init; }

    public MediaOrganizationOperationStatus Status { get; init; }

    public Guid? RelatedOperationId { get; init; }

    public string? Description { get; init; }

    public int AppliedCount { get; init; }

    public int ExcludedCount { get; init; }

    public DateTimeOffset DateCreated { get; init; }
}

public sealed class MediaOrganizationUndoPreview
{
    public string PreviewToken { get; init; } = string.Empty;

    public IReadOnlyList<Guid> SelectedItemIds { get; init; } = [];

    public Guid OperationId { get; init; }

    public IReadOnlyList<Guid> RevertibleItemIds { get; init; } = [];

    public IReadOnlyList<MediaOrganizationPreviewItem> Conflicts { get; init; } = [];

    public IReadOnlyList<Guid> DeletableStructureIds { get; init; } = [];

    public IReadOnlyList<Guid> RetainedStructureIds { get; init; } = [];
}

public sealed class MediaOrganizationUndoRequest
{
    public string PreviewToken { get; init; } = string.Empty;

    public Guid OperationId { get; init; }

    public IReadOnlyCollection<Guid>? ItemIds { get; init; }

    public string? Description { get; init; }
}

public sealed class MediaOrganizationImportPreviewRequest
{
    public IReadOnlyList<MediaProbeRequest> Items { get; init; } = [];

    public MediaOrganizationPreviewRequest Organization { get; init; } = new();
}

public sealed class MediaOrganizationImportCommitRequest
{
    public string PreviewToken { get; init; } = string.Empty;

    public MediaOrganizationImportPreviewRequest PreviewRequest { get; init; } = new();
}
