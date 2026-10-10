namespace Koukei.Data.Entities;

/// <summary>Resume state belongs to a version and an explicit part, never to a shared physical file.</summary>
public sealed class UserMediaVersionState
{
    public Guid VersionId { get; set; }
    public MediaVersion Version { get; set; } = null!;
    public Guid PartId { get; set; }
    public VersionPart Part { get; set; } = null!;
    public long? PlaybackPositionTicks { get; set; }
    public int PlayCount { get; set; }
    public DateTimeOffset? LastPlayedAt { get; set; }
    public DateTimeOffset? LastOpenedAt { get; set; }
    public DateTimeOffset DateModified { get; set; } = DateTimeOffset.UtcNow;
}
