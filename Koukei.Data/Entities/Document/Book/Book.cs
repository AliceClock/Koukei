using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Document.Book;

public class Book : Document
{
    public override MediaItemKind Kind => MediaItemKind.Book;

    public DateOnly? PublicationDate { get; set; }

    public int? VolumeNumber { get; set; } = 0;

    public string? Isbn { get; set; }
}
