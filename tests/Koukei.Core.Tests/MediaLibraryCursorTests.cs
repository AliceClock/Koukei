using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;

namespace Koukei.Core.Tests;

public sealed class MediaLibraryCursorTests
{
    [Fact]
    public async Task Cursor_end_is_authoritative_when_rows_are_deleted_after_the_first_page()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("deleted-page.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movies = Enumerable.Range(0, 5).Select(index => new Movie { Name = $"Movie {index}" }).ToArray();
        db.AddRange(movies); await db.SaveChangesAsync();
        var service = new MediaLibraryService(db);
        var first = await service.SearchAsync(new() { SortField = MediaLibrarySortField.Name,
            SortDirection = SortDirection.Ascending, Take = 2 });
        Assert.NotNull(first.NextCursor);
        db.Remove(movies[3]); db.Remove(movies[4]); await db.SaveChangesAsync();
        var last = await service.SearchAsync(new() { SortField = MediaLibrarySortField.Name,
            SortDirection = SortDirection.Ascending, Take = 2, Cursor = first.NextCursor });
        Assert.Equal(5, last.TotalCount);
        Assert.Equal(movies[2].Id, Assert.Single(last.Items).Id);
        Assert.Equal(2, last.Skip);
        Assert.Null(last.NextCursor);
    }

    [Theory]
    [InlineData(MediaLibrarySortField.Name, SortDirection.Ascending)]
    [InlineData(MediaLibrarySortField.Name, SortDirection.Descending)]
    [InlineData(MediaLibrarySortField.SortName, SortDirection.Ascending)]
    [InlineData(MediaLibrarySortField.ProductionYear, SortDirection.Ascending)]
    [InlineData(MediaLibrarySortField.ProductionYear, SortDirection.Descending)]
    [InlineData(MediaLibrarySortField.DateCreated, SortDirection.Descending)]
    [InlineData(MediaLibrarySortField.LastModified, SortDirection.Ascending)]
    public async Task Cursor_pages_match_ordering_without_duplicates_including_nulls_and_namesakes(MediaLibrarySortField field, SortDirection direction)
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("cursor.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        db.AddRange(Enumerable.Range(0, 17).Select(i => new Movie
        {
            Name = i % 3 == 0 ? "同名" : "Same", SortName = i % 2 == 0 ? "Z" : null,
            ForcedSortName = i % 7 == 0 ? "A" : null, ProductionYear = i % 4 == 0 ? null : 2000 + i % 3,
            DateCreated = DateTimeOffset.UnixEpoch.AddDays(i % 5)
        }));
        await db.SaveChangesAsync();
        var service = new MediaLibraryService(db);
        var all = await service.SearchAsync(new() { SortField = field, SortDirection = direction, Take = 100 });
        var query = new MediaLibraryQuery { SortField = field, SortDirection = direction, Take = 3 };
        var ids = new List<Guid>();
        do
        {
            var page = await service.SearchAsync(query);
            Assert.Equal(17, page.TotalCount);
            ids.AddRange(page.Items.Select(x => x.Id));
            query.Cursor = page.NextCursor;
            Assert.True(ids.Count <= 17);
        } while (query.Cursor is not null);
        Assert.Equal(all.Items.Select(x => x.Id), ids);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        query.Cursor = (await service.SearchAsync(new() { SortField = field, SortDirection = direction, Take = 3 })).NextCursor;
        query.SearchText = "changed";
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync(query));
    }
}
