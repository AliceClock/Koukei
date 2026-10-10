namespace Koukei.Application.Models;

/// <summary>Frozen thumbnail target and inventory confirmation; contains no filesystem resources.</summary>
public sealed class ThumbnailPreparedWrite
{
    public Guid ItemId { get; }
    public long ExpectedRevision { get; }
    internal object Payload { get; }
    internal ThumbnailPreparedWrite(Guid itemId, long revision, object payload)
    { ItemId = itemId; ExpectedRevision = revision; Payload = payload; }
}
