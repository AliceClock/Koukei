using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Video.TV;

public class TvSeason : Folder<TvEpisode>
{
    public override MediaItemKind Kind => MediaItemKind.TvSeason;

    public List<DayOfWeek> AirDays { get; set; } = [];

    public TimeOnly? AirTime { get; set; }
}
