using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Video;

public class MusicVideo : Video
{
    public override MediaItemKind Kind => MediaItemKind.MusicVideo;

    public override MediaType MediaType => MediaType.Video;

}
