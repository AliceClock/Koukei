using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public sealed class MediaOrganizationResolution
{
    public Guid ItemId { get; set; }

    public MediaItem Item { get; set; } = null!;

    public MediaOrganizationResolutionKind Kind { get; set; }

    public MediaOrganizationResolutionOrigin Origin { get; set; } = MediaOrganizationResolutionOrigin.User;

    public string EvidenceFingerprint { get; set; } = string.Empty;

    public Guid? OperationId { get; set; }

    public DateTimeOffset DateModified { get; set; } = DateTimeOffset.UtcNow;
}
