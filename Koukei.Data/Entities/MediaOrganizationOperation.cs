using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public sealed class MediaOrganizationOperation
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public MediaOrganizationOperationKind Kind { get; set; }

    public MediaOrganizationOperationStatus Status { get; set; }

    public Guid? RelatedOperationId { get; set; }

    public string? Description { get; set; }

    public int AppliedCount { get; set; }

    public int ExcludedCount { get; set; }

    public DateTimeOffset DateCreated { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<MediaOrganizationOperationItem> Items { get; set; } = [];

    public ICollection<MediaOrganizationOperationStructure> Structures { get; set; } = [];
}
