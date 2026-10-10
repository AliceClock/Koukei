using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Document.Journal;

public class Journal : Serial<JournalIssue>
{
    public override MediaItemKind Kind => MediaItemKind.Journal;
}