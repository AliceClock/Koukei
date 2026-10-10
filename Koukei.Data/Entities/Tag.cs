namespace Koukei.Data.Entities;

public class Tag : IClassification
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public string? SortName { get; set; }

    public ICollection<ItemTag> ItemLinks { get; set; } = [];
}
