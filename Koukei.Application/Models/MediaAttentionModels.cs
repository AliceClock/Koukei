namespace Koukei.Application.Models;

public enum MediaAttentionGroup
{
    All = 0,
    Files = 1,
    Organization = 2
}

public enum MediaAttentionKind
{
    UnidentifiedFile = 0,
    ProbeFailed = 1,
    UnsupportedFile = 2,
    UnconfirmedCategory = 3,
    LowConfidenceSuggestion = 4,
    ConflictingSuggestion = 5,
    IncompleteStructure = 6
}

public sealed class MediaAttentionQuery
{
    public string? SearchText { get; init; }

    public MediaAttentionGroup Group { get; init; }

    public string? Cursor { get; init; }

    public int Take { get; init; } = 60;
}

public sealed class MediaAttentionSummary
{
    public int TotalCount { get; init; }

    public IReadOnlyDictionary<MediaAttentionGroup, int> GroupCounts { get; init; } =
        new Dictionary<MediaAttentionGroup, int>();
}

public sealed class MediaAttentionItem
{
    public MediaAttentionKind Kind { get; init; }

    public MediaAttentionGroup Group { get; init; }

    public Guid? MediaFileId { get; init; }

    public Guid? MediaItemId { get; init; }

    public string Title { get; init; } = string.Empty;

    public string? Path { get; init; }

    public string? Message { get; init; }

    public string ReasonCode { get; init; } = "attention.unknown";

    public string EvidenceJson { get; init; } = "{}";

    public MediaOrganizationConfidence Confidence { get; init; }

    public DateTimeOffset DateCreated { get; init; }
}
