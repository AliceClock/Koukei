namespace Koukei.Data.Entities;

public sealed class VersionPart
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid VersionId { get; set; }
    public MediaVersion Version { get; set; } = null!;
    public Guid FileId { get; set; }
    public MediaFile File { get; set; } = null!;
    public int SortOrder { get; set; }
    public Enums.MediaFileAssociationSource AssociationSource { get; set; }
    public Enums.MediaOrganizationConfidence AssociationConfidence { get; set; }
}
