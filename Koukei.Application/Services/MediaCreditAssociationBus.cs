using Koukei.Application.Models;
using Koukei.Data.Enums;
using Koukei.Data.Dtos;
using Koukei.Data.Services;

namespace Koukei.Application.Services;

internal sealed class MediaCreditAssociationBus(MediaCreditAssociationStore store, MediaContentChangeNotifier changes) : IMediaCreditAssociationBus
{
    public async Task<Models.PagedResult<MediaCreditPersonCandidate>> SearchPeopleAsync(string? search, string? cursor = null, int take = 60, CancellationToken cancellationToken = default)
    {
        var page = await store.SearchAsync(search, cursor, take, cancellationToken);
        return new() { Items = page.Items.Select(x => new MediaCreditPersonCandidate(x.Id, x.Name, x.ImagePath, x.WorkCount, x.Works, x.Identities)).ToArray(),
            NextCursor = page.NextCursor, Skip = page.Skip, Take = page.Take, TotalCount = page.TotalCount };
    }
    public async Task<MediaCreditAssociationEditor> GetEditorAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        try
        {
            var item = await store.ReadAsync(itemId, cancellationToken);
            MediaCreditRole[] suggested = item.Kind switch
            {
                MediaItemKind.MusicAlbum => [MediaCreditRole.AlbumArtist, MediaCreditRole.Composer, MediaCreditRole.Performer],
                MediaItemKind.Music or MediaItemKind.MusicVideo => [MediaCreditRole.Artist, MediaCreditRole.Lyricist, MediaCreditRole.Composer, MediaCreditRole.Performer],
                MediaItemKind.AudioBook or MediaItemKind.AudioBookSeries => [MediaCreditRole.Author, MediaCreditRole.Narrator],
                >= MediaItemKind.Video and < MediaItemKind.Image => [MediaCreditRole.Actor, MediaCreditRole.Director, MediaCreditRole.Writer, MediaCreditRole.Producer],
                >= MediaItemKind.Document => [MediaCreditRole.Author, MediaCreditRole.Translator, MediaCreditRole.Editor, MediaCreditRole.Illustrator],
                _ => [MediaCreditRole.Creator, MediaCreditRole.Artist]
            };
            return new(item.ItemId, item.Name, item.Revision, item.Credits.Select(x => new MediaCreditAssociation(x.PersonId,
                x.Name, x.ImagePath, MediaCreditsBus.ToRole(x.Role), x.RoleName, x.SortOrder, x.CreditedAs, x.CreditId, x.GroupOrder)).ToArray(), suggested, Presentation(item.Kind));
        }
        catch (CreditAssociationException e) { throw new MediaCreditAssociationException(e.Code); }
    }
    internal static CreditPresentationKind Presentation(MediaItemKind kind) => kind switch
    {
        MediaItemKind.MusicAlbum => CreditPresentationKind.Album,
        MediaItemKind.Music or MediaItemKind.MusicVideo => CreditPresentationKind.Music,
        MediaItemKind.AudioBook or MediaItemKind.AudioBookSeries => CreditPresentationKind.AudioBook,
        >= MediaItemKind.Video and < MediaItemKind.Image => CreditPresentationKind.Video,
        >= MediaItemKind.Document => CreditPresentationKind.Book,
        _ => CreditPresentationKind.Other
    };

    public async Task SaveAsync(MediaCreditAssociationSave request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Credits);
        var credits = request.Credits.Select(x => Enum.IsDefined(x.Role) && Enum.TryParse<RoleKind>(x.Role.ToString(), out var role)
            ? new CreditAssociationWrite(x.PersonId, x.NewPersonName, role, x.RoleName, x.CreditedAs, x.CreditId)
            : throw new MediaCreditAssociationException("Invalid")).ToArray();
        var ownsCommit = !store.HasTransaction;
        try { await store.SaveAsync(request.ItemId, request.ExpectedRevision, credits, cancellationToken); }
        catch (CreditAssociationException e) { throw new MediaCreditAssociationException(e.Code); }
        if (ownsCommit) changes.Publish();
    }
}
