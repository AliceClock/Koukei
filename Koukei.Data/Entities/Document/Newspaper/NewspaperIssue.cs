using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Document.Newspaper;

public class NewspaperIssue : SerialIssue
{
    public override MediaItemKind Kind => MediaItemKind.NewspaperIssue;

    public int? Day { get; set; }

    public int? Month { get; set; }

    public int? Year { get; set; }

}
