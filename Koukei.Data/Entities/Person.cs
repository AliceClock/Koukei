namespace Koukei.Data.Entities;

public class Person
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string? Disambiguation { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? SortName { get; set; }

    public ICollection<PersonArtwork> Images { get; set; } = [];

    public ICollection<ItemPerson> ItemLinks { get; set; } = [];
}
