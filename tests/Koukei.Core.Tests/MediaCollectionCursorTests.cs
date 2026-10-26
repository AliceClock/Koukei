using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Services;

namespace Koukei.Core.Tests;

public sealed class MediaCollectionCursorTests
{
    [Theory]
    [InlineData(SortDirection.Ascending)]
    [InlineData(SortDirection.Descending)]
    public async Task Forced_sort_name_controls_order_and_cursor_anchor(SortDirection direction)
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("forced.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var first = new MovieSeries { Name = "A", SortName = "A", ForcedSortName = "Z" };
        var second = new MovieSeries { Name = "Z", SortName = "Z", ForcedSortName = "A" };
        db.AddRange(first, second); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaCollectionService(db);
        var page = await service.SearchAsync(new() { Kind = MediaItemKind.MovieSeries, SortDirection = direction, Take = 1 });
        Assert.Equal(direction == SortDirection.Ascending ? second.Id : first.Id, Assert.Single(page.Items).Id);
        var next = await service.SearchAsync(new() { Kind = MediaItemKind.MovieSeries, SortDirection = direction,
            Take = 1, Cursor = page.NextCursor });
        Assert.Equal(direction == SortDirection.Ascending ? first.Id : second.Id, Assert.Single(next.Items).Id);
        Assert.Null(next.NextCursor);
        var initial = await service.SearchAsync(new() { Kind = MediaItemKind.MovieSeries, NameInitial = "Z" });
        Assert.Equal(first.Id, Assert.Single(initial.Items).Id);
    }

    [Theory]
    [InlineData(MediaItemKind.MovieSeries)]
    [InlineData(MediaItemKind.TvSeason)]
    public async Task Cursor_matches_all_sort_orders_with_nulls_and_same_names(MediaItemKind kind)
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("cursor.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var parent = new TvSeries { Name = "Parent" };
        for (var i = 0; i < 7; i++)
        {
            MediaItem item = kind == MediaItemKind.TvSeason
                ? new TvSeason { Membership = MediaMembership.ForParent(parent), IndexNumber = i < 4 ? i : null }
                : new MovieSeries();
            item.Name = i % 2 == 0 ? "同名" : "Name";
            item.SortName = i % 3 == 0 ? "Sort" : null;
            item.ProductionYear = i % 3 == 0 ? null : 2020 + i % 2;
            item.DateCreated = DateTimeOffset.UnixEpoch.AddDays(i % 3);
            db.Add(item);
        }
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaCollectionService(db);
        foreach (var field in Enum.GetValues<MediaLibrarySortField>().Except([MediaLibrarySortField.CommunityRating, MediaLibrarySortField.Duration]))
        foreach (var direction in Enum.GetValues<SortDirection>())
        {
            var expected = await service.SearchAsync(new() { Kind = kind, SortField = field, SortDirection = direction, Take = 50 });
            var actual = new List<Guid>(); string? cursor = null;
            do
            {
                var page = await service.SearchAsync(new() { Kind = kind, SortField = field,
                    SortDirection = direction, Cursor = cursor, Take = 2 });
                Assert.Equal(7, page.TotalCount);
                Assert.Equal(actual.Count, page.Skip);
                actual.AddRange(page.Items.Select(item => item.Id));
                cursor = page.NextCursor;
                Assert.True(actual.Count <= 7, "Cursor must advance without duplicate rows.");
            } while (cursor is not null);
            Assert.Equal(expected.Items.Select(item => item.Id), actual);
        }
    }

    [Fact]
    public async Task Cursor_survives_deleted_anchor_and_rejects_changed_scope()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("deleted.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var items = Enumerable.Range(0, 5).Select(i => new MovieSeries { Name = $"Group {i}" }).ToArray();
        db.AddRange(items); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaCollectionService(db);
        var first = await service.SearchAsync(new() { Kind = MediaItemKind.MovieSeries, Take = 2 });
        Assert.NotNull(first.NextCursor);
        var anchor = await db.MediaItems.FindAsync(first.Items[^1].Id);
        db.Remove(anchor!); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var next = await service.SearchAsync(new() { Kind = MediaItemKind.MovieSeries, Cursor = first.NextCursor, Take = 3 });
        Assert.Equal(items.Skip(2).Select(item => item.Id), next.Items.Select(item => item.Id));
        Assert.Null(next.NextCursor);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync(new()
            { Kind = MediaItemKind.MovieSeries, Cursor = first.NextCursor, SearchText = "changed" }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync(new()
            { Kind = MediaItemKind.MovieSeries, Cursor = "invalid" }));
    }
}
