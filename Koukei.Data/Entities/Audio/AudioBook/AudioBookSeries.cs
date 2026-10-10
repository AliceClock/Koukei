using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Audio.AudioBook;

public class AudioBookSeries : Folder<AudioBook>
{
    public override MediaItemKind Kind => MediaItemKind.AudioBookSeries;

}
