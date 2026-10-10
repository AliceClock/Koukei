using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Image;

public class Image : MediaItem
{
    public override MediaItemKind Kind => MediaItemKind.Image;

    public override MediaType MediaType => MediaType.Image;

}
