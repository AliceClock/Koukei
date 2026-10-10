namespace Koukei.Data.Entities;

public class Genre : IClassification
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public string? SortName { get; set; }

    public ICollection<ItemGenre> ItemLinks { get; set; } = [];
}
