using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

internal sealed record CreditPersonCandidate(Guid Id, string Name, string? ImagePath, int WorkCount,
    IReadOnlyList<string> Works, IReadOnlyList<string> Identities);
internal sealed record CreditAssociationValue(Guid PersonId, string Name, string? ImagePath,
    RoleKind Role, string? RoleName, int SortOrder, string? CreditedAs = null, Guid CreditId = default, int GroupOrder = 0);
internal sealed record CreditAssociationEditor(Guid ItemId, string Name, MediaItemKind Kind,
    long Revision, IReadOnlyList<CreditAssociationValue> Credits);
internal sealed record CreditAssociationWrite(Guid PersonId, string? NewPersonName, RoleKind Role, string? RoleName, string? CreditedAs = null, Guid? CreditId = null);

internal sealed class CreditAssociationException(string code) : InvalidOperationException(code)
{
    public string Code { get; } = code;
}
