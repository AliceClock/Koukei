namespace Koukei.Data.Entities;

/// <summary>A durable, immutable export request, committed with its metadata update.</summary>
public sealed class MediaNfoExport
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ItemId { get; set; }
    public long RequestedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public long? LastAttemptAt { get; set; }
    public int Attempts { get; set; }
}
