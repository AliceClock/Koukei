using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class OrganizationHistoryCursorTests
{
    [Fact]
    public async Task History_cursor_keeps_descending_timestamp_id_order_and_kind_scope()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var stamp = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var operations = Enumerable.Range(0, 7).Select(i => new MediaOrganizationOperation
        { Kind = MediaOrganizationOperationKind.Organize, DateCreated = stamp.AddDays(i / 3), Description = "Same" }).ToArray();
        db.AddRange(operations);
        db.Add(new MediaOrganizationOperation { Kind = MediaOrganizationOperationKind.Undo, DateCreated = stamp.AddDays(10) });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db);
        MediaOrganizationHistoryQuery Query(string? cursor = null, int take = 2) => new()
        { Cursor = cursor, Take = take, Kind = MediaOrganizationOperationKind.Organize };
        var first = await service.GetHistoryAsync(Query());
        var actual = first.Items.ToList();
        var next = first.NextCursor;
        while (next is not null)
        {
            var page = await service.GetHistoryAsync(Query(next));
            Assert.Equal(actual.Count, page.Skip);
            Assert.Equal(7, page.TotalCount);
            actual.AddRange(page.Items);
            Assert.True(actual.Count <= 7);
            next = page.NextCursor;
        }
        Assert.Equal(operations.OrderByDescending(x => x.DateCreated).ThenByDescending(x => x.Id.ToString(), StringComparer.Ordinal).Select(x => x.Id), actual.Select(x => x.Id));
        Assert.Equal(8, (await service.GetHistoryAsync(new())).TotalCount);
        Assert.Empty(db.ChangeTracker.Entries());
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetHistoryAsync(new() { Cursor = first.NextCursor }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetHistoryAsync(new() { Cursor = "invalid" }));
        var keep = first.Items.Select(x => x.Id).ToArray();
        await db.MediaOrganizationOperations.Where(x => !keep.Contains(x.Id)).ExecuteDeleteAsync();
        var last = await service.GetHistoryAsync(Query(first.NextCursor));
        Assert.Empty(last.Items);
        Assert.Null(last.NextCursor);
    }
}
