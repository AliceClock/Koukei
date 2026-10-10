using Koukei.Data.Enums;
using System.ComponentModel.DataAnnotations.Schema;

namespace Koukei.Data.Entities.Audio;

public class Audio : MediaItem
{
    public override MediaItemKind Kind => MediaItemKind.Audio;

    public override MediaType MediaType => MediaType.Audio;


    public string? AlbumTitle { get; set; }

    [NotMapped]
    public ICollection<AudioStreamInfo> AudioStreams { get; set; } = [];
}
