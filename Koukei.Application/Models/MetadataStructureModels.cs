namespace Koukei.Application.Models;

public enum MetadataStructureEvidenceKind
{
    Unknown = 0,
    ProviderIdentifier = 1,
    ProviderHierarchy = 2,
    ExplicitSeries = 3,
    ProviderSearch = 4
}

public sealed record MetadataStructureLookupRequest
{
    public Guid ItemId { get; init; }

    /// <summary>
    /// Optional reviewed category hint for an unconfirmed OtherAudio/OtherVideo
    /// item. It must remain in the item's detected audio/video family.
    /// </summary>
    public MediaLibraryCategory? ProposedCategory { get; init; }

    /// <summary>Optional parent title hint, such as an embedded album name.</summary>
    public string? StructureName { get; init; }

    public int? Year { get; init; }

    public string? Language { get; init; }

    public string? Region { get; init; }

    public string? ProviderKey { get; init; }

    public int Limit { get; init; } = 10;
}

public sealed record MetadataStructureEvidence
{
    public MetadataStructureEvidenceKind Kind { get; init; }

    public string Description { get; init; } = string.Empty;

    public string? Value { get; init; }
}

/// <summary>
/// A read-only structural candidate. Accepting it requires an explicit media
/// organization preview and commit; the metadata subsystem cannot apply it.
/// </summary>
public sealed record MetadataStructureCandidate
{
    public string ProviderKey { get; init; } = string.Empty;

    public string ExternalId { get; init; } = string.Empty;

    public MediaCollectionKind Kind { get; init; }

    public string Name { get; init; } = string.Empty;

    public string? ParentExternalId { get; init; }

    public int? IndexNumber { get; init; }

    public double Confidence { get; init; }

    public bool IsExactIdentifierMatch { get; init; }

    public IReadOnlyList<MetadataStructureEvidence> Evidence { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];
}
