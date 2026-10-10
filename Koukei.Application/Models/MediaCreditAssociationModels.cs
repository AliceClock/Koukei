namespace Koukei.Application.Models;

public sealed record MediaCreditPersonCandidate(Guid Id, string Name, string? ImagePath, int WorkCount,
    IReadOnlyList<string> Works, IReadOnlyList<string> Identities);
public sealed record MediaCreditAssociation(Guid PersonId, string Name, string? ImagePath,
    MediaCreditRole Role, string? RoleName, int SortOrder, string? CreditedAs = null, Guid CreditId = default, int GroupOrder = 0);
public sealed record MediaCreditAssociationEditor(Guid ItemId, string Name, long Revision,
    IReadOnlyList<MediaCreditAssociation> Credits, IReadOnlyList<MediaCreditRole> SuggestedRoles,
    CreditPresentationKind PresentationKind = CreditPresentationKind.Other);
public enum CreditPresentationKind { Other, Album, Music, Video, Book, AudioBook }
public sealed record MediaCreditAssociationEntry(Guid PersonId, string? NewPersonName, MediaCreditRole Role, string? RoleName, string? CreditedAs = null, Guid? CreditId = null);
public sealed record MediaCreditAssociationSave(Guid ItemId, long ExpectedRevision,
    IReadOnlyList<MediaCreditAssociationEntry> Credits);
public sealed class MediaCreditAssociationException(string code) : InvalidOperationException(code)
{
    public string Code { get; } = code;
}
