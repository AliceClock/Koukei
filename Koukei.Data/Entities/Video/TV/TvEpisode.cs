using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Video.TV;

public class TvEpisode : Video
{
    public override MediaItemKind Kind => MediaItemKind.TvEpisode;

    public string? EpisodeNumberText { get; set; }
    public string? EpisodeType { get; set; }
    public int? AirsBeforeSeasonNumber { get; set; }
    public int? AirsBeforeEpisodeNumber { get; set; }
    public int? AirsAfterSeasonNumber { get; set; }
    public int? AirsAfterEpisodeNumber { get; set; }

    public DateTimeOffset? PremiereDate { get; set; }
}
