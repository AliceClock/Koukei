using System.Data.Common;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class CreditWorksCursorTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pages_follow_year_effective_name_and_id_without_offsets_or_repeated_counts(bool people)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var sql = new Queries();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection).AddInterceptors(sql).Options);
        await db.Database.MigrateAsync();
        var person = new Person { Name = "Person" }; var studio = new Studio { Name = "Company" };
        var movies = Enumerable.Range(0, 19).Select(index => new Movie
        {
            Name = "Same", SortName = index % 2 == 0 ? "A" : "B", ForcedSortName = index == 5 ? "0" : null,
            ProductionYear = index < 7 ? 2025 : index < 13 ? 2020 : null
        }).ToArray();
        foreach (var movie in movies)
        {
            movie.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Actor });
            movie.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Director });
            movie.Studios.Add(new() { Studio = studio });
        }
        db.AddRange(movies); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var expected = await db.MediaItems.OrderByDescending(x => x.ProductionYear)
            .ThenBy(x => x.ForcedSortName ?? x.SortName ?? x.Name).ThenBy(x => x.Id).Select(x => x.Id).ToListAsync();
        var service = new MediaCreditsService(db); var found = new List<Guid>(); string? cursor = null;
        do
        {
            sql.Commands.Clear();
            var page = await service.GetWorksAsync(people, people ? person.Id : studio.Id, new() { Take = 4, Cursor = cursor });
            Assert.Equal(19, page.TotalCount);
            Assert.Equal(found.Count, page.Skip);
            Assert.DoesNotContain(sql.Commands, command => command.Contains("OFFSET", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(sql.Commands, command => command.Contains("MediaRoots", StringComparison.Ordinal) ||
                command.Contains("\"Overview\"", StringComparison.Ordinal) || command.Contains("MediaStreams", StringComparison.Ordinal));
            if (cursor is not null) Assert.DoesNotContain(sql.Commands, command => command.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase));
            found.AddRange(page.Items.Select(x => x.Item.Id)); cursor = page.NextCursor;
        } while (cursor is not null);
        Assert.Equal(expected, found);
        Assert.Equal(found.Count, found.Distinct().Count());
    }

    [Fact]
    public async Task Deleted_anchor_does_not_shift_page_and_cursors_cannot_cross_entity_or_filters()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        var person = new Person { Name = "A" }; var other = new Person { Name = "B" };
        var movies = new[] { "A", "B", "C" }.Select(name => new Movie { Name = name, ProductionYear = 2020 }).ToArray();
        foreach (var movie in movies) movie.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Actor });
        db.AddRange(movies); db.Add(other); await db.SaveChangesAsync();
        var service = new MediaCreditsService(db);
        var first = await service.GetWorksAsync(true, person.Id, new() { Take = 1 });
        Assert.NotNull(first.NextCursor);
        foreach (var query in new[] { new CreditWorksQuery { Cursor = "invalid" },
            new() { Cursor = first.NextCursor, Family = 1 }, new() { Cursor = first.NextCursor, Section = 4 },
            new() { Cursor = first.NextCursor, SearchText = "A" } })
            await Assert.ThrowsAsync<ArgumentException>(() => service.GetWorksAsync(true, person.Id, query));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetWorksAsync(true, other.Id, new() { Cursor = first.NextCursor }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetWorksAsync(false, person.Id, new() { Cursor = first.NextCursor }));
        db.Remove(movies[0]); await db.SaveChangesAsync();
        var next = await service.GetWorksAsync(true, person.Id, new() { Cursor = first.NextCursor, Take = 2 });
        Assert.Equal(new[] { "B", "C" }, next.Items.Select(x => x.Item.Name)); Assert.Null(next.NextCursor);
        Assert.Equal(2, (await service.GetWorksAsync(true, person.Id, new())).TotalCount);
    }

    [Theory]
    [InlineData("光景", "光景")]
    [InlineData("ＡＢＣ", "abc")]
    [InlineData("100%_literal", "%_")]
    public async Task Works_and_section_counts_share_normalized_indexed_search(string title, string search)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        var person = new Person { Name = "Person" }; var movie = new Movie { Name = title };
        movie.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Actor }); db.Add(movie); await db.SaveChangesAsync();
        var service = new MediaCreditsService(db); var query = new CreditWorksQuery { SearchText = search };
        Assert.Equal(movie.Id, Assert.Single((await service.GetWorksAsync(true, person.Id, query)).Items).Item.Id);
        Assert.Equal(1, (await service.GetSectionsAsync(true, person.Id, query))[4]);
    }

    private sealed class Queries : DbCommandInterceptor
    {
        internal List<string> Commands { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        { Commands.Add(command.CommandText); return ValueTask.FromResult(result); }
    }
}
