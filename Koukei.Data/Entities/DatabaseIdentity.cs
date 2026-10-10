namespace Koukei.Data.Entities;

public sealed class DatabaseIdentity
{
    public int Id { get; set; } = 1;
    public Guid OriginId { get; set; } = Guid.NewGuid();
}
