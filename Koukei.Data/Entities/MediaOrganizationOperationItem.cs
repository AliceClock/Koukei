namespace Koukei.Data.Entities;

public sealed class MediaOrganizationOperationItem
{
    public Guid MediaOrganizationOperationId { get; set; }

    public MediaOrganizationOperation Operation { get; set; } = null!;

    public Guid ItemId { get; set; }

    public string BeforeSnapshotJson { get; set; } = string.Empty;

    public string AfterSnapshotJson { get; set; } = string.Empty;

    public string ExpectedAfterFingerprint { get; set; } = string.Empty;
}
