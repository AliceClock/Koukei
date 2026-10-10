using System.Data.Common;
using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class MediaFileCursorTests
{
    [Fact]
    public async Task Cursor_preserves_timestamp_and_id_order_without_recounting_or_offset()
    {
        using var temp = new TempDirectory();
        var capture = new Capture();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(SqliteTestDatabase.CreateConnectionString(temp.GetPath("cursor.db")))
            .AddInterceptors(capture).Options);
        await db.Database.MigrateAsync();
        var date = DateTimeOffset.UtcNow;
        var files = Enumerable.Range(1, 9).Select(i => new MediaFile
        {
            Id = Guid.Parse($"00000000-0000-0000-0000-{i:D12}"),
            Path = temp.GetPath($"{i}.mkv"), DateDiscovered = date.AddDays(-(i / 4))
        }).ToArray();
        db.AddRange(files); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaFileService(db);
        capture.Commands.Clear();
        var first = await service.SearchAsync(new() { Take = 2 });
        Assert.Equal(9, first.TotalCount);
        Assert.Equal(files.Take(2).Select(f => f.Id), first.Items.Select(f => f.Id));
        Assert.Contains(capture.Commands, sql => sql.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase));
        // A deleted anchor must not invalidate continuation, and page size can change.
        await db.MediaFiles.IgnoreAutoIncludes().Where(f => f.Id == files[1].Id).ExecuteDeleteAsync();
        capture.Commands.Clear();
        var second = await service.SearchAsync(new() { Take = 3, Cursor = first.NextCursor });
        var third = await service.SearchAsync(new() { Take = 3, Cursor = second.NextCursor });
        var last = await service.SearchAsync(new() { Take = 3, Cursor = third.NextCursor });
        Assert.Equal(files.Skip(2).Select(f => f.Id), second.Items.Concat(third.Items).Concat(last.Items).Select(f => f.Id));
        Assert.Null(last.NextCursor);
        Assert.Equal(9, second.TotalCount); // First-page snapshot; refresh obtains a new count.
        Assert.All(capture.Commands, sql =>
        {
            Assert.DoesNotContain("OFFSET", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("COUNT(*)", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("MediaStreams", sql);
        });
        Assert.Empty(db.ChangeTracker.Entries());
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync(new() { Cursor = first.NextCursor, OnlyUnassigned = true }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync(new() { Cursor = "malformed" }));
        Assert.Equal(8, (await service.SearchAsync(new() { Take = 60 })).TotalCount);
    }

    private sealed class Capture : DbCommandInterceptor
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
