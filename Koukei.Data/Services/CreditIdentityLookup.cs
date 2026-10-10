using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal static class CreditIdentityLookup
{
    internal sealed record Binding(Guid EntityId, string ProviderKey, string ResourceType, string ExternalId);

    internal static async Task<IReadOnlyList<Binding>> LoadAsync(KoukeiDbContext context, bool person,
        IEnumerable<(string Provider, string Type, string Id)> requested, CancellationToken token)
    {
        var result = new List<Binding>();
        foreach (var group in requested.Distinct().GroupBy(key => (key.Provider, key.Type)))
        {
            foreach (var batch in group.Select(key => key.Id).Chunk(400))
            {
                var provider = group.Key.Provider;
                var resourceType = group.Key.Type;
                var rows = await (from identity in context.Set<CreditExternalIdentity>().AsNoTracking()
                    join profile in context.Set<CreditMetadataProfile>().AsNoTracking() on identity.ProfileId equals profile.Id
                    where (person ? profile.PersonId != null : profile.StudioId != null) &&
                        identity.ProviderKey == provider && identity.ResourceType == resourceType && batch.Contains(identity.ExternalId)
                    select new Binding(person ? profile.PersonId!.Value : profile.StudioId!.Value,
                        identity.ProviderKey, identity.ResourceType, identity.ExternalId))
                    .TagWith("Koukei credits: exact identity batch").ToListAsync(token);
                result.AddRange(rows);
            }
        }
        return result;
    }
}
