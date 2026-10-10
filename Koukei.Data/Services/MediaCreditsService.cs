using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

/// <summary>Read-only projections over persisted credit relationships, including collection owners.</summary>
internal sealed class MediaCreditsService(KoukeiDbContext context)
{
    public Task<PagedResult<CreditIdentity>> SearchAsync(bool people, CreditDirectoryQuery query, CancellationToken token = default) =>
        DataReadSnapshot.RunAsync(context, () => SearchCoreAsync(people, query, token), token);

    public Task<CreditIdentity?> GetAsync(bool people, Guid id, CancellationToken token = default) =>
        DataReadSnapshot.RunAsync(context, () => GetCoreAsync(people, id, token), token);

    public Task<PagedResult<CreditWork>> GetWorksAsync(bool people, Guid id, CreditWorksQuery query, CancellationToken token = default) =>
        DataReadSnapshot.RunAsync(context, () => GetWorksCoreAsync(people, id, query, token), token);

    private IQueryable<CreditIdentity> Identities(bool people) => people
        ? context.People.AsNoTracking().Select(person => new CreditIdentity
        {
            Id = person.Id, Name = person.Name, SortName = person.SortName, Disambiguation = person.Disambiguation,
            WorkCount = person.ItemLinks.Select(link => link.ItemId).Distinct().Count(),
            ImagePath = person.Images
                .Where(image => image.Asset != null &&
                    (image.ImageType == LinkedImageType.Primary || image.ImageType == LinkedImageType.Thumb))
                .OrderBy(image => image.ImageType == LinkedImageType.Primary ? 0 : 1)
                .ThenBy(image => image.ImageIndex).ThenBy(image => image.Id)
                .Select(image => image.Asset.RelativePath).FirstOrDefault()
        })
        : context.Studios.AsNoTracking().Select(studio => new CreditIdentity
        {
            Id = studio.Id, Name = studio.Name, SortName = studio.SortName, Disambiguation = studio.Disambiguation,
            WorkCount = studio.ItemLinks.Select(link => link.ItemId).Distinct().Count(),
            ImagePath = studio.Images
                .Where(image => image.Asset != null &&
                    (image.ImageType == LinkedImageType.Logo || image.ImageType == LinkedImageType.Primary || image.ImageType == LinkedImageType.Thumb))
                .OrderBy(image => image.ImageType == LinkedImageType.Logo ? 0 : image.ImageType == LinkedImageType.Primary ? 1 : 2)
                .ThenBy(image => image.ImageIndex).ThenBy(image => image.Id)
                .Select(image => image.Asset.RelativePath).FirstOrDefault()
        });

    private async Task<PagedResult<CreditIdentity>> SearchCoreAsync(bool people, CreditDirectoryQuery query, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var cursor = CreditDirectoryCursor.Read(people, query);
        var items = Identities(people);
        if (!query.IncludeUnlinked) items = items.Where(item => item.WorkCount > 0);
        if (!string.IsNullOrWhiteSpace(query.SearchText))
        {
            var matches = SqliteSearchIndex.Match(context, people ? "People" : "Studios", query.SearchText);
            items = items.Where(item => matches.Contains(item.Id));
        }
        var count = cursor?.Total ?? await items.CountAsync(token);
        if (cursor is not null) items = cursor.Apply(items, query);
        var ordered = query.SortByWorkCount
            ? query.Descending ? items.OrderByDescending(item => item.WorkCount) : items.OrderBy(item => item.WorkCount)
            : query.Descending ? items.OrderByDescending(item => item.SortName ?? item.Name) : items.OrderBy(item => item.SortName ?? item.Name);
        var skip = cursor?.Offset ?? 0;
        var take = Math.Clamp(query.Take, 1, 200);
        var page = await ordered.ThenBy(item => item.SortName ?? item.Name).ThenBy(item => item.Id)
            .Take(take + 1).ToListAsync(token);
        var hasMore = page.Count > take;
        if (hasMore) page.RemoveAt(page.Count - 1);
        foreach (var item in page)
            if (item.ImagePath is not null) item.ImagePath = new ArtworkAssetStore(context).ResolvePath(item.ImagePath);
        if (people) await PopulateRolesAsync(page, token);
        return new() { Items = page, TotalCount = count, Skip = skip, Take = take,
            NextCursor = hasMore ? CreditDirectoryCursor.Create(people, query, page[^1], count, skip + page.Count) : null };
    }

    private async Task<CreditIdentity?> GetCoreAsync(bool people, Guid id, CancellationToken token = default)
    {
        var result = await Identities(people).SingleOrDefaultAsync(item => item.Id == id, token);
        if (result?.ImagePath is not null) result.ImagePath = new ArtworkAssetStore(context).ResolvePath(result.ImagePath);
        if (people && result is not null) await PopulateRolesAsync([result], token);
        if (result is not null && await new CreditMetadataStore(context).ReadAsync(people, id, token) is { } profile)
        {
            result.Overview = profile.Overview;
            result.BackgroundPath = profile.BackgroundPath;
            result.Links = profile.Links;
        }
        return result;
    }

    private async Task<PagedResult<CreditWork>> GetWorksCoreAsync(bool people, Guid id, CreditWorksQuery query, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var cursor = CreditWorksCursor.Read(people, id, query);
        var items = FilterWorks(people, id, query);
        var count = cursor?.Total ?? await items.CountAsync(token);
        var skip = cursor?.Offset ?? 0;
        var take = Math.Clamp(query.Take, 1, 200);
        if (cursor is not null) items = cursor.Apply(items);
        var keys = await items.OrderByDescending(item => item.ProductionYear)
            .ThenBy(item => item.ForcedSortName ?? item.SortName ?? item.Name).ThenBy(item => item.Id)
            .Take(take + 1)
            .Select(item => new CreditWorkPageKey(item.Id, item.ProductionYear, item.ForcedSortName ?? item.SortName ?? item.Name))
            .ToListAsync(token);
        var hasMore = keys.Count > take;
        if (hasMore) keys.RemoveAt(keys.Count - 1);
        var ids = keys.Select(item => item.Id).ToArray();
        var cards = ids.Length == 0 ? new Dictionary<Guid, CreditWorkCard>() : await context.MediaItems.AsNoTracking()
            .Where(item => ids.Contains(item.Id))
            .Select(item => new CreditWorkCard(item.Id, item.Name, item.ProductionYear, EF.Property<MediaItemKind>(item, "ItemKind"),
                item.Artwork.Where(image => image.ImageType == LinkedImageType.Primary || image.ImageType == LinkedImageType.Thumb)
                    .OrderBy(image => image.ImageType == LinkedImageType.Primary ? 0 : 1).ThenBy(image => image.ImageIndex).ThenBy(image => image.Id)
                    .Select(image => image.Asset.RelativePath).FirstOrDefault(),
                item.Images.Where(image => image.ImageType == LinkedImageType.Thumb && image.MediaFile != null && image.MediaFile.Path != "")
                    .OrderBy(image => image.ImageIndex).ThenBy(image => image.Id).Select(image => image.MediaFile!.Path).FirstOrDefault()))
            .ToDictionaryAsync(item => item.Id, token);
        var assets = new ArtworkAssetStore(context);
        foreach (var card in cards.Values) card.ImagePath = card.AssetPath is null ? card.ThumbnailPath : assets.ResolvePath(card.AssetPath);
        var credits = people && ids.Length > 0
            ? await context.ItemPeople.AsNoTracking().Where(link => link.PersonId == id && ids.Contains(link.ItemId))
                .OrderBy(link => link.SortOrder).ThenBy(link => link.Role).ToListAsync(token)
            : [];
        var byItem = credits.ToLookup(link => link.ItemId);
        return new()
        {
            Items = keys.Where(key => cards.ContainsKey(key.Id)).Select(key => new CreditWork(cards[key.Id], byItem[key.Id].ToArray())).ToArray(),
            TotalCount = count, Skip = skip, Take = take,
            NextCursor = hasMore ? CreditWorksCursor.Create(people, id, query, keys[^1], count, skip + keys.Count) : null
        };
    }

    public async Task<IReadOnlyDictionary<int, int>> GetSectionsAsync(bool people, Guid id, CreditWorksQuery query, CancellationToken token = default)
    {
        var counts = await FilterWorks(people, id, query).GroupBy(item => EF.Property<MediaItemKind>(item, "ItemKind"))
            .Select(group => new { Kind = group.Key, Count = group.Count() }).ToListAsync(token);
        return counts.GroupBy(x => SectionFor(x.Kind)).OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Sum(y => y.Count));
    }

    internal static int SectionFor(MediaItemKind kind) => kind switch
    {
        MediaItemKind.MusicAlbum => 0, MediaItemKind.Music => 1, MediaItemKind.MusicVideo => 2,
        MediaItemKind.MovieSeries => 3, MediaItemKind.Movie => 4, MediaItemKind.TvSeries => 5,
        MediaItemKind.TvSeason => 6, MediaItemKind.TvEpisode => 7, MediaItemKind.VideoRecording => 8,
        MediaItemKind.Video => 9, MediaItemKind.AudioBookSeries => 10, MediaItemKind.AudioBook => 11,
        MediaItemKind.Radio => 12, MediaItemKind.RadioEpisode => 13, MediaItemKind.AudioRecording => 14,
        MediaItemKind.Audio => 15, >= MediaItemKind.Image and < MediaItemKind.Document => 16, _ => 17
    };

    private IQueryable<MediaItem> FilterWorks(bool people, Guid id, CreditWorksQuery query)
    {
        var linkedIds = people
            ? context.ItemPeople.Where(link => link.PersonId == id).Select(link => link.ItemId)
            : context.ItemStudios.Where(link => link.StudioId == id).Select(link => link.ItemId);
        var items = context.MediaItems.AsNoTracking().Where(item => linkedIds.Contains(item.Id));
        if (!string.IsNullOrWhiteSpace(query.SearchText))
        {
            var matches = SqliteSearchIndex.Match(context, "MediaItems", query.SearchText);
            items = items.Where(item => matches.Contains(item.Id));
        }
        items = query.Family switch
        {
            0 => items.Where(item => (int)EF.Property<MediaItemKind>(item, "ItemKind") >= 10 && (int)EF.Property<MediaItemKind>(item, "ItemKind") < 100),
            1 => items.Where(item => (int)EF.Property<MediaItemKind>(item, "ItemKind") >= 100 && (int)EF.Property<MediaItemKind>(item, "ItemKind") < 1000),
            2 => items.Where(item => (int)EF.Property<MediaItemKind>(item, "ItemKind") >= 1000 && (int)EF.Property<MediaItemKind>(item, "ItemKind") < 10000),
            3 => items.Where(item => (int)EF.Property<MediaItemKind>(item, "ItemKind") >= 10000 || (int)EF.Property<MediaItemKind>(item, "ItemKind") < 10),
            null => items,
            _ => throw new ArgumentOutOfRangeException(nameof(query.Family))
        };
        if (query.Section is { } section)
        {
            if (section is < 0 or > 17) throw new ArgumentOutOfRangeException(nameof(query.Section));
            var kinds = Enum.GetValues<MediaItemKind>().Where(kind => SectionFor(kind) == section).ToArray();
            items = items.Where(item => kinds.Contains(EF.Property<MediaItemKind>(item, "ItemKind")));
        }
        return items;
    }

    private async Task PopulateRolesAsync(IReadOnlyList<CreditIdentity> people, CancellationToken token)
    {
        if (people.Count == 0) return;
        var ids = people.Select(person => person.Id).ToArray();
        var roles = await context.ItemPeople.AsNoTracking().Where(link => ids.Contains(link.PersonId))
            .Select(link => new { link.PersonId, link.Role }).Distinct().ToListAsync(token);
        var lookup = roles.ToLookup(link => link.PersonId, link => link.Role);
        foreach (var person in people) person.Roles = lookup[person.Id].OrderBy(role => role).ToArray();
    }
}
