using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Document.Journal;

public class JournalIssue : SerialIssue
{
    public override MediaItemKind Kind => MediaItemKind.JournalIssue;

    public int? VolumeNumber { get; set; }

    public int? IssueNumber { get; set; }

    public int? Year { get; set; }

}
