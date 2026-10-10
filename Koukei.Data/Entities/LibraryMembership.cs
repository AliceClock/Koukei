namespace Koukei.Data.Entities;

/// <summary>An explicit library inclusion; neither names nor file locations imply membership.</summary>
public sealed class LibraryMembership
{
    public Guid LibraryId { get; set; }
    public MediaLibrary Library { get; set; } = null!;
    public Guid ItemId { get; set; }
    public MediaItem Item { get; set; } = null!;
    public DateTimeOffset DateAdded { get; set; } = DateTimeOffset.UtcNow;
}
