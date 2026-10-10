using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Audio.Music;

public class MusicAlbum : Folder<Music>
{
    public override MediaItemKind Kind => MediaItemKind.MusicAlbum;

    public DateTimeOffset? ReleaseDate { get; set; }
}