using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Document.Magazine;

public class MagazineIssue : SerialIssue
{
    public override MediaItemKind Kind => MediaItemKind.MagazineIssue;

    public int? IssueNumber { get; set; }

    public int? Year { get; set; }

}
