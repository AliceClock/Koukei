using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Services;
using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Workspaces;

/// <summary>Stages bytes before the transaction and transfers the complete edited aggregate in its transaction.</summary>
internal sealed class PreviewAggregateTransfer : IDisposable
{
    private readonly ArtworkPreparationScope _leases = new();
    private readonly List<(MediaArtwork Source, PreparedArtworkAsset Asset)> _artwork = [];
    private readonly List<(PersonArtwork Source, PreparedArtworkAsset Asset)> _peopleArtwork = [];
    public static async Task<PreviewAggregateTransfer> PrepareAsync(KoukeiDbContext source, Guid sourceId,
        IServiceProvider destination, CancellationToken token)
    {
        var transfer = new PreviewAggregateTransfer();
        try
        {
            var store = destination.GetRequiredService<IMetadataImageStore>();
            var assets = new ArtworkAssetStore(destination.GetRequiredService<KoukeiDbContext>());
            var images = await source.MediaArtwork.AsNoTracking().Include(a => a.Asset).Where(a => a.ItemId == sourceId).ToArrayAsync(token);
            foreach (var image in images)
            {
                var stored = await store.StoreAsync(new(MetadataImageType.Primary,
                    new Uri(image.Asset.Path ?? new ArtworkAssetStore(source).ResolvePath(image.Asset.RelativePath)), "preview", IsLocal: true), token);
                transfer._artwork.Add((image, transfer._leases.Add(await assets.PrepareAsync(stored.Path, stored.ContentType, stored.Width, stored.Height, token))));
            }
            var personIds = source.ItemPeople.Where(c => c.ItemId == sourceId).Select(c => c.PersonId);
            foreach (var image in await source.PersonArtwork.AsNoTracking().Include(a => a.Asset).Where(a => personIds.Contains(a.PersonId)).ToArrayAsync(token))
            {
                var stored = await store.StoreAsync(new(MetadataImageType.Primary,
                    new Uri(image.Asset.Path ?? new ArtworkAssetStore(source).ResolvePath(image.Asset.RelativePath)), "preview", IsLocal: true), token);
                transfer._peopleArtwork.Add((image, transfer._leases.Add(await assets.PrepareAsync(stored.Path, stored.ContentType, stored.Width, stored.Height, token))));
            }
            return transfer;
        }
        catch { transfer.Dispose(); throw; }
    }

    public async Task ApplyAsync(KoukeiDbContext source, Guid sourceId, KoukeiDbContext destination, Guid targetId, CancellationToken token)
    {
        var sourceItem = await source.MediaItems.AsNoTracking().SingleAsync(i => i.Id == sourceId, token);
        var targetItem = await destination.MediaItems.SingleAsync(i => i.Id == targetId, token);
        targetItem.Disambiguation = sourceItem.Disambiguation;
        targetItem.DateLastRefreshed = sourceItem.DateLastRefreshed;
        var sources = await source.MediaMetadataFieldSources.AsNoTracking().Where(s => s.ItemId == sourceId).ToArrayAsync(token);
        var locks = await source.MediaMetadataFieldLocks.AsNoTracking().Where(s => s.ItemId == sourceId).ToArrayAsync(token);
        destination.MediaMetadataFieldSources.RemoveRange(await destination.MediaMetadataFieldSources.Where(s => s.ItemId == targetId).ToArrayAsync(token));
        destination.MediaMetadataFieldLocks.RemoveRange(await destination.MediaMetadataFieldLocks.Where(s => s.ItemId == targetId).ToArrayAsync(token));
        await destination.SaveChangesAsync(token);
        foreach (var value in sources) destination.MediaMetadataFieldSources.Add(new() {
            ItemId = targetId, Field = value.Field, SourceKind = value.SourceKind, ProviderKey = value.ProviderKey,
            ExternalId = value.ExternalId, PayloadHash = value.PayloadHash, DateApplied = value.DateApplied });
        foreach (var value in locks) destination.MediaMetadataFieldLocks.Add(new() { ItemId = targetId, Field = value.Field, DateLocked = value.DateLocked });

        // Match people by qualified identity or stable ID; names alone never merge ambiguous people.
        var credits = await source.ItemPeople.AsNoTracking().Include(c => c.Person).Where(c => c.ItemId == sourceId).ToArrayAsync(token);
        destination.ItemPeople.RemoveRange(await destination.ItemPeople.Where(c => c.ItemId == targetId).ToArrayAsync(token));
        await destination.SaveChangesAsync(token);
        var mapped = new Dictionary<Guid, Guid>();
        foreach (var credit in credits.OrderBy(c => c.GroupOrder).ThenBy(c => c.SortOrder))
        {
            if (!mapped.TryGetValue(credit.PersonId, out var personId))
            {
                personId = credit.PersonId;
                var profile = await source.Set<CreditMetadataProfile>().AsNoTracking().Include(p => p.Identities).Include(p => p.Links).Include(p => p.Fields)
                    .SingleOrDefaultAsync(p => p.PersonId == credit.PersonId, token);
                foreach (var identity in profile?.Identities ?? [])
                {
                    var match = await destination.Set<CreditExternalIdentity>().AsNoTracking().Where(i => i.ProviderKey == identity.ProviderKey && i.ResourceType == identity.ResourceType && i.ExternalId == identity.ExternalId)
                        .Select(i => i.ProfileId).SingleOrDefaultAsync(token);
                    if (match != Guid.Empty) { personId = await destination.Set<CreditMetadataProfile>().Where(p => p.Id == match).Select(p => p.PersonId).SingleAsync(token) ?? personId; break; }
                }
                if (!await destination.People.AnyAsync(p => p.Id == personId, token))
                {
                    destination.People.Add(new() { Id = personId, Name = credit.Person.Name, SortName = credit.Person.SortName, Disambiguation = credit.Person.Disambiguation });
                    if (profile is not null)
                    {
                        profile.Id = Guid.NewGuid(); profile.PersonId = personId;
                        foreach (var identity in profile.Identities) identity.ProfileId = profile.Id;
                        foreach (var link in profile.Links) link.ProfileId = profile.Id;
                        foreach (var field in profile.Fields) field.ProfileId = profile.Id;
                        destination.Add(profile);
                    }
                    await destination.SaveChangesAsync(token);
                    var personAssets = new ArtworkAssetStore(destination);
                    foreach (var (image, prepared) in _peopleArtwork.Where(a => a.Source.PersonId == credit.PersonId)) {
                        var asset = await personAssets.ResolveAsync(prepared, token);
                        destination.PersonArtwork.Add(new() { PersonId = personId, Asset = asset, AssetId = asset.Id,
                            ImageType = image.ImageType, ImageIndex = image.ImageIndex, BlurHash = image.BlurHash,
                            SourceKind = image.SourceKind, ProviderKey = image.ProviderKey, RemoteUrl = image.RemoteUrl,
                            Language = image.Language, IsUserSelected = image.IsUserSelected, ModifiedAt = image.ModifiedAt });
                    }
                }
                mapped.Add(credit.PersonId, personId);
            }
            destination.ItemPeople.Add(new() { ItemId = targetId, PersonId = personId, Role = credit.Role,
                RoleName = credit.RoleName, RoleNameKey = credit.RoleNameKey, CreditedAs = credit.CreditedAs, GroupOrder = credit.GroupOrder, SortOrder = credit.SortOrder });
        }
        destination.MediaArtwork.RemoveRange(await destination.MediaArtwork.Where(a => a.ItemId == targetId).ToArrayAsync(token));
        await destination.SaveChangesAsync(token);
        var assetStore = new ArtworkAssetStore(destination);
        foreach (var (image, prepared) in _artwork)
        {
            var asset = await assetStore.ResolveAsync(prepared, token);
            destination.MediaArtwork.Add(new() { ItemId = targetId, Asset = asset, AssetId = asset.Id, ImageType = image.ImageType,
                ImageIndex = image.ImageIndex, BlurHash = image.BlurHash, SourceKind = image.SourceKind, ProviderKey = image.ProviderKey,
                RemoteUrl = image.RemoteUrl, Language = image.Language, IsUserSelected = image.IsUserSelected, ModifiedAt = image.ModifiedAt });
        }
        destination.ItemRatings.RemoveRange(await destination.ItemRatings.Where(r => r.ItemId == targetId).ToArrayAsync(token));
        await destination.SaveChangesAsync(token);
        foreach (var rating in await source.ItemRatings.AsNoTracking().Include(r => r.Rating).Where(r => r.ItemId == sourceId).ToArrayAsync(token)) {
            var targetRating = await destination.Ratings.SingleOrDefaultAsync(r => r.Source == rating.Rating.Source, token);
            if (targetRating is null) { targetRating = new() { Source = rating.Rating.Source }; destination.Ratings.Add(targetRating); }
            destination.ItemRatings.Add(new() { ItemId = targetId, Rating = targetRating, RatingId = targetRating.Id, Value = rating.Value });
        }
        var versions = await source.MediaVersions.AsNoTracking().Where(v => v.ItemId == sourceId).ToArrayAsync(token);
        var targetVersions = await destination.MediaVersions.Where(v => v.ItemId == targetId).ToArrayAsync(token);
        foreach (var version in targetVersions)
            if (versions.FirstOrDefault(v => v.Id == version.Id) is { } original)
            { version.MediaClass = original.MediaClass; version.Name = original.Name; version.Edition = original.Edition; version.IsDefault = original.IsDefault; }
        await destination.SaveChangesAsync(token);
    }
    public void Dispose() => _leases.Dispose();
}
