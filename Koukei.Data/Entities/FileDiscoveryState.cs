namespace Koukei.Data.Entities;

/// <summary>The latest scan observation of a file, not ownership or media inclusion.</summary>
public sealed class FileDiscoveryState
{
    public Guid FileId { get; set; }
    public MediaFile File { get; set; } = null!;
    public Guid? LibraryId { get; set; }
    public MediaLibrary? Library { get; set; }
    public Guid? RootId { get; set; }
    public MediaLibraryRoot? Root { get; set; }
    public Guid? ScanId { get; set; }
    public MediaLibraryScan? Scan { get; set; }
}
