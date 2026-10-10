using System.Data.Common;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class MetadataRefreshContextTests
{
    [Fact]
    public async Task Context_projection_batches_direct_memberships_without_loading_entities()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var observer = new QueryObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection).EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var libraries = new[] { new MediaLibrary { Name = "Same" }, new MediaLibrary { Name = "Same" } };
        var movies = Enumerable.Range(0, 401).Select(_ => new Movie { Name = "Same" }).ToArray();
        var album = new MusicAlbum { Name = "Same" };
        db.AddRange(libraries); db.AddRange(movies); db.Add(album);
        db.Add(new LibraryMembership { Item = movies[0], Library = libraries[0] });
        foreach (var library in libraries)
            db.Add(new LibraryMembership { Item = movies[1], Library = library });
        db.Add(new LibraryMembership { Item = album, Library = libraries[1] });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        observer.Sql.Clear();
        observer.Entities = 0;
        var store = new MetadataStore(db);
        var ids = movies.Select(item => item.Id).Append(album.Id).Append(movies[0].Id).Append(Guid.NewGuid()).ToArray();
        var contexts = await store.GetRefreshContextsAsync(ids);
        Assert.Equal(402, contexts.Count);
        Assert.Equal(ids.Distinct().Take(402), contexts.Select(item => item.ItemId));
        Assert.Equal(libraries[0].Id, contexts[0].LibraryId);
        Assert.Equal(libraries.Select(item => item.Id).Order(), contexts[1].LibraryIds);
        Assert.Null(contexts[1].LibraryId);
        Assert.Empty(contexts[2].LibraryIds); Assert.Null(contexts[2].LibraryId);
        Assert.Equal(MediaItemKind.MusicAlbum, contexts[^1].ItemKind);
        Assert.Equal(libraries[1].Id, contexts[^1].LibraryId);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(0, observer.Entities);
        Assert.Equal(4, observer.Sql.Count);
        Assert.All(observer.Sql, sql =>
        {
            Assert.DoesNotContain("ItemPersons", sql);
            Assert.DoesNotContain("ArtworkAssets", sql);
            Assert.DoesNotContain("MediaFiles", sql);
        });
        observer.Sql.Clear();
        Assert.Empty(await store.GetRefreshContextsAsync([])); Assert.Empty(observer.Sql);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.GetRefreshContextsAsync(ids, canceled.Token));
        Assert.Empty(observer.Sql);
        Assert.Equal(MediaItemKind.Movie, await store.GetItemKindAsync(movies[0].Id));
        Assert.Equal(MediaItemKind.MusicAlbum, await store.GetItemKindAsync(album.Id));
        Assert.Null(await store.GetItemKindAsync(Guid.NewGuid()));
        Assert.Equal(3, observer.Sql.Count);
        Assert.Equal(0, observer.Entities);
        Assert.All(observer.Sql, sql => Assert.DoesNotContain("\"Name\"", sql));
        db.Remove(await db.Movies.SingleAsync(item => item.Id == movies[0].Id));
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Empty(await store.GetRefreshContextsAsync([movies[0].Id]));
        Assert.Null(await store.GetItemKindAsync(movies[0].Id));
    }

    private sealed class QueryObserver : DbCommandInterceptor, IMaterializationInterceptor
    {
        public int Entities;
        public object InitializedInstance(MaterializationInterceptionData materializationData, object entity)
        {
            Entities++;
            return entity;
        }
        public List<string> Sql { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Sql.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
