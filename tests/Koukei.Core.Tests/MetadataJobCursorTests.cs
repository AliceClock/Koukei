using System.Data.Common;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class MetadataJobCursorTests
{
    [Fact]
    public async Task Job_detail_projects_names_in_two_queries_without_loading_media_aggregates()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var observer = new QueryObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection)
            .EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var stamp = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var media = Enumerable.Range(0, 501).Select(i => i % 2 == 0
            ? (MediaItem)new Movie { Name = "Same title" }
            : new Koukei.Data.Entities.Document.Book.Book { Name = "同名书籍" }).ToArray();
        var job = new MetadataRefreshJob
        {
            Trigger = Koukei.Data.Enums.MetadataRefreshTrigger.Import,
            Mode = Koukei.Data.Enums.MetadataRefreshMode.FillMissing,
            PreferredLanguage = "zh", Region = "CN", TotalItems = media.Length,
            Status = Koukei.Data.Enums.MetadataRefreshJobStatus.Interrupted,
            StartedAt = stamp, CompletedAt = stamp.AddMinutes(1), CancellationRequestedAt = stamp,
            ErrorMessage = "Interrupted",
            Items = media.Select(item => new MetadataRefreshJobItem
            {
                Item = item, ProviderKey = "provider", ExternalId = item.Id.ToString(), CandidateScore = 0.75,
                ChangeSummaryJson = "{\"OutcomeCode\":\"offline\"}", ErrorMessage = "offline",
                Status = Koukei.Data.Enums.MetadataRefreshItemStatus.Failed,
                StartedAt = stamp, CompletedAt = stamp.AddSeconds(1)
            }).ToList()
        };
        db.Add(job);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear(); observer.Sql.Clear(); observer.Entities = 0;
        var store = new MetadataStore(db);
        var detail = await store.GetRefreshJobAsync(job.Id);
        Assert.NotNull(detail);
        Assert.Equal(2, observer.Sql.Count);
        Assert.Equal(0, observer.Entities);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.DoesNotContain(observer.Sql, sql => sql.Contains("Artwork", StringComparison.Ordinal) ||
            sql.Contains("VersionParts", StringComparison.Ordinal) || sql.Contains("ItemPeople", StringComparison.Ordinal));
        Assert.Equal(job.Trigger, detail.Trigger); Assert.Equal(job.Mode, detail.Mode);
        Assert.Equal(job.Status, detail.Status); Assert.Equal(job.PreferredLanguage, detail.PreferredLanguage);
        Assert.Equal(job.Region, detail.Region); Assert.Equal(job.CancellationRequestedAt, detail.CancellationRequestedAt);
        Assert.Equal(job.CompletedAt, detail.CompletedAt); Assert.Equal(job.ErrorMessage, detail.ErrorMessage);
        Assert.Equal(501, detail.Items.Count);
        Assert.Equal(job.Items.OrderBy(x => x.Id.ToString(), StringComparer.Ordinal).Select(x => x.Id), detail.Items.Select(x => x.Id));
        Assert.All(detail.Items, item =>
        {
            Assert.Equal(media.Single(x => x.Id == item.ItemId).Name, item.ItemName);
            Assert.Equal(job.Id, item.MetadataRefreshJobId);
            Assert.Equal(item.ItemId.ToString(), item.ExternalId);
            Assert.Equal("provider", item.ProviderKey); Assert.Equal(0.75, item.CandidateScore);
            Assert.Equal("offline", item.ErrorMessage); Assert.Equal(stamp.AddSeconds(1), item.CompletedAt);
            Assert.Equal("{\"OutcomeCode\":\"offline\"}", item.ChangeSummaryJson);
        });
        await db.MediaItems.IgnoreAutoIncludes().Where(x => x.Id == media[0].Id)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.Name, "Renamed"));
        Assert.Equal("Renamed", (await store.GetRefreshJobAsync(job.Id))!.Items.Single(x => x.ItemId == media[0].Id).ItemName);
        await db.MediaItems.IgnoreAutoIncludes().Where(x => x.Id == media[1].Id).ExecuteDeleteAsync();
        Assert.Equal(500, (await store.GetRefreshJobAsync(job.Id))!.Items.Count);
        observer.Sql.Clear();
        Assert.Null(await store.GetRefreshJobAsync(Guid.NewGuid()));
        Assert.Single(observer.Sql);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.GetRefreshJobAsync(job.Id, canceled.Token));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Job_cards_use_scoped_keyset_pages_without_entities_offset_or_repeated_count()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var observer = new QueryObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection)
            .EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var library = new MediaLibrary { Name = "Same" };
        var otherLibrary = new MediaLibrary { Name = "Same" };
        var media = new Movie { Name = "Item" };
        var stamp = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var jobs = Enumerable.Range(0, 7).Select(i => new MetadataRefreshJob
        { MediaLibrary = library, CreatedAt = stamp.AddDays(i / 3), TotalItems = 1, ErrorMessage = "Diagnostic " + i }).ToArray();
        jobs[0].Items.Add(new MetadataRefreshJobItem { Item = media });
        db.AddRange(library, otherLibrary, media);
        db.AddRange(jobs);
        db.Add(new MetadataRefreshJob { MediaLibrary = otherLibrary, CreatedAt = stamp.AddDays(10) });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        observer.Sql.Clear(); observer.Entities = 0;
        var store = new MetadataStore(db);
        var first = await store.GetRefreshJobsAsync(library.Id, take: 2);
        Assert.Equal(2, observer.Sql.Count);
        var actual = first.Items.ToList();
        var next = first.NextCursor;
        while (next is not null)
        {
            observer.Sql.Clear();
            var page = await store.GetRefreshJobsAsync(library.Id, next, 2);
            Assert.Single(observer.Sql);
            Assert.DoesNotContain("OFFSET", observer.Sql[0], StringComparison.OrdinalIgnoreCase);
            Assert.Equal(7, page.TotalCount);
            Assert.Equal(actual.Count, page.Skip);
            actual.AddRange(page.Items);
            Assert.True(actual.Count <= 7);
            next = page.NextCursor;
        }
        Assert.Equal(jobs.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id.ToString(), StringComparer.Ordinal).Select(x => x.Id), actual.Select(x => x.Id));
        Assert.All(actual, x => Assert.Equal(jobs.Single(job => job.Id == x.Id).ErrorMessage, x.ErrorMessage));
        Assert.Equal(0, observer.Entities);
        Assert.Empty(db.ChangeTracker.Entries());
        await Assert.ThrowsAsync<ArgumentException>(() => store.GetRefreshJobsAsync(otherLibrary.Id, first.NextCursor));
        await Assert.ThrowsAsync<ArgumentException>(() => store.GetRefreshJobsAsync(cursor: first.NextCursor));
        await Assert.ThrowsAsync<ArgumentException>(() => store.GetRefreshJobsAsync(cursor: "invalid"));
        var keep = first.Items.Select(x => x.Id).ToArray();
        await db.MetadataRefreshJobs.Where(x => !keep.Contains(x.Id)).ExecuteDeleteAsync();
        var last = await store.GetRefreshJobsAsync(library.Id, first.NextCursor);
        Assert.Empty(last.Items);
        Assert.Null(last.NextCursor);
    }

    private sealed class QueryObserver : DbCommandInterceptor, IMaterializationInterceptor
    {
        internal int Entities;
        internal List<string> Sql = [];
        public object InitializedInstance(MaterializationInterceptionData data, object entity) { Entities++; return entity; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken token = default)
        { Sql.Add(command.CommandText); return ValueTask.FromResult(result); }
    }
}
