using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Video.Movie;

public class Movie : Video
{
    public override MediaItemKind Kind => MediaItemKind.Movie;

    public DateOnly? PremiereDate { get; set; }

}
