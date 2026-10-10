using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Audio.AudioBook;

public class AudioBook : Audio
{
    public override MediaItemKind Kind => MediaItemKind.AudioBook;

    public DateOnly? ReleaseDate { get; set; }

    public int? VolumeNumber { get; set; } = 0;

}
