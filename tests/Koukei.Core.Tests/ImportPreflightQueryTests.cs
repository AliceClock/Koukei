using System.Data.Common;
using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class ImportPreflightQueryTests
{
    [Fact]
    public async Task Shared_file_owners_are_aggregated_in_sql_and_unique_identity_is_scoped_to_library()
    {
        using var temp = new TempDirectory();
        var capture = new QueryCapture();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(SqliteTestDatabase.CreateConnectionString(temp.GetPath("preflight.db")))
            .AddInterceptors(capture).Options);
        await db.Database.MigrateAsync();
        var firstLibrary = new MediaLibrary { Name = "Same" }; var otherLibrary = new MediaLibrary { Name = "Same" };
        var file = new MediaFile { Path = temp.GetPath("shared.mkv") };
        var works = Enumerable.Range(0, 24).Select(i => new Movie
        {
            Name = "Same", LibraryMemberships = [new() { Library = i == 0 ? firstLibrary : otherLibrary }],
            Versions = [MediaVersion.ForFile(file.Id), MediaVersion.ForFile(file.Id, false)]
        }).ToArray();
        db.Add(file); db.AddRange(works); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaImportService(db);
        capture.Commands.Clear();
        var scoped = Assert.Single(await service.PreflightPathsAsync([file.Path, file.Path], libraryId: firstLibrary.Id));
        Assert.Equal(works[0].Id, scoped.MediaItemId);
        Assert.Equal(MediaFileRole.Playable, scoped.Role);
        Assert.Equal(2, capture.Commands.Count);
        Assert.Contains("GROUP BY", capture.Commands[1], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("COUNT(*)", capture.Commands[1], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("DISTINCT", capture.Commands[1], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Overview", capture.Commands[1]);
        Assert.Empty(db.ChangeTracker.Entries());

        capture.Commands.Clear();
        var paths = new[] { file.Path }.Concat(Enumerable.Range(0, 800).Select(i => temp.GetPath($"missing-{i}.mkv")))
            .Append(file.Path).ToArray();
        var shared = Assert.Single(await service.PreflightPathsAsync(paths));
        Assert.Null(shared.MediaItemId);
        Assert.Equal(file.Id, shared.MediaFileId);
        // Three path batches; only the batch containing registered files reads ownership.
        Assert.Equal(4, capture.Commands.Count);
        Assert.Single(capture.Commands.Where(sql => sql.Contains("GROUP BY", StringComparison.OrdinalIgnoreCase)));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    private sealed class QueryCapture : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
