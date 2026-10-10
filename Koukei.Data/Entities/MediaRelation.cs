using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

/// <summary>A directed relationship between independent works, never a containment edge.</summary>
public sealed class MediaRelation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourceId { get; set; }
    public MediaItem Source { get; set; } = null!;
    public Guid TargetId { get; set; }
    public MediaItem Target { get; set; } = null!;
    public MediaRelationKind Kind { get; set; }
    public int SortOrder { get; set; }
}
