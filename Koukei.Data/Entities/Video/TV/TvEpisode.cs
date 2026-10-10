using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Video.TV;

public class TvEpisode : Video
{
    public override MediaItemKind Kind => MediaItemKind.TvEpisode;

    public DateTimeOffset? PremiereDate { get; set; }
}
