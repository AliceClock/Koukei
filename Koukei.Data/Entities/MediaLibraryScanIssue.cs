using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public class MediaLibraryScanIssue
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid MediaLibraryScanId { get; set; }

    public MediaLibraryScan MediaLibraryScan { get; set; } = null!;

    public int Severity { get; set; }

    public int Kind { get; set; }

    public string? Path { get; set; }

    public string Message { get; set; } = string.Empty;

    public DateTimeOffset DateCreated { get; set; } = DateTimeOffset.UtcNow;
}
