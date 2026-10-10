using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Document;

public class SerialIssue : Document
{
    public override MediaItemKind Kind => MediaItemKind.SerialIssue;

    public DateTime PublicationDate { get; set; } = DateTime.UtcNow;

}