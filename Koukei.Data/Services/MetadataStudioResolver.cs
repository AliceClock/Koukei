using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed class MetadataStudioResolver(KoukeiDbContext context)
{
    public async Task<IReadOnlyList<Studio>> ResolveAsync(IReadOnlyList<MetadataStudioValue> values, CancellationToken token)
    {
        var origin = await context.DatabaseIdentities.Select(x => (Guid?)x.OriginId).SingleOrDefaultAsync(token);
        var requested = values.Select(x => x with { Name = x.Name.Trim(), ProviderKey = x.ProviderKey?.Trim().ToLowerInvariant(),
            ResourceType = x.ResourceType?.Trim().ToLowerInvariant(), ExternalId = x.ExternalId?.Trim() }).ToArray();
        var ids = requested.Where(x => x.StudioId.HasValue).Select(x => x.StudioId!.Value).ToArray();
        var bindings = await CreditIdentityLookup.LoadAsync(context, person: false,
            requested.Where(x => !string.IsNullOrWhiteSpace(x.ProviderKey) && !string.IsNullOrWhiteSpace(x.ResourceType) &&
                !string.IsNullOrWhiteSpace(x.ExternalId)).Select(x => (x.ProviderKey!, x.ResourceType!, x.ExternalId!)), token);
        var allIds = ids.Concat(bindings.Select(x => x.EntityId)).Distinct().ToArray();
        var existing = await context.Studios.Where(x => allIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, token);
        var sources = bindings.ToDictionary(x => (x.ProviderKey, x.ResourceType, x.ExternalId), x => existing[x.EntityId]);
        var drafts = new Dictionary<Guid, Studio>();
        var result = new List<Studio>();
        foreach (var value in requested)
        {
            if (value.Name.Length is 0 or > 256 || value.Disambiguation?.Length > 1024)
                throw new InvalidOperationException("Invalid company selection.");
            var hasSource = value.ProviderKey is not null || value.ResourceType is not null || value.ExternalId is not null;
            if ((value.StudioId.HasValue ? 1 : 0) + (value.NewDraftId.HasValue ? 1 : 0) + (hasSource ? 1 : 0) != 1)
                throw new InvalidOperationException("Select an existing company, a new draft, or a provider identity.");
            Studio studio;
            if (value.StudioId is { } id)
            {
                if (id == Guid.Empty || value.LocalDatabaseId is { } foreign && foreign != origin || !existing.TryGetValue(id, out studio!))
                    throw new InvalidOperationException("Company identity is missing or belongs to another database.");
            }
            else if (value.NewDraftId is { } draft)
            {
                if (draft == Guid.Empty) throw new InvalidOperationException("Invalid company draft.");
                if (!drafts.TryGetValue(draft, out studio!))
                {
                    studio = new() { Name = value.Name, Disambiguation = value.Disambiguation };
                    context.Studios.Add(studio); drafts.Add(draft, studio);
                }
                else if (studio.Name != value.Name || studio.Disambiguation != value.Disambiguation)
                    throw new InvalidOperationException("Conflicting company draft.");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(value.ProviderKey) || string.IsNullOrWhiteSpace(value.ResourceType) || string.IsNullOrWhiteSpace(value.ExternalId))
                    throw new InvalidOperationException("Incomplete company provider identity.");
                var key = (value.ProviderKey, value.ResourceType, value.ExternalId);
                if (!sources.TryGetValue(key, out studio!))
                {
                    studio = new() { Name = value.Name, Disambiguation = value.Disambiguation };
                    var profile = new CreditMetadataProfile { StudioId = studio.Id };
                    profile.Identities.Add(new() { ProfileId = profile.Id, ProviderKey = key.ProviderKey,
                        ResourceType = key.ResourceType, ExternalId = key.ExternalId });
                    context.AddRange(studio, profile); sources.Add(key, studio);
                }
            }
            if (result.All(x => x.Id != studio.Id)) result.Add(studio);
        }
        return result;
    }
}
