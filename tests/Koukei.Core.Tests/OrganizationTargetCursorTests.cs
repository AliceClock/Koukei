using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class OrganizationTargetCursorTests
{
    [Fact]
    public async Task Target_pages_preserve_effective_sort_identity_and_scope_without_materializing_entities()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var observer = new EntityObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection).EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var albums = Enumerable.Range(0, 7).Select(i => new MusicAlbum
        { Name = "Same", SortName = "Tie", ForcedSortName = i == 6 ? "A" : null, IndexNumber = i }).ToArray();
        var file = new MediaFile { Path = "C:\\media\\target.flac" };
        var version = MediaVersion.ForFile(file.Id);
        version.MediaClass = MediaType.Audio;
        albums[0].Versions.Add(version);
        db.Add(file);
        db.AddRange(albums);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        observer.Count = 0;
        var service = new MediaOrganizationService(db);
        MediaOrganizationTargetQuery Query(string? cursor = null, int take = 2) => new()
        { Cursor = cursor, Take = take, Kind = MediaItemKind.MusicAlbum, OnlyUnmanaged = true, SearchText = "Same" };
        var first = await service.GetTargetsAsync(Query());
        Assert.Equal(albums[6].Id, first.Items[0].Id);
        var actual = first.Items.ToList();
        var next = first.NextCursor;
        while (next is not null)
        {
            var page = await service.GetTargetsAsync(Query(next));
            Assert.Equal(actual.Count, page.Skip);
            Assert.Equal(7, page.TotalCount);
            actual.AddRange(page.Items);
            Assert.True(actual.Count <= 7);
            next = page.NextCursor;
        }
        Assert.Equal(new[] { albums[6].Id }.Concat(albums.Take(6).OrderBy(x => x.Id.ToString(), StringComparer.Ordinal).Select(x => x.Id)),
            actual.Select(x => x.Id));
        Assert.All(actual, value =>
        {
            Assert.Equal(MediaItemKind.MusicAlbum, value.Kind);
            Assert.Equal(albums.Single(x => x.Id == value.Id).IndexNumber, value.IndexNumber);
            Assert.Equal(MediaCollectionScopeKind.Unmanaged, value.ScopeKind);
            Assert.Empty(value.LibraryIds);
        });
        Assert.Equal(0, observer.Count);
        Assert.Empty(db.ChangeTracker.Entries());
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetTargetsAsync(new()
        { Cursor = first.NextCursor, Kind = MediaItemKind.MusicAlbum, SearchText = "Same" }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetTargetsAsync(new()
        { Cursor = first.NextCursor, Kind = MediaItemKind.MusicAlbum, OnlyUnmanaged = true, SearchText = "different" }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetTargetsAsync(new()
        { Cursor = first.NextCursor, Kind = MediaItemKind.MusicAlbum, OnlyUnmanaged = true, SearchText = "Same", ParentCollectionId = Guid.NewGuid() }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetTargetsAsync(new() { Cursor = "invalid" }));
        var keep = first.Items.Select(x => x.Id).ToArray();
        await db.MediaItems.IgnoreAutoIncludes().Where(x => !keep.Contains(x.Id)).ExecuteDeleteAsync();
        var last = await service.GetTargetsAsync(Query(first.NextCursor));
        Assert.Empty(last.Items);
        Assert.Null(last.NextCursor);
    }

    private sealed class EntityObserver : IMaterializationInterceptor
    {
        internal int Count;
        public object InitializedInstance(MaterializationInterceptionData data, object entity)
        { Count++; return entity; }
    }
}
