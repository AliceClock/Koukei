using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed class MetadataPersonIdentityException() : InvalidOperationException("CreditAssociation_IdentityRequired");

/// <summary>Plans the entire credit set before tracking any new entity or changing a relationship.</summary>
internal sealed class MetadataPersonResolver(KoukeiDbContext context)
{
    internal sealed record Resolution(IReadOnlyList<(Person Person, MetadataPersonValue Credit)> Credits,
        IReadOnlyList<Person> NewPeople, IReadOnlyList<CreditMetadataProfile> Profiles);

    public async Task<Resolution> ResolveAsync(Guid itemId, IReadOnlyList<MetadataPersonValue> values, CancellationToken token)
    {
        var origin = await context.DatabaseIdentities.AsNoTracking().Select(x => (Guid?)x.OriginId).SingleOrDefaultAsync(token);
        var foreignKeys = values.Select(x => x.LocalDatabaseId is not null && x.LocalDatabaseId != origin && x.PersonId is not null
            ? x.LocalDatabaseId + ":" + x.PersonId : null).ToArray();
        values = values.Select((x, index) => foreignKeys[index] is not null ? x with { PersonId = null } : x).ToArray();
        var current = await context.ItemPeople.AsNoTracking().Where(x => x.ItemId == itemId).Include(x => x.Person).ToListAsync(token);
        // Identity selections never need a name lookup: names are only candidates
        // for unresolved local credits, never a reason to merge provider identities.
        var names = values.Where(x => x.PersonId is null && !Identities(x).Any())
            .Select(x => SqliteSearchIndex.Normalize(x.Name)).Distinct().ToArray();
        var localIds = values.Where(x => x.PersonId != null).Select(x => x.PersonId!.Value).Distinct().ToArray();
        var candidates = new List<Person>();
        foreach (var batch in names.Chunk(400))
            candidates.AddRange(await context.People.AsNoTracking().TagWith("Koukei credits: name candidates")
                .Where(x => batch.Contains(SqliteQueryFunctions.SearchKey(x.Name))).ToListAsync(token));
        foreach (var batch in localIds.Chunk(400))
            candidates.AddRange(await context.People.AsNoTracking().TagWith("Koukei credits: local candidates")
                .Where(x => batch.Contains(x.Id)).ToListAsync(token));
        candidates = candidates.DistinctBy(x => x.Id).ToList();
        var requested = values.SelectMany(x => Identities(x)).Distinct().ToArray();
        var bindings = await CreditIdentityLookup.LoadAsync(context, person: true, requested, token);
        var boundIds = bindings.Select(x => x.EntityId).Distinct().ToArray();
        var knownIds = boundIds.Concat(localIds).Distinct().ToArray();
        var knownBindings = await (from profile in context.Set<CreditMetadataProfile>().AsNoTracking()
            join identity in context.Set<CreditExternalIdentity>() on profile.Id equals identity.ProfileId
            where profile.PersonId != null && knownIds.Contains(profile.PersonId.Value)
            select new { PersonId = profile.PersonId!.Value, identity.ProviderKey, identity.ResourceType, identity.ExternalId }).ToListAsync(token);
        var boundPeople = await context.People.AsNoTracking().Where(x => boundIds.Contains(x.Id)).ToListAsync(token);
        var people = candidates.Concat(boundPeople).DistinctBy(x => x.Id).ToDictionary(x => x.Id);
        var identityMap = bindings.GroupBy(x => (x.ProviderKey, x.ResourceType, x.ExternalId))
            .ToDictionary(x => x.Key, x => x.Select(i => i.EntityId).Distinct().ToArray());
        var newPeople = new List<Person>();
        var profiles = new Dictionary<Guid, CreditMetadataProfile>();
        var newNames = new Dictionary<string, Person>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(Person, MetadataPersonValue)>();
        var foreignAssignments = new Dictionary<Guid, string>();
        foreach (var (value, index) in values.Select((value, index) => (value, index)))
        {
            if (string.IsNullOrWhiteSpace(value.Name) || value.Name.Trim().Length > 256 || value.CreditedAs?.Trim().Length > 256 || value.RoleName?.Trim().Length > 512) throw new MetadataPersonIdentityException();
            var identities = Identities(value).ToArray();
            var draftKey = foreignKeys[index] ?? value.Name.Trim();
            Person person;
            if (value.PersonId is { } localId)
            {
                if (!people.TryGetValue(localId, out person!)) throw new MetadataPersonIdentityException();
            }
            else if (identities.Length > 0)
            {
                var matches = identities.Where(identityMap.ContainsKey).SelectMany(x => identityMap[x]).Distinct().ToArray();
                if (matches.Length > 1) throw new MetadataPersonIdentityException();
                if (matches.Length == 1) person = people[matches[0]];
                else
                {
                    person = new() { Name = value.Name.Trim(), SortName = value.SortName };
                    newPeople.Add(person); people.Add(person.Id, person);
                    profiles.Add(person.Id, new() { PersonId = person.Id });
                }
                // Only fresh provider-created people acquire bindings automatically.
                // Existing local profiles are never silently rebound by a media refresh.
                if (profiles.TryGetValue(person.Id, out var profile))
                    foreach (var identity in identities)
                    {
                        var prior = profile.Identities.SingleOrDefault(x => x.ProviderKey == identity.Provider && x.ResourceType == identity.Type);
                        if (prior is not null && prior.ExternalId != identity.Id) throw new MetadataPersonIdentityException();
                        if (prior is null) profile.Identities.Add(new() { ProfileId = profile.Id, ProviderKey = identity.Provider,
                            ResourceType = identity.Type, ExternalId = identity.Id });
                        identityMap[identity] = [person.Id];
                    }
            }
            else
            {
                var existing = current.Where(x => x.Person.Name.Equals(value.Name.Trim(), StringComparison.OrdinalIgnoreCase))
                    .Select(x => x.PersonId).Distinct().ToArray();
                if (existing.Length > 1) throw new MetadataPersonIdentityException();
                if (existing.Length == 1) person = people[existing[0]];
                else if (newNames.TryGetValue(draftKey, out var created)) person = created;
                else
                {
                    if (candidates.Any(x => x.Name.Equals(value.Name.Trim(), StringComparison.OrdinalIgnoreCase))) throw new MetadataPersonIdentityException();
                    person = new() { Name = value.Name.Trim(), SortName = value.SortName };
                    newPeople.Add(person); newNames.Add(draftKey, person);
                }
            }
            foreach (var identity in identities)
            {
                if (identityMap.TryGetValue(identity, out var matches) && matches.Any(id => id != person.Id) ||
                    knownBindings.Any(x => x.PersonId == person.Id && x.ProviderKey == identity.Provider &&
                        x.ResourceType == identity.Type && x.ExternalId != identity.Id))
                    throw new MetadataPersonIdentityException();
            }
            if (foreignKeys[index] is { } foreign && identities.Length == 0)
            {
                if (foreignAssignments.TryGetValue(person.Id, out var prior) && prior != foreign) throw new MetadataPersonIdentityException();
                foreignAssignments[person.Id] = foreign;
            }
            result.Add((person, value));
        }
        return new(result, newPeople, profiles.Values.ToArray());
    }

    private static IEnumerable<(string Provider, string Type, string Id)> Identities(MetadataPersonValue value) =>
        (value.ProviderIds ?? new Dictionary<string, string>()).Where(x => !string.IsNullOrWhiteSpace(x.Key) && !string.IsNullOrWhiteSpace(x.Value))
            .Select(x => (x.Key.Trim().ToLowerInvariant(), x.Key.Equals("musicbrainz", StringComparison.OrdinalIgnoreCase) ? "artist" : "person", x.Value.Trim()));
}
