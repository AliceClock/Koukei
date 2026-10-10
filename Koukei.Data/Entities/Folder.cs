using Koukei.Data.Enums;
using System.ComponentModel.DataAnnotations.Schema;

namespace Koukei.Data.Entities;

public abstract class Folder<T> : MediaItem where T : MediaItem
{
    [NotMapped]
    public List<T> LinkedChildren { get; set; } = [];

    public override MediaItemKind Kind => MediaItemKind.Folder;

    public override bool IsFolder => true;
}
