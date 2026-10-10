using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class PersonIdentitySearchTests
{
    [Fact]
    public async Task Unicode_name_candidates_preserve_current_identity_and_reject_unselected_namesakes()
    {
        await using var db = await TestDatabase.CreateAsync();
        var movie = new Movie { Name = "Work" };
        var person = new Person { Name = "Élodie" };
        db.Context.AddRange(movie, person);
        db.Context.Add(new ItemPerson { Item = movie, Person = person, Role = RoleKind.Actor });
        await db.Context.SaveChangesAsync(); db.Context.ChangeTracker.Clear();
        var resolver = new MetadataPersonResolver(db.Context);
        var resolved = await resolver.ResolveAsync(movie.Id, [new("élodie", RoleKind.Actor)], default);
        Assert.Equal(person.Id, Assert.Single(resolved.Credits).Person.Id);
        Assert.Empty(resolved.NewPeople);
        var other = new Movie { Name = "Work" };
        db.Context.Add(other); await db.Context.SaveChangesAsync(); db.Context.ChangeTracker.Clear();
        await Assert.ThrowsAsync<MetadataPersonIdentityException>(() =>
            resolver.ResolveAsync(other.Id, [new("élodie", RoleKind.Actor)], default));
        var explicitId = await resolver.ResolveAsync(other.Id,
            [new("Stage name", RoleKind.Actor, PersonId: person.Id)], default);
        Assert.Equal(person.Id, Assert.Single(explicitId.Credits).Person.Id);
        await db.Context.Database.OpenConnectionAsync();
        await using var command = db.Context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN SELECT Id FROM People WHERE koukei_search_key(Name) = 'ÉLODIE'";
        await using var reader = await command.ExecuteReaderAsync();
        var plans = new List<string>();
        while (await reader.ReadAsync()) plans.Add(reader.GetString(3));
        Assert.Contains(plans, plan => plan.Contains("IX_People_NormalizedName_Id", StringComparison.Ordinal));
        Assert.DoesNotContain(plans, plan => plan.Contains("SCAN People", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Large_candidate_set_preserves_ids_and_does_not_merge_namesakes()
    {
        await using var db = await TestDatabase.CreateAsync();
        var movie = new Movie { Name = "Work" };
        var people = Enumerable.Range(0, 501).Select(i => new Person { Name = "Person " + i }).ToArray();
        db.Context.Add(movie); db.Context.AddRange(people);
        db.Context.Add(new Person { Name = people[0].Name });
        await db.Context.SaveChangesAsync(); db.Context.ChangeTracker.Clear();
        var values = people.Select(person => new MetadataPersonValue(person.Name, RoleKind.Actor, PersonId: person.Id)).ToArray();
        var resolution = await new MetadataPersonResolver(db.Context).ResolveAsync(movie.Id, values, default);
        Assert.Equal(people.Select(person => person.Id), resolution.Credits.Select(credit => credit.Person.Id));
        Assert.Empty(resolution.NewPeople);
        Assert.Empty(db.Context.ChangeTracker.Entries());
    }
}
