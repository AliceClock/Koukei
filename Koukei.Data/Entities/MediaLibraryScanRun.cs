using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public class MediaLibraryScanRun
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid MediaLibraryId { get; set; }

    public MediaLibrary MediaLibrary { get; set; } = null!;

    public int Trigger { get; set; }

    public int Mode { get; set; }

    public MediaLibraryScanStatus Status { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public string? ErrorMessage { get; set; }

    public ICollection<MediaLibraryScan> RootScans { get; set; } = [];
}
