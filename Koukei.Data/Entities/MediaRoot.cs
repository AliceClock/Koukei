using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

/// <summary>Read-only projection of the terminal ancestor, calculated by a recursive SQL view.</summary>
public sealed class MediaRoot
{
    public Guid ItemId { get; private set; }
    public Guid? RootId { get; private set; }
    public MediaItemKind Kind { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public MediaItem? Root { get; private set; }
}
