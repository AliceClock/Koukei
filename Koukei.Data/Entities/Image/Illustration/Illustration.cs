using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Image.Illustration;

public class Illustration : Image
{
    public override MediaItemKind Kind => MediaItemKind.Illustration;
}