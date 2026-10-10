using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public class ItemPerson
{
    public Guid CreditId { get; set; } = Guid.NewGuid();

    public Guid ItemId { get; set; }

    public MediaItem Item { get; set; } = null!;

    public Guid PersonId { get; set; }

    public Person Person { get; set; } = null!;

    public RoleKind Role { get; set; } = RoleKind.Unknown;

    /// <summary>
    /// Provider supplied character name or crew job. This complements the stable
    /// role enum, which is intentionally kept compact for querying.
    /// </summary>
    public string? RoleName { get; set; }

    public string? CreditedAs { get; set; }

    public string RoleNameKey { get; set; } = string.Empty;

    public int GroupOrder { get; set; }

    public int SortOrder { get; set; }
}
