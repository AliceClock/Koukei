using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed class MediaCreditAssociationStore(KoukeiDbContext context)
{
    internal bool HasTransaction => context.Database.CurrentTransaction is not null;
    public async Task<PagedResult<CreditPersonCandidate>> SearchAsync(string? search, string? cursor, int take, CancellationToken token)
    {
        var anchor = CreditCandidateCursor.Read(cursor, search);
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(token) : null;
        var query = context.People.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var matches = SqliteSearchIndex.Match(context, "People", search);
            query = query.Where(x => matches.Contains(x.Id));
        }
        var total = anchor?.Total ?? await query.CountAsync(token);
        var skip = anchor?.Offset ?? 0;
        take = Math.Clamp(take, 1, 60);
        if (anchor is not null) query = query.Where(x => SqliteQueryFunctions.AfterText(x.SortName ?? x.Name, anchor.Name) ||
            (x.SortName ?? x.Name) == anchor.Name && SqliteQueryFunctions.AfterId(x.Id, anchor.Id));
        var people = await query.OrderBy(x => x.SortName ?? x.Name).ThenBy(x => x.Id).Take(take + 1)
            .Select(x => new { x.Id, x.Name, Sort = x.SortName ?? x.Name,
                Image = x.Images.Where(i => i.Asset != null && (i.ImageType == LinkedImageType.Primary || i.ImageType == LinkedImageType.Thumb))
                    .OrderBy(i => i.ImageType == LinkedImageType.Primary ? 0 : 1).ThenBy(i => i.ImageIndex).ThenBy(i => i.Id)
                    .Select(i => i.Asset.RelativePath).FirstOrDefault(),
                Count = x.ItemLinks.Select(i => i.ItemId).Distinct().Count() })
            .ToListAsync(token);
        var hasMore = people.Count > take;
        if (hasMore) people.RemoveAt(people.Count - 1);
        var ids = people.Select(x => x.Id).ToArray();
        // Limit each candidate's representative works before materializing them. A window
        // ranking would sort and number every credit of a prolific person just to retain three.
        var works = ids.Length == 0 ? [] : await context.Database.SqlQueryRaw<CandidateWork>("""
            SELECT candidate.value AS PersonId, m.Name
            FROM json_each({0}) candidate JOIN MediaItems m ON m.Id IN (
                SELECT DISTINCT p.ItemId
                FROM ItemPeople p JOIN MediaItems work ON work.Id = p.ItemId
                WHERE p.PersonId = candidate.value
                ORDER BY work.ProductionYear DESC, work.Name, work.Id LIMIT 3
            )
            ORDER BY candidate.value, m.ProductionYear DESC, m.Name, m.Id
            """, System.Text.Json.JsonSerializer.Serialize(ids.Select(id => id.ToString().ToUpperInvariant())))
            .ToListAsync(token);
        var worksByPerson = works.ToLookup(x => x.PersonId, x => x.Name);
        var identities = await (from profile in context.Set<CreditMetadataProfile>().AsNoTracking()
            join identity in context.Set<CreditExternalIdentity>() on profile.Id equals identity.ProfileId
            where profile.PersonId != null && ids.Contains(profile.PersonId.Value)
            select new { PersonId = profile.PersonId!.Value, identity.ProviderKey, identity.ExternalId }).ToListAsync(token);
        return new() { Skip = skip, Take = take, TotalCount = total,
            NextCursor = hasMore ? CreditCandidateCursor.Create(search, people[^1].Sort, people[^1].Id, total, skip + people.Count) : null,
            Items = people.Select(x => new CreditPersonCandidate(x.Id, x.Name, x.Image is null ? null : new ArtworkAssetStore(context).ResolvePath(x.Image), x.Count, worksByPerson[x.Id].ToArray(),
                identities.Where(i => i.PersonId == x.Id).OrderBy(i => i.ProviderKey).Select(i => $"{i.ProviderKey}: {i.ExternalId}").ToArray())).ToArray() };
    }

    private sealed record CandidateWork(Guid PersonId, string Name);

    public async Task<CreditAssociationEditor> ReadAsync(Guid id, CancellationToken token)
    {
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(token) : null;
        var item = await context.MediaItems.AsNoTracking().Include(x => x.RelatedPeople).ThenInclude(x => x.Person)
            .ThenInclude(x => x.Images).ThenInclude(x => x.Asset).AsSplitQuery().SingleOrDefaultAsync(x => x.Id == id, token)
            ?? throw new CreditAssociationException("Deleted");
        return new(item.Id, item.Name, item.Kind, item.Revision,
            item.RelatedPeople.OrderBy(x => x.GroupOrder).ThenBy(x => x.SortOrder).ThenBy(x => x.CreditId)
                .Select(x => new CreditAssociationValue(x.PersonId, x.Person.Name,
                    x.Person.Images.Where(i => i.ImageType is LinkedImageType.Primary or LinkedImageType.Thumb)
                        .OrderBy(i => i.ImageType == LinkedImageType.Primary ? 0 : 1).ThenBy(i => i.ImageIndex).ThenBy(i => i.Id)
                        .Select(i => i.Asset.Path).FirstOrDefault(), x.Role, x.RoleName, x.SortOrder, x.CreditedAs, x.CreditId, x.GroupOrder)).ToArray());
    }

    public async Task SaveAsync(Guid id, long revision, IReadOnlyList<CreditAssociationWrite> credits, CancellationToken token)
    {
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before changing people associations.");
        context.ChangeTracker.Clear();
        var duplicates = new HashSet<(Guid, RoleKind, string)>();
        foreach (var credit in credits)
        {
            if (credit.PersonId == Guid.Empty || !Enum.IsDefined(credit.Role) || credit.RoleName?.Trim().Length > 512 || credit.CreditedAs?.Trim().Length > 256 ||
                credit.NewPersonName is { } name && (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 256))
                throw new CreditAssociationException("Invalid");
            if (!duplicates.Add((credit.PersonId, credit.Role, KoukeiDbContext.NormalizeRoleName(credit.RoleName))))
                throw new CreditAssociationException("Duplicate");
        }
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "credit_association_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        async Task RollbackAsync()
        {
            if (owned is not null) await transaction.RollbackAsync(CancellationToken.None);
            else
            {
                await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
                await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
            }
            context.ChangeTracker.Clear();
        }
        try
        {
            var item = await context.MediaItems.Include(x => x.RelatedPeople).Include(x => x.MetadataFieldSources)
                .Include(x => x.MetadataFieldLocks).AsSplitQuery().SingleOrDefaultAsync(x => x.Id == id, token)
                ?? throw new CreditAssociationException("Deleted");
            var storedVersion = await context.MediaItems.AsNoTracking().Where(x => x.Id == id).Select(x => x.Revision).SingleAsync(token);
            if (storedVersion != revision || item.Revision != storedVersion) throw new CreditAssociationException("Conflict");
            var creditIds = credits.Where(x => x.CreditId.HasValue).Select(x => x.CreditId!.Value).ToArray();
            if (creditIds.Distinct().Count() != creditIds.Length || credits.Any(x => x.CreditId is { } creditId &&
                !item.RelatedPeople.Any(p => p.CreditId == creditId && p.PersonId == x.PersonId)))
                throw new CreditAssociationException("Invalid");
            var ids = credits.Select(x => x.PersonId).Distinct().ToArray();
            var people = await context.People.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, token);
            var pending = new List<Person>();
            foreach (var group in credits.GroupBy(x => x.PersonId))
            {
                var names = group.Select(x => x.NewPersonName?.Trim()).Distinct().ToArray();
                if (names.Length != 1) throw new CreditAssociationException("Invalid");
                if (names[0] is { } newName)
                {
                    if (people.ContainsKey(group.Key)) throw new CreditAssociationException("Conflict");
                    var person = new Person { Id = group.Key, Name = newName };
                    people.Add(person.Id, person); pending.Add(person);
                }
                else if (!people.ContainsKey(group.Key)) throw new CreditAssociationException("Deleted");
            }
            context.People.AddRange(pending);
            // SQLite unique constraints are immediate. Move keys out of the way inside this
            // transaction so swapping two existing roles does not fail halfway through.
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE ItemPeople SET RoleName = '~staging:' || lower(CreditId), RoleNameKey = koukei_role_key('~staging:' || lower(CreditId)) WHERE ItemId = {id}", token);
            foreach (var link in item.RelatedPeople)
            {
                var stagingName = "~staging:" + link.CreditId.ToString().ToLowerInvariant();
                context.Entry(link).Property(x => x.RoleName).OriginalValue = stagingName;
                context.Entry(link).Property(x => x.RoleNameKey).OriginalValue = KoukeiDbContext.NormalizeRoleName(stagingName);
                context.Entry(link).Property(x => x.RoleName).IsModified = true;
                context.Entry(link).Property(x => x.RoleNameKey).IsModified = true;
            }
            ReplaceLinks(context, item, credits.Select(x => (people[x.PersonId], x.Role, x.RoleName, x.CreditedAs)).ToArray(),
                credits.Select(x => x.CreditId).ToArray());
            var fields = MediaCreditProjection.HasArtistProjection(item.Kind)
                ? new[] { MetadataField.People, MetadataField.Artist } : new[] { MetadataField.People };
            foreach (var field in fields)
            {
                var source = item.MetadataFieldSources.SingleOrDefault(x => x.Field == field);
                if (source is null) { source = new() { ItemId = id, Field = field }; item.MetadataFieldSources.Add(source); context.MediaMetadataFieldSources.Add(source); }
                source.SourceKind = MetadataSourceKind.User; source.ProviderKey = null; source.ExternalId = null;
                source.PayloadHash = null; source.DateApplied = DateTimeOffset.UtcNow;
                if (!item.MetadataFieldLocks.Any(x => x.Field == field))
                {
                    var fieldLock = new MediaMetadataFieldLock { ItemId = id, Field = field };
                    item.MetadataFieldLocks.Add(fieldLock); context.MediaMetadataFieldLocks.Add(fieldLock);
                }
            }
            item.DateLastSaved = DateTimeOffset.UtcNow;
            context.Entry(item).Property(x => x.DateLastSaved).IsModified = true;
            await context.SaveChangesAsync(token);
            if (owned is not null) await transaction.CommitAsync(token);
            else await transaction.ReleaseSavepointAsync(savepoint, token);
        }
        catch (DbUpdateConcurrencyException)
        {
            await RollbackAsync();
            throw new CreditAssociationException("Conflict");
        }
        catch
        {
            await RollbackAsync();
            throw;
        }
        finally { context.ChangeTracker.Clear(); }
    }

    // A credit keeps its identity when reordered or when its displayed signature changes.
    internal static void ReplaceLinks(KoukeiDbContext context, MediaItem item,
        IReadOnlyList<(Person Person, RoleKind Role, string? RoleName, string? CreditedAs)> values,
        IReadOnlyList<Guid?>? creditIds = null)
    {
        var old = item.RelatedPeople.ToDictionary(x => (x.PersonId, x.Role, KoukeiDbContext.NormalizeRoleName(x.RoleName)));
        var byId = item.RelatedPeople.ToDictionary(x => x.CreditId);
        var seen = new HashSet<(Guid, RoleKind, string)>();
        var groups = new Dictionary<Guid, int>();
        var positions = new Dictionary<Guid, int>();
        var index = 0;
        foreach (var (person, role, rawName, creditedAs) in values)
        {
            var name = string.IsNullOrWhiteSpace(rawName) ? null : rawName.Trim();
            var key = (person.Id, role, KoukeiDbContext.NormalizeRoleName(name));
            if (!seen.Add(key)) continue;
            ItemPerson? link = null;
            if (creditIds?[index] is { } creditId)
            {
                link = byId[creditId];
                old.Remove((link.PersonId, link.Role, KoukeiDbContext.NormalizeRoleName(link.RoleName)));
            }
            else if (creditIds is null || creditIds.All(x => x is null)) old.Remove(key, out link);
            if (link is null)
            {
                link = new() { ItemId = item.Id, PersonId = person.Id, Person = person, Role = role, SortOrder = index };
                item.RelatedPeople.Add(link);
                context.ItemPeople.Add(link);
            }
            link.Role = role;
            link.RoleName = name;
            link.RoleNameKey = key.Item3;
            if (!groups.TryGetValue(person.Id, out var groupOrder)) groups.Add(person.Id, groupOrder = groups.Count);
            link.GroupOrder = groupOrder;
            link.SortOrder = positions.GetValueOrDefault(person.Id);
            positions[person.Id] = link.SortOrder + 1;
            link.CreditedAs = string.IsNullOrWhiteSpace(creditedAs) ? null : creditedAs.Trim();
            index++;
        }
        context.ItemPeople.RemoveRange(old.Values);
        foreach (var link in old.Values) item.RelatedPeople.Remove(link);
    }
}
