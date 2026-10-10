namespace Koukei.Data.Entities;

/// <summary>One direct containment edge. Order belongs to the edge, never to media identity.</summary>
public sealed class MediaMembership
{
    public static MediaMembership? Create(Guid? parentId) => parentId is null ? null : new() { ParentId = parentId.Value };
    public static MediaMembership? ForParent(MediaItem? parent) => parent is null ? null : new() { ParentId = parent.Id, Parent = parent };
    public Guid ChildId { get; set; }
    public MediaItem Child { get; set; } = null!;
    public Guid ParentId { get; set; }
    public MediaItem Parent { get; set; } = null!;
    public int SortOrder { get; set; }
}
