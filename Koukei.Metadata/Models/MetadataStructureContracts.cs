namespace Koukei.Metadata.Models;

/// <summary>
/// Structural containers that may be proposed for a playable media item.
/// These values intentionally mirror Koukei's stable collection kinds without
/// creating a dependency from the metadata project to the data or Bus layers.
/// </summary>
public enum MetadataStructureKind
{
    Unknown = 0,
    MusicAlbum = 13,
    AudioBookSeries = 15,
    Radio = 17,
    MovieSeries = 103,
    TvSeason = 105,
    TvSeries = 106
}

public enum MetadataStructureEvidenceKind
{
    Unknown = 0,
    ProviderIdentifier = 1,
    ProviderHierarchy = 2,
    ExplicitSeries = 3,
    ProviderSearch = 4
}

/// <summary>
/// A bounded, privacy-preserving lookup used only to discover possible parent
/// structures. Providers never receive a full local path.
/// </summary>
public sealed record MetadataStructureLookup(
    Guid ItemId,
    MetadataMediaKind MediaKind,
    string? Name,
    string? StructureName = null,
    int? ProductionYear = null,
    string? Language = null,
    string? Region = null,
    IReadOnlyDictionary<string, string>? ExternalIds = null,
    MetadataHierarchyContext? Hierarchy = null,
    int Limit = 10);

public sealed record MetadataStructureEvidence(
    MetadataStructureEvidenceKind Kind,
    string Description,
    string? Value = null);

/// <summary>
/// A provider-owned suggestion. It is deliberately not an apply request and
/// cannot mutate metadata or collection relationships.
/// </summary>
public sealed record MetadataStructureCandidate(
    string ProviderKey,
    string ProviderItemId,
    MetadataStructureKind StructureKind,
    string Name,
    string? ParentProviderItemId = null,
    int? IndexNumber = null,
    double Confidence = 0,
    bool IsExactIdentifierMatch = false,
    IReadOnlyList<MetadataStructureEvidence>? Evidence = null);
