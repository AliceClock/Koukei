using System.Collections.Frozen;
using System.Collections.Immutable;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed class CreditMetadataStore(KoukeiDbContext context)
{
    private string DatabaseKey => context.Database.GetDbConnection().DataSource is "" or ":memory:"
        ? ":memory:" : Path.GetFullPath(context.Database.GetDbConnection().DataSource);
    internal bool HasTransaction => context.Database.CurrentTransaction is not null;
    public async Task<CreditProfileValue?> ReadAsync(bool person, Guid id, CancellationToken token = default)
    {
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(token) : null;
        var name = person ? await context.People.Where(x => x.Id == id).Select(x => x.Name).SingleOrDefaultAsync(token)
            : await context.Studios.Where(x => x.Id == id).Select(x => x.Name).SingleOrDefaultAsync(token);
        if (name is null) return null;
        var profile = await Profiles(person, id).AsNoTracking().Include(x => x.Links).Include(x => x.Identities)
            .Include(x => x.Fields).AsSplitQuery().SingleOrDefaultAsync(token);
        var images = await Images(person, id).AsNoTracking().Include(x => x.Asset).ToListAsync(token);
        string? Image(params LinkedImageType[] types) => images.Where(x => types.Contains(x.ImageType))
            .OrderBy(x => Array.IndexOf(types, x.ImageType)).ThenBy(x => x.ImageIndex).ThenBy(x => x.Id)
            .Select(x => x.Asset.Path).FirstOrDefault();
        var fields = profile?.Fields.OrderBy(x => x.Field).Select(x => new CreditFieldValue(x.Field, x.IsLocked, x.IsManual, x.ProviderKey)).ToList() ?? [];
        foreach (var field in new[] { 2, 3 })
            if (fields.All(x => x.Field != field) && images.Any(x =>
                (field == 3 ? x.ImageType is LinkedImageType.Banner or LinkedImageType.Backdrop : x.ImageType is LinkedImageType.Primary or LinkedImageType.Logo or LinkedImageType.Thumb)
                && (x.IsUserSelected || x.SourceKind == MetadataImageSourceKind.User)))
                fields.Add(new(field, false, true, null));
        return new(name, profile?.Revision ?? 0, profile?.Overview,
            person ? Image(LinkedImageType.Primary, LinkedImageType.Thumb) : Image(LinkedImageType.Logo, LinkedImageType.Primary, LinkedImageType.Thumb),
            Image(LinkedImageType.Banner, LinkedImageType.Backdrop),
            profile?.Links.OrderBy(x => x.SortOrder).Select(x => new CreditLinkValue(x.Label, x.Url)).ToArray() ?? [],
            profile?.Identities.Select(x => new CreditProviderIdentity(x.ProviderKey, x.ResourceType, x.ExternalId, x.CanonicalUrl)).ToArray() ?? [],
            fields.OrderBy(x => x.Field).ToArray());
    }

    public async Task<PreparedCreditProfileWrite> PrepareAsync(bool person, Guid id, CreditProfileWrite write, CancellationToken token = default)
    {
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before changing credit metadata.");
        write = write with { ChangedFields = write.ChangedFields.ToFrozenSet(), Links = write.Links.ToImmutableArray(),
            Locks = write.Locks.ToFrozenDictionary() };
        if (write.Identity is { } identityValue)
        {
            static string Required(string value, int limit)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
                var normalized = value.Trim();
                if (normalized.Length > limit) throw new ArgumentException("Source identity exceeds its storage limit.");
                return normalized;
            }
            write = write with { Identity = identityValue with
            {
                ProviderKey = Required(identityValue.ProviderKey, 128).ToLowerInvariant(),
                ResourceType = Required(identityValue.ResourceType, 128).ToLowerInvariant(),
                ExternalId = Required(identityValue.ExternalId, 512)
            } };
        }
        if (write.ChangedFields.Any(x => x is < 0 or > 3) || write.Locks.Keys.Any(x => x is < 0 or > 3))
            throw new ArgumentException("Unknown credit metadata field.");
        foreach (var link in write.Links)
            if (string.IsNullOrWhiteSpace(link.Label) || !Uri.TryCreate(link.Url, UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http"))
                throw new ArgumentException("External links require a label and an HTTP(S) URL.");
        var assets = new ArtworkAssetStore(context);
        var before = await ReadAsync(person, id, token) ?? throw new KeyNotFoundException("Credit entity was deleted.");
        if (before.Revision != write.ExpectedRevision) throw new InvalidOperationException("Credit metadata changed; reload before saving.");
        async Task<PreparedArtworkAsset?> Prepare(int field, CreditImageValue? image) =>
            image is null || !write.ChangedFields.Contains(field) ||
            (write.Identity is not null && !write.OverwriteProtected && before.Fields.Any(x => x.Field == field && (x.IsLocked || x.IsManual)))
                ? null : await assets.PrepareAsync(image.Path, image.ContentType, image.Width, image.Height, token);
        var databaseId = await context.DatabaseIdentities.AsNoTracking().Select(x => x.OriginId).SingleAsync(token);
        var portrait = await Prepare(2, write.Portrait);
        try
        {
            var background = await Prepare(3, write.Background);
            return new(person, id, assets.Root, databaseId, DatabaseKey, write, portrait, background);
        }
        catch { portrait?.Dispose(); throw; }
    }

    public async Task SaveAsync(bool person, Guid id, CreditProfileWrite write, CancellationToken token = default)
    {
        using var prepared = await PrepareAsync(person, id, write, token);
        await SavePreparedAsync(prepared, token);
    }

    public async Task SavePreparedAsync(PreparedCreditProfileWrite prepared, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        using var use = prepared.Acquire();
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before changing credit metadata.");
        var assets = new ArtworkAssetStore(context);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (!comparer.Equals(Path.GetFullPath(assets.Root), Path.GetFullPath(prepared.AssetRoot)))
            throw new InvalidOperationException("Prepared images belong to another asset store.");
        if (!comparer.Equals(DatabaseKey, prepared.DatabaseKey) || prepared.DatabaseId !=
            await context.DatabaseIdentities.AsNoTracking().Select(x => x.OriginId).SingleAsync(token))
            throw new InvalidOperationException("Prepared credit metadata belongs to another database.");
        context.ChangeTracker.Clear();
        var person = prepared.Person; var id = prepared.EntityId; var write = prepared.Request;
        var portrait = prepared.Portrait; var background = prepared.Background;
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "credit_metadata_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            var current = await ReadAsync(person, id, token) ?? throw new KeyNotFoundException("Credit entity was deleted.");
            var profile = await Profiles(person, id).Include(x => x.Links).Include(x => x.Identities).Include(x => x.Fields)
                .AsSplitQuery().SingleOrDefaultAsync(token);
            if ((profile?.Revision ?? 0) != write.ExpectedRevision) throw new InvalidOperationException("Credit metadata changed; reload before saving.");
            if (profile is null)
            {
                profile = new() { PersonId = person ? id : null, StudioId = person ? null : id };
                context.Add(profile);
            }
            var remote = write.Identity is not null;
            foreach (var field in write.ChangedFields)
            {
                var state = profile.Fields.SingleOrDefault(x => x.Field == field);
                if (remote && !write.OverwriteProtected && current.Fields.Any(x => x.Field == field && (x.IsLocked || x.IsManual))) continue;
                switch (field)
                {
                    case 0: profile.Overview = write.Overview; break;
                    case 1:
                        // Reuse tracked rows so editing a link does not introduce duplicate composite keys.
                        var old = profile.Links.ToDictionary(x => x.SortOrder);
                        for (var i = 0; i < write.Links.Count; i++)
                        {
                            if (!old.Remove(i, out var link)) { link = new() { ProfileId = profile.Id, SortOrder = i }; profile.Links.Add(link); }
                            link.Label = write.Links[i].Label.Trim(); link.Url = write.Links[i].Url.Trim();
                        }
                        context.RemoveRange(old.Values);
                        break;
                    case 2: await ReplaceImageAsync(person, id, false, portrait, write.Identity?.ProviderKey, token); break;
                    case 3: await ReplaceImageAsync(person, id, true, background, write.Identity?.ProviderKey, token); break;
                }
                if (state is null) { state = new() { ProfileId = profile.Id, Field = field }; profile.Fields.Add(state); }
                state.IsManual = !remote; state.ProviderKey = write.Identity?.ProviderKey; state.AppliedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            }
            foreach (var pair in write.Locks)
            {
                var state = profile.Fields.SingleOrDefault(x => x.Field == pair.Key);
                if (state is null) { state = new() { ProfileId = profile.Id, Field = pair.Key }; profile.Fields.Add(state); }
                state.IsLocked = pair.Value;
            }
            if (write.Identity is { } identity)
            {
                var existing = profile.Identities.SingleOrDefault(x => x.ProviderKey == identity.ProviderKey && x.ResourceType == identity.ResourceType);
                if (existing is not null && existing.ExternalId != identity.ExternalId)
                    throw new InvalidOperationException("This source is already bound to a different identity.");
                if (existing is null) profile.Identities.Add(new() { ProfileId = profile.Id, ProviderKey = identity.ProviderKey,
                    ResourceType = identity.ResourceType, ExternalId = identity.ExternalId, CanonicalUrl = identity.CanonicalUrl });
                profile.LastRefreshedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            }
            profile.Revision++;
            await context.SaveChangesAsync(token);
            if (owned is not null) await transaction.CommitAsync(token);
            else await transaction.ReleaseSavepointAsync(savepoint, token);
        }
        catch
        {
            if (owned is not null) await transaction.RollbackAsync(CancellationToken.None);
            else
            {
                await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
                await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
            }
            context.ChangeTracker.Clear();
            throw;
        }
        finally { context.ChangeTracker.Clear(); }
    }

    private IQueryable<CreditMetadataProfile> Profiles(bool person, Guid id) => context.Set<CreditMetadataProfile>()
        .Where(x => person ? x.PersonId == id : x.StudioId == id);
    private IQueryable<ArtworkPlacement> Images(bool person, Guid id) => person
        ? context.PersonArtwork.Where(x => x.PersonId == id)
        : context.StudioArtwork.Where(x => x.StudioId == id);

    private async Task ReplaceImageAsync(bool person, Guid id, bool background, PreparedArtworkAsset? prepared, string? provider, CancellationToken token)
    {
        var types = background ? new[] { LinkedImageType.Banner, LinkedImageType.Backdrop }
            : new[] { LinkedImageType.Primary, LinkedImageType.Logo, LinkedImageType.Thumb };
        var old = await Images(person, id).Where(x => types.Contains(x.ImageType)).ToListAsync(token);
        var type = background ? LinkedImageType.Backdrop : person ? LinkedImageType.Primary : LinkedImageType.Logo;
        var retained = prepared is null ? null : old.FirstOrDefault(x => x.ImageType == type && x.ImageIndex == 0);
        context.RemoveRange(old.Where(x => x != retained));
        if (prepared is null) return;
        var asset = await new ArtworkAssetStore(context).ResolveAsync(prepared, token);
        if (retained is null)
        {
            retained = person ? new PersonArtwork { PersonId = id, ImageType = type }
                : new StudioArtwork { StudioId = id, ImageType = type };
            context.Add(retained);
        }
        retained.Asset = asset; retained.AssetId = asset.Id; retained.ProviderKey = provider;
        retained.SourceKind = provider is null ? MetadataImageSourceKind.User : MetadataImageSourceKind.RemoteProvider;
        retained.IsUserSelected = provider is null;
    }
}
