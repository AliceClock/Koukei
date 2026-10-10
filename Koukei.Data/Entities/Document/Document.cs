using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Document;

public class Document : MediaItem
{
    public override MediaItemKind Kind => MediaItemKind.Document;

    public override MediaType MediaType => MediaType.Document;

}
