using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Image.Illustration;

public class IllustrationCollection : Folder<Illustration>
{
    public override MediaItemKind Kind => MediaItemKind.Artbook;
}