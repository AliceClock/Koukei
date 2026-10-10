using Koukei.Core.Tests.Infrastructure;
using System.Data.Common;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class SqliteSimilarityTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(2020)]
    public async Task Pruned_ranking_matches_complete_ordering_for_every_sort_key(int? year)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var library = new MediaLibrary { Name = "Included" }; var other = new MediaLibrary { Name = "Excluded" };
        var genre = new Genre { Name = "Genre" }; var tag = new Tag { Name = "Tag" }; var rating = new Rating { Source = "Provider" };
        var movies = Enumerable.Range(0, 60).Select(i => new Movie
        {
            Name = i % 3 == 0 ? "星空 Signal" : i % 3 == 1 ? "Signal part" : "Unrelated",
            SortName = i % 4 == 0 ? null : "Name " + i % 5, ForcedSortName = i % 7 == 0 ? "First" : null,
            ProductionYear = i % 4 == 0 ? null : 2018 + i % 5,
            LibraryMemberships = [new() { Library = i % 7 == 0 ? other : library }],
            Genres = i % 2 == 0 ? [new() { Genre = genre }] : [],
            Tags = i % 3 == 0 ? [new() { Tag = tag }] : [],
            Ratings = [new() { Rating = rating, Value = i % 4 == 0 ? null : i % 5 }]
        }).ToArray();
        db.AddRange(movies); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var ordered = movies.Where(movie => movie.LibraryMemberships.Single().LibraryId == library.Id)
            .OrderByDescending(movie => movie.Genres.Count * 4 + movie.Tags.Count * 2)
            .ThenBy(movie => year.HasValue && movie.ProductionYear.HasValue ? Math.Abs(movie.ProductionYear.Value - year.Value) : int.MaxValue)
            .ThenByDescending(movie => movie.Ratings.Single().Value ?? 0)
            .ThenByDescending(movie => SqliteQueryFunctions.NameSimilarity("星空 Signal", movie.Name))
            .ThenBy(movie => movie.ForcedSortName ?? movie.SortName ?? movie.Name, StringComparer.Ordinal)
            .ThenBy(movie => movie.Id.ToString().ToUpperInvariant(), StringComparer.Ordinal).Select(movie => movie.Id).ToArray();
        foreach (var take in new[] { -1, 1, 5, 12, 40 })
        {
            var actual = await SimilarityCandidateQuery.ReadAsync(db, MediaItemKind.Movie, [], [library.Id], [genre.Id], [tag.Id], year, "星空 Signal", take, default);
            Assert.Equal(ordered.Take(Math.Clamp(take, 1, 12)), actual);
        }
    }

    [Fact]
    public async Task Name_scoring_preserves_boundary_ties_and_skips_lower_priority_candidates()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var library = new MediaLibrary { Name = "Library" };
        var source = new Movie { Name = "Needle Target", ProductionYear = 2020, LibraryMemberships = [new() { Library = library }] };
        var match = new Movie { Name = "Needle Target", SortName = "Z", ProductionYear = 2020, LibraryMemberships = [new() { Library = library }] };
        var tie = new Movie { Name = "Other", SortName = "A", ProductionYear = 2020, LibraryMemberships = [new() { Library = library }] };
        db.AddRange(source, match, tie);
        for (var i = 0; i < 100; i++) db.Add(new Movie { Name = "Needle Target", ProductionYear = 2019, LibraryMemberships = [new() { Library = library }] });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var calls = 0;
        ((SqliteConnection)db.Database.GetDbConnection()).CreateFunction<string,string,int>("koukei_name_similarity", (left,right) =>
        { calls++; return SqliteQueryFunctions.NameSimilarity(left,right); }, isDeterministic: true);
        var result = await new MediaLibraryService(db).GetSimilarAsync(source.Id, 1);
        Assert.Equal(match.Id, Assert.Single(result).Id);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Source_projection_does_not_load_details_or_track_entities()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var capture = new QueryCapture();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection).AddInterceptors(capture).Options);
        await db.Database.MigrateAsync();
        var library = new MediaLibrary { Name = "Movies" };
        var source = new Movie { Name = "Source", Overview = new string('x', 100000), LibraryMemberships = [new() { Library = library }] };
        var candidate = new Movie { Name = "Candidate", LibraryMemberships = [new() { Library = library }] };
        db.AddRange(source, candidate); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); capture.Commands.Clear();
        var result = await new MediaLibraryService(db).GetSimilarAsync(source.Id);
        Assert.Equal(candidate.Id, Assert.Single(result).Id);
        Assert.Empty(db.ChangeTracker.Entries());
        var sourceSql = capture.Commands[0];
        foreach (var unused in new[] { "Overview", "MediaFiles", "MediaStreams", "MediaVersions", "FileAttachments", "ArtworkAssets", "ItemPeople" })
            Assert.DoesNotContain(unused, sourceSql, StringComparison.Ordinal);
        Assert.Contains(capture.Commands, sql => sql.Contains("UNION ALL", StringComparison.Ordinal) && sql.Contains("ItemGenres", StringComparison.Ordinal) && sql.Contains("ItemTags", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Episode_uses_series_terms_and_direct_episode_library_without_inventing_inclusions()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var library = new MediaLibrary { Name = "Episodes" };
        var genre = new Genre { Name = "Science fiction" };
        var source = new TvSeries { Name = "Series", ProductionYear = 2020, Genres = [new() { Genre = genre }] };
        var season = new TvSeason { Name = "Season" }; season.SetParentId(source.Id);
        var episode = new TvEpisode { Name = "Episode", LibraryMemberships = [new() { Library = library }] }; episode.SetParentId(season.Id);
        var best = new TvSeries { Name = "Distant", ProductionYear = 2022, Genres = [new() { Genre = genre }], LibraryMemberships = [new() { Library = library }] };
        var weaker = new TvSeries { Name = "Series", ProductionYear = 2020, LibraryMemberships = [new() { Library = library }] };
        db.AddRange(source, season, episode, best, weaker); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var result = await new MediaLibraryService(db).GetSimilarAsync(episode.Id);
        Assert.Equal([best.Id, weaker.Id], result.Select(item => item.Id));
        Assert.False(await db.LibraryMemberships.AnyAsync(link => link.ItemId == source.Id));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Cached_sql_scoring_matches_token_semantics_when_the_source_changes()
    {
        await using var database = await TestDatabase.CreateAsync();
        await database.Context.Database.OpenConnectionAsync();
        (string Source, string Candidate)[] inputs =
        [
            ("Title One", "title-one"), ("Title One", "Title Two"), ("Title One", "title-one"),
            ("Completely Different", "title-one"), ("Completely Different", "Different"),
            ("同名作品", "同名作品"), ("x", "x"), ("", "Anything"), ("Title One", "Title Two")
        ];
        foreach (var (source, candidate) in inputs)
        {
            var score = await database.Context.Database.SqlQuery<int>($"SELECT koukei_name_similarity({source}, {candidate}) AS Value").SingleAsync();
            Assert.Equal(Koukei.Data.SqliteQueryFunctions.NameSimilarity(source, candidate), score);
        }
    }

    private sealed class QueryCapture : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        { Commands.Add(command.CommandText); return ValueTask.FromResult(result); }
    }
}
