using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Core.Tests;

public sealed class CreditRoleConstraintTests
{
    [Fact]
    public async Task Raw_writes_cannot_forge_role_keys_or_duplicate_unicode_equivalent_credits()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Film" }; var person = new Person { Name = "Person" };
        var credit = new ItemPerson { Item = movie, Person = person, Role = RoleKind.Actor, RoleName = " cafe\u0301 ", CreditedAs = "Identity" };
        db.Add(credit); await db.SaveChangesAsync();
        Assert.Equal("CAFÉ", credit.RoleNameKey);
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ItemPeople SET RoleNameKey = 'FAKE' WHERE CreditId = {credit.CreditId}"));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ItemPeople SET RoleName = 'Another role' WHERE CreditId = {credit.CreditId}"));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO ItemPeople (CreditId, ItemId, PersonId, Role, RoleName, RoleNameKey, GroupOrder, SortOrder, CreditedAs) VALUES ({Guid.NewGuid()}, {movie.Id}, {person.Id}, {(int)RoleKind.Actor}, 'Café', 'CAFÉ', 1, 99, 'Another name')"));
        Assert.Equal(credit.CreditId, (await db.ItemPeople.AsNoTracking().SingleAsync()).CreditId);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ItemPeople SET RoleName = 'Other', RoleNameKey = 'OTHER' WHERE CreditId = {credit.CreditId}");
        Assert.Equal("OTHER", (await db.ItemPeople.AsNoTracking().SingleAsync()).RoleNameKey);
    }

    [Fact]
    public async Task Failed_swap_restores_original_role_names_keys_and_credit_ids_before_retry()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Film" }; var person = new Person { Name = "Person" };
        db.AddRange(movie, person); await db.SaveChangesAsync(); var store = new MediaCreditAssociationStore(db);
        await store.SaveAsync(movie.Id, movie.Revision, [new(person.Id, null, RoleKind.Actor, "First"), new(person.Id, null, RoleKind.Actor, "Second")], default);
        var editor = await store.ReadAsync(movie.Id, default);
        var original = await db.ItemPeople.AsNoTracking().OrderBy(x => x.CreditId).ToArrayAsync();
        var swapped = editor.Credits.Select(x => new CreditAssociationWrite(x.PersonId, null, x.Role,
            x.RoleName == "First" ? "Second" : "First", x.CreditedAs, x.CreditId)).ToArray();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_credit_save BEFORE UPDATE ON MediaItems BEGIN SELECT RAISE(ABORT, 'Injected credit failure'); END");
        await Assert.ThrowsAsync<DbUpdateException>(() => store.SaveAsync(movie.Id, editor.Revision, swapped, default));
        var unchanged = await db.ItemPeople.AsNoTracking().OrderBy(x => x.CreditId).ToArrayAsync();
        Assert.Equal(original.Select(x => (x.CreditId, x.RoleName, x.RoleNameKey)), unchanged.Select(x => (x.CreditId, x.RoleName, x.RoleNameKey)));
        Assert.Equal(editor.Revision, (await store.ReadAsync(movie.Id, default)).Revision);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_credit_save");
        await store.SaveAsync(movie.Id, editor.Revision, swapped, default);
        var saved = await db.ItemPeople.AsNoTracking().OrderBy(x => x.CreditId).ToArrayAsync();
        Assert.Equal(original.Select(x => x.CreditId), saved.Select(x => x.CreditId));
        Assert.All(saved, x => Assert.Equal(KoukeiDbContext.NormalizeRoleName(x.RoleName), x.RoleNameKey));
        Assert.All(saved, x => Assert.NotEqual(original.Single(o => o.CreditId == x.CreditId).RoleName, x.RoleName));
    }

    [Fact]
    public async Task Malformed_existing_key_aborts_migration_and_self_check_detects_invalid_rows()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("role-upgrade.db");
        await using var db = SqliteTestDatabase.CreateContext(path); var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20260930210000_SourceIdentityInvariants");
        var credit = new ItemPerson { Item = new Movie { Name = "Film" }, Person = new Person { Name = "Person" }, Role = RoleKind.Actor, RoleName = "Lead" };
        db.Add(credit); await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("UPDATE ItemPeople SET RoleNameKey = 'FAKE'");
        await Assert.ThrowsAsync<SqliteException>(() => migrator.MigrateAsync());
        Assert.DoesNotContain("20260930220000_CreditRoleNormalization", await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal("FAKE", (await db.ItemPeople.AsNoTracking().SingleAsync()).RoleNameKey);
        await db.Database.ExecuteSqlRawAsync("UPDATE ItemPeople SET RoleNameKey = 'LEAD'"); await migrator.MigrateAsync();
        Assert.True((await SqliteTestDatabase.VerifySchemaAsync(path)).IsValid); Assert.False(db.Database.HasPendingModelChanges());
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER CreditRole_Normalization_1");
        await db.Database.ExecuteSqlRawAsync("UPDATE ItemPeople SET RoleNameKey = 'FAKE'");
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER CreditRole_Normalization_1 BEFORE UPDATE OF RoleName, RoleNameKey, CreditedAs ON ItemPeople WHEN RoleNameKey <> koukei_role_key(RoleName) BEGIN SELECT RAISE(ABORT, 'Wrong replacement'); END");
        var invalid = await SqliteTestDatabase.VerifySchemaAsync(path);
        Assert.Contains("Credit role normalization", invalid.InvalidDefinitions);
        Assert.Contains("Invalid credit role normalization values", invalid.InvalidDefinitions);
    }
}
