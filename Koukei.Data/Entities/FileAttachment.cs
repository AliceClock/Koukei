using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

/// <summary>Usage of a physical sidecar by another physical file.</summary>
public sealed class FileAttachment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerFileId { get; set; }
    public MediaFile OwnerFile { get; set; } = null!;
    public Guid AttachmentFileId { get; set; }
    public MediaFile AttachmentFile { get; set; } = null!;
    public MediaFileRole Role { get; set; }
    public int SortOrder { get; set; }
}
