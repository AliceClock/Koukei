using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public class MediaLibrary
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public long Revision { get; set; }

    public string? Disambiguation { get; set; }

    public string Name { get; set; } = string.Empty;

    public MediaItemKind ItemKind { get; set; } = MediaItemKind.Unknown;

    public bool IsEnabled { get; set; } = true;

    public bool ScanOnStartup { get; set; }

    public bool EnableRealtimeMonitoring { get; set; }

    // Retained as an integer solely so existing databases remain readable after
    // the managed-source feature was removed.
    public int ConfigurationStatus { get; set; }

    public DateTimeOffset DateCreated { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? DateLastSaved { get; set; }

    public DateTimeOffset? ContentTypeLockedAt { get; set; }

    public ICollection<MediaLibraryRoot> Roots { get; set; } = [];

    public ICollection<LibraryMembership> Memberships { get; set; } = [];

    public ICollection<FileDiscoveryState> DiscoveredFiles { get; set; } = [];

    public ICollection<MediaLibraryScanRun> ScanRuns { get; set; } = [];

    public MediaLibraryMetadataOptions? MetadataOptions { get; set; }

    public ICollection<MetadataRefreshJob> MetadataRefreshJobs { get; set; } = [];
}
