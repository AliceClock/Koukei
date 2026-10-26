using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public sealed record MediaOrganizationAttentionItem(
    Guid ItemId, string Name, string? Path, MediaItemKind ItemKind, DateTimeOffset? DateLastSaved,
    MediaOrganizationConfidence Confidence, string? Reason, string? ReasonCode, string? EvidenceJson, string? PrimaryCategory = null);
