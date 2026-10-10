using System.Data.Common;
using Koukei.Core.Tests.Infrastructure;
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

public sealed class FileReadBoundaryTests
{
    public static IEnumerable<object[]> Cases() =>
        from operation in new[] { "search", "id", "path", "technical", "ownership", "version", "part", "paths-playback", "related", "registered", "imported", "attention" }
        from borrow in new[] { false, true }
        from fail in operation is "id" or "path" ? new bool?[] { false, true } : new bool?[] { null }
        select new object[] { operation, borrow, fail };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task File_reads_share_snapshot_and_preserve_drafts_and_outer_work(string operation, bool borrow, bool? fail)
    {
        var token = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync(token);
        var observer = new Observer();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection).AddInterceptors(observer).Options);
        await TestDatabase.CopyTemplateIntoAsync(connection, token);
        var movie = new Movie { Name = "Movie" }.WithMediaFile("C:/snapshot/movie.mkv");
        var video = new Koukei.Data.Entities.Video.Video { Name = "Extra" }.WithMediaFile("C:/snapshot/extra.mkv");
        var library = new MediaLibrary { Name = "Original" };
        db.AddRange(movie, video, library);
        db.MediaRelatedVideos.Add(new() { OwnerItem = movie, VideoItem = video });
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var version = movie.Versions.Single(); var part = version.Parts.Single(); var file = part.File;
        var service = new MediaFileService(db);
        var paths = Enumerable.Range(0, 400).Select(x => $"C:/snapshot/unknown-{x}.mkv").Append(file.Path).ToArray();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior work" };
        if (borrow) { db.Add(sentinel); await db.SaveChangesAsync(token); }
        var draft = await db.MediaLibraries.SingleAsync(x => x.Id == library.Id, token); draft.Name = "Unsaved";
        async Task Read()
        {
            switch (operation)
            {
                case "registered": Assert.Equal(file.Path, Assert.Single(await service.GetRegisteredPathsAsync(paths, token))); break;
                case "imported": Assert.Equal(file.Path, Assert.Single(await service.GetImportedPathsAsync(paths, token))); break;
                case "attention": Assert.Equal(0, (await service.SearchAttentionAsync(null, 60, token)).TotalCount); break;
                case "search": Assert.Equal(2, (await service.SearchAsync(new(), token)).TotalCount); break;
                case "id": Assert.Equal(file.Id, (await service.GetAsync(file.Id, cancellationToken: token))!.Id); break;
                case "path": Assert.Equal(file.Id, (await service.GetByPathAsync(file.Path, cancellationToken: token))!.Id); break;
                case "technical": Assert.Equal(file.Id, (await service.GetTechnicalDetailsAsync(file.Id, token))!.Id); break;
                case "ownership": Assert.Equal(movie.Id, (await service.GetOwnershipAsync([file.Id], token))[file.Id].UniqueMediaItemId); break;
                case "version": Assert.Equal(part.Id, Assert.Single(await service.GetVersionPlaybackAsync(movie.Id, version.Id, token)).VersionPartId); break;
                case "part": Assert.Equal(part.Id, (await service.GetPartPlaybackAsync(movie.Id, part.Id, token)).VersionPartId); break;
                case "paths-playback": Assert.Equal(movie.Id, Assert.Single(await service.GetPlaybackItemsByPathsAsync([file.Path], token)).MediaItemId); break;
                default: Assert.Equal(video.Id, Assert.Single(await new MediaRelatedVideoService(db).GetForOwnerAsync(movie.Id, token)).VideoItemId); break;
            }
        }
        foreach (var injectFailure in fail is null ? new[] { false, true, false } : fail.Value ? new[] { true, false } : new[] { false })
        {
            observer.Commands = 0;
            observer.Transactions.Clear();
            observer.FailAt = injectFailure ? 2 : null;
            observer.Enabled = true;
            if (injectFailure) await Assert.ThrowsAsync<InjectedFailure>(Read); else await Read();
            observer.Enabled = false;
            Assert.True(observer.Commands >= 2);
            Assert.Single(observer.Transactions);
            Assert.DoesNotContain(null, observer.Transactions);
            Assert.Same(outer, db.Database.CurrentTransaction);
            Assert.True(db.HasPendingChanges);
            Assert.Equal("Unsaved", draft.Name);
            Assert.Equal("Original", await db.MediaLibraries.AsNoTracking().Where(x => x.Id == library.Id).Select(x => x.Name).SingleAsync(token));
            if (borrow) Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
        if (outer is not null)
        {
            Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token)); await outer.RollbackAsync(token);
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
        Assert.Null(db.Database.CurrentTransaction);
        Assert.Null(await service.GetAsync(Guid.NewGuid(), cancellationToken: token));
        Assert.Null(db.Database.CurrentTransaction);
    }

    private sealed class InjectedFailure : Exception;
    private sealed class Observer : DbCommandInterceptor
    {
        public bool Enabled; public int Commands; public int? FailAt;
        public HashSet<DbTransaction?> Transactions { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Enabled) { Transactions.Add(command.Transaction); if (++Commands == FailAt) throw new InjectedFailure(); }
            return ValueTask.FromResult(result);
        }
    }
}
