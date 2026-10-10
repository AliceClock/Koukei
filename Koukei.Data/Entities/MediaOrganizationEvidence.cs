namespace Koukei.Data.Entities;

public sealed class MediaOrganizationEvidence
{
    public Guid ItemId { get; set; }

    public MediaItem Item { get; set; } = null!;

    public string Fingerprint { get; set; } = string.Empty;

    public string PayloadJson { get; set; } = "{}";

    public DateTimeOffset DateObserved { get; set; } = DateTimeOffset.UtcNow;
}
