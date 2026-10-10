using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Audio.Music;

public class Music : Audio
{
    public override MediaItemKind Kind => MediaItemKind.Music;

    public DateOnly? ReleaseDate { get; set; }

    public int? TrackNumber { get; set; } = 0;

}
