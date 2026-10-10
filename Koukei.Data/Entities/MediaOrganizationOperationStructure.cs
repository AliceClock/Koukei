using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public sealed class MediaOrganizationOperationStructure
{
    public Guid MediaOrganizationOperationId { get; set; }

    public MediaOrganizationOperation Operation { get; set; } = null!;

    public Guid CollectionId { get; set; }

    public MediaItemKind CollectionKind { get; set; }

    public bool WasCreated { get; set; }

    public string SnapshotJson { get; set; } = string.Empty;

    public string ExpectedFingerprint { get; set; } = string.Empty;
}
