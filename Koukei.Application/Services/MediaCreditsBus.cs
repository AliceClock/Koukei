using Koukei.Application.Models;
using Koukei.Data.Services;
using Koukei.Data.Enums;
using CreditData = Koukei.Data.Dtos;

namespace Koukei.Application.Services;

internal sealed class MediaCreditsBus(MediaCreditsService credits) : IMediaCreditsBus
{
    public async Task<IReadOnlyList<MediaCreditSectionCount>> GetSectionsAsync(CreditTarget target, MediaCreditWorksQuery query, CancellationToken cancellationToken = default)
    {
        target.Validate();
        var counts = await credits.GetSectionsAsync(target.Kind == CreditEntityKind.Person, target.EntityId,
            new CreditData.CreditWorksQuery { SearchText = query.SearchText, Family = query.Family is { } family ? (int)family : null }, cancellationToken);
        return counts.Select(x => new MediaCreditSectionCount((MediaCreditSection)x.Key, x.Value)).ToArray();
    }
    public Task<PagedResult<MediaCreditIdentity>> SearchPeopleAsync(MediaCreditDirectoryQuery query, CancellationToken cancellationToken = default) => SearchAsync(true, query, cancellationToken);
    public Task<PagedResult<MediaCreditIdentity>> SearchStudiosAsync(MediaCreditDirectoryQuery query, CancellationToken cancellationToken = default) => SearchAsync(false, query, cancellationToken);
    public async Task<MediaCreditIdentity?> GetPersonAsync(Guid id, CancellationToken cancellationToken = default) => Map(await credits.GetAsync(true, id, cancellationToken));
    public async Task<MediaCreditIdentity?> GetStudioAsync(Guid id, CancellationToken cancellationToken = default) => Map(await credits.GetAsync(false, id, cancellationToken));
    public Task<PagedResult<MediaCreditWork>> GetPersonWorksAsync(Guid id, MediaCreditWorksQuery query, CancellationToken cancellationToken = default) => WorksAsync(true, id, query, cancellationToken);
    public Task<PagedResult<MediaCreditWork>> GetStudioWorksAsync(Guid id, MediaCreditWorksQuery query, CancellationToken cancellationToken = default) => WorksAsync(false, id, query, cancellationToken);

    private async Task<PagedResult<MediaCreditIdentity>> SearchAsync(bool people, MediaCreditDirectoryQuery query, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = await credits.SearchAsync(people, new CreditData.CreditDirectoryQuery
        {
            SearchText = query.SearchText, SortByWorkCount = query.SortByWorkCount, IncludeUnlinked = query.IncludeUnlinked,
            Descending = query.SortDirection == SortDirection.Descending, Cursor = query.Cursor, Take = query.Take
        }, token);
        return new() { Items = page.Items.Select(item => Map(item)!).ToArray(), TotalCount = page.TotalCount, Skip = page.Skip, Take = page.Take, NextCursor = page.NextCursor };
    }

    private async Task<PagedResult<MediaCreditWork>> WorksAsync(bool people, Guid id, MediaCreditWorksQuery query, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = await credits.GetWorksAsync(people, id, new CreditData.CreditWorksQuery
        { SearchText = query.SearchText, Family = query.Family is { } family ? (int)family : null, Section = query.Section is { } section ? (int)section : null, Cursor = query.Cursor, Take = query.Take }, token);
        return new() { Items = page.Items.Select(MapWork).ToArray(), TotalCount = page.TotalCount, Skip = page.Skip, Take = page.Take, NextCursor = page.NextCursor };
    }

    private static MediaCreditIdentity? Map(CreditData.CreditIdentity? item) => item is null ? null : new()
    { Id = item.Id, Name = item.Name, Disambiguation = item.Disambiguation, ImagePath = item.ImagePath, BackgroundPath = item.BackgroundPath, Overview = item.Overview,
        Links = item.Links.Select(x => new CreditExternalLink(x.Label, x.Url)).ToArray(), WorkCount = item.WorkCount, Roles = item.Roles.Select(ToRole).ToArray() };

    private static MediaCreditWork MapWork(CreditData.CreditWork work)
    {
        var item = work.Item;
        var kind = item.Kind;
        var family = (int)kind switch { >= 10 and < 100 => MediaCreditWorkFamily.Audio, >= 100 and < 1000 => MediaCreditWorkFamily.Video, >= 1000 and < 10000 => MediaCreditWorkFamily.Images, _ => MediaCreditWorkFamily.Other };
        var collection = kind switch
        {
            MediaItemKind.MusicAlbum => MediaCollectionKind.MusicAlbum,
            MediaItemKind.AudioBookSeries => MediaCollectionKind.AudioBookSeries,
            MediaItemKind.Radio => MediaCollectionKind.Radio,
            MediaItemKind.MovieSeries => MediaCollectionKind.MovieSeries,
            MediaItemKind.TvSeries => MediaCollectionKind.TvSeries,
            MediaItemKind.TvSeason => MediaCollectionKind.TvSeason,
            _ => MediaCollectionKind.Unknown
        };
        var category = kind switch
        {
            MediaItemKind.MusicAlbum => MediaLibraryCategory.Music,
            MediaItemKind.AudioBookSeries => MediaLibraryCategory.AudioBook,
            MediaItemKind.Radio => MediaLibraryCategory.RadioEpisode,
            MediaItemKind.MovieSeries => MediaLibraryCategory.Movie,
            MediaItemKind.TvSeries or MediaItemKind.TvSeason => MediaLibraryCategory.TvEpisode,
            _ => MediaBusMapper.ToCategory(kind)
        };
        return new()
        {
            Id = item.Id, Name = item.Name, ProductionYear = item.ProductionYear, Family = family,
            Category = category, CollectionKind = collection,
            CanOpenDetails = family is MediaCreditWorkFamily.Audio or MediaCreditWorkFamily.Video,
            ImagePath = item.ImagePath,
            Credits = work.Credits.Select(link => new MediaCredit
            { PersonId = link.PersonId, Role = ToRole(link.Role), RoleName = link.RoleName, CreditedAs = link.CreditedAs, SortOrder = link.SortOrder }).ToArray()
        };
    }

    internal static MediaCreditRole ToRole(RoleKind role) => Enum.TryParse<MediaCreditRole>(role.ToString(), out var result) ? result : MediaCreditRole.Unknown;
}
