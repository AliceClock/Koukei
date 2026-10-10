namespace Koukei.Application.Models;

public sealed record MediaCreditName(Guid PersonId, string Name, string DisplayName);
public sealed record MediaCreditGroup(MediaCreditRole Role, IReadOnlyList<MediaCreditName> People)
{
    public string DisplayText => string.Join(", ", People.Select(person => person.DisplayName));
}

public static class MediaCreditPresentation
{
    public static IReadOnlyList<MediaCreditGroup> Group(IEnumerable<MediaCreditAssociation> credits) =>
        Group(credits.Select(value => new MediaCredit
        {
            PersonId = value.PersonId, Name = value.Name, CreditedAs = value.CreditedAs,
            Role = value.Role, RoleName = value.RoleName, SortOrder = value.SortOrder, ImagePath = value.ImagePath
        }));
    public static IReadOnlyList<MediaCreditGroup> Group(IEnumerable<MediaCredit> credits) => credits
        .OrderBy(x => x.SortOrder).GroupBy(x => x.Role)
        .Select(group => new MediaCreditGroup(group.Key, group.DistinctBy(x => x.PersonId)
            .Select(x => new MediaCreditName(x.PersonId, x.Name, x.DisplayName)).ToArray())).ToArray();

    public static CreditPresentationKind Kind(MetadataMediaKind kind) => kind switch
    {
        MetadataMediaKind.MusicAlbum => CreditPresentationKind.Album,
        MetadataMediaKind.MusicTrack or MetadataMediaKind.MusicVideo => CreditPresentationKind.Music,
        MetadataMediaKind.AudioBook or MetadataMediaKind.AudioBookSeries => CreditPresentationKind.AudioBook,
        MetadataMediaKind.Book or MetadataMediaKind.BookSeries => CreditPresentationKind.Book,
        >= MetadataMediaKind.OtherVideo and <= MetadataMediaKind.TvSeries => CreditPresentationKind.Video,
        _ => CreditPresentationKind.Other
    };
}
