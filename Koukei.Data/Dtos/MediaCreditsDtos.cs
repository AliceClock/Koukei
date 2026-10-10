using Koukei.Data.Entities;
using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

internal sealed class CreditDirectoryQuery
{
    public bool IncludeUnlinked { get; init; }
    public string? SearchText { get; init; }
    public bool SortByWorkCount { get; init; }
    public bool Descending { get; init; }
    public string? Cursor { get; init; }
    public int Take { get; init; } = 60;
}

internal sealed class CreditWorksQuery
{
    public string? Cursor { get; init; }
    public string? SearchText { get; init; }
    // Null = all; 0 = audio, 1 = video, 2 = images, 3 = documents/other.
    public int? Family { get; init; }
    public int? Section { get; init; }
    public int Take { get; init; } = 60;
}

internal sealed class CreditIdentity
{
    public string? Disambiguation { get; init; }
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? SortName { get; init; }
    public string? ImagePath { get; set; }
    public string? Overview { get; set; }
    public string? BackgroundPath { get; set; }
    public IReadOnlyList<CreditLinkValue> Links { get; set; } = [];
    public int WorkCount { get; init; }
    public IReadOnlyList<RoleKind> Roles { get; set; } = [];
}

internal sealed record CreditWorkCard(Guid Id, string Name, int? ProductionYear, MediaItemKind Kind, string? AssetPath, string? ThumbnailPath)
{
    public string? ImagePath { get; set; }
}
internal sealed record CreditWork(CreditWorkCard Item, IReadOnlyList<ItemPerson> Credits);
