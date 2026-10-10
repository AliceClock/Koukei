using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Application.Tests;

public sealed class MediaAttentionBusTests
{
    [Fact]
    public async Task Supplementary_unicode_names_keep_database_order_across_cursor_pages()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("attention-unicode");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var names = new[] { "\uE000.mkv", "\U00010000.mkv" };
        foreach (var name in names) db.MediaFiles.Add(new() { Path = Path.Combine(directory.Path, name), FileName = name,
            LastProbeAt = DateTimeOffset.UnixEpoch, ProbeStatus = Koukei.Data.Enums.MediaFileProbeStatus.Failed });
        await db.SaveChangesAsync(token);
        var bus = scope.ServiceProvider.GetRequiredService<IMediaAttentionBus>();
        var first = await bus.SearchAsync(new() { Group = MediaAttentionGroup.Files, Take = 1 }, token);
        Assert.Equal(names[0], Assert.Single(first.Items).Title);
        var last = await bus.SearchAsync(new() { Group = MediaAttentionGroup.Files, Take = 1, Cursor = first.NextCursor }, token);
        Assert.Equal(names[1], Assert.Single(last.Items).Title); Assert.Null(last.NextCursor);
    }

    [Fact]
    public async Task Mixed_pages_match_the_complete_order_and_summary_without_losing_group_boundaries()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("attention-merge");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        for (var i = 0; i < 12; i++)
        {
            db.MediaItems.Add(new Koukei.Data.Entities.Video.Video { Name = $"Mixed {i:D2}" });
            db.MediaFiles.Add(new() { Path = Path.Combine(directory.Path, $"Mixed {i:D2}.mkv"),
                FileName = $"Mixed {i:D2}", ProbeStatus = Koukei.Data.Enums.MediaFileProbeStatus.Failed });
        }
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaAttentionBus>();
        var reference = await bus.SearchAsync(new() { SearchText = "mixed", Take = 100 }, token);
        Assert.Equal(24, reference.TotalCount);
        var summary = await bus.GetSummaryAsync(new() { SearchText = "mixed" }, token);
        Assert.Equal(24, summary.TotalCount); Assert.Equal(12, summary.GroupCounts[MediaAttentionGroup.Organization]);
        string? cursor = null;
        for (var skip = 0; skip < 24; skip += 3)
        {
            var page = await bus.SearchAsync(new() { SearchText = "mixed", Cursor = cursor, Take = 3 }, token);
            Assert.Equal(24, page.TotalCount);
            Assert.Equal(reference.Items.Skip(skip).Take(3).Select(item => (item.Group, item.MediaFileId, item.MediaItemId)),
                page.Items.Select(item => (item.Group, item.MediaFileId, item.MediaItemId)));
            cursor = page.NextCursor;
        }
        Assert.Null(cursor);
        var first = await bus.SearchAsync(new() { SearchText = "mixed", Take = 3 }, token);
        await Assert.ThrowsAsync<ArgumentException>(() => bus.SearchAsync(new() { SearchText = "different", Cursor = first.NextCursor }, token));
        await Assert.ThrowsAsync<ArgumentException>(() => bus.SearchAsync(new() { SearchText = "mixed", Group = MediaAttentionGroup.Files, Cursor = first.NextCursor }, token));
        await Assert.ThrowsAsync<ArgumentException>(() => bus.SearchAsync(new() { Cursor = "invalid" }, token));
    }

    [Fact]
    public async Task Equal_titles_and_probe_times_use_identity_as_the_paging_tiebreaker()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("attention-stable-order");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var ids = Enumerable.Range(1, 3).Select(value => Guid.Parse($"00000000-0000-0000-0000-{value:D12}")).ToArray();
        for (var index = 0; index < ids.Length; index++)
        {
            var path = Path.Combine(directory.Path, index.ToString(), "same.mkv");
            db.MediaFiles.Add(new() { Id = ids[index], Path = path, 
                FileName = "same.mkv", DateDiscovered = DateTimeOffset.UnixEpoch.AddDays(index),
                LastProbeAt = DateTimeOffset.UnixEpoch, ProbeStatus = Koukei.Data.Enums.MediaFileProbeStatus.Failed });
        }
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaAttentionBus>();
        var found = new List<Guid>();
        string? cursor = null;
        for (var page = 0; page < 3; page++)
        {
            var result = await bus.SearchAsync(new() { Group = MediaAttentionGroup.Files, Cursor = cursor, Take = 1 }, token);
            Assert.Equal(3, result.TotalCount);
            found.Add(Assert.Single(result.Items).MediaFileId!.Value);
            cursor = result.NextCursor;
        }
        Assert.Equal(ids, found);
        var search = "ＳＡＭＥ";
        var scoped = await bus.SearchAsync(new() { Group = MediaAttentionGroup.Files, SearchText = search }, token);
        var combined = await bus.SearchAsync(new() { Group = MediaAttentionGroup.All, SearchText = search }, token);
        var summary = await bus.GetSummaryAsync(new() { SearchText = search }, token);
        Assert.Equal(ids, scoped.Items.Select(item => item.MediaFileId!.Value));
        Assert.Equal(ids, combined.Items.Select(item => item.MediaFileId!.Value));
        Assert.Equal(scoped.TotalCount, summary.TotalCount);
        Assert.Equal(3, summary.GroupCounts[MediaAttentionGroup.Files]);
        var beforeDelete = await bus.SearchAsync(new() { Group = MediaAttentionGroup.Files, Take = 1 }, token);
        await db.MediaFiles.IgnoreAutoIncludes().Where(file => file.Id == ids[0]).ExecuteDeleteAsync(token);
        var afterDelete = await bus.SearchAsync(new() { Group = MediaAttentionGroup.Files, Cursor = beforeDelete.NextCursor, Take = 60 }, token);
        Assert.Equal(ids.Skip(1), afterDelete.Items.Select(item => item.MediaFileId!.Value));
        Assert.Equal(3, afterDelete.TotalCount);
        Assert.Null(afterDelete.NextCursor);
    }

    [Fact]
    public async Task Version_files_and_their_attachments_are_not_unidentified_and_failures_keep_the_owner()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("attention-version-files");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var attention = scope.ServiceProvider.GetRequiredService<IMediaAttentionBus>();
        var movie = await files.ImportFileFixtureAsync(MediaImportRequestFactory.Create("Movie", Path.Combine(directory.Path, "movie.mkv"),
            MediaLibraryItemKind.Video, MediaLibraryCategory.Movie), cancellationToken: token);
        var subtitle = await files.RegisterFileFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>(), movie.Id, Path.Combine(directory.Path, "movie.srt"),
            MediaFileRole.Subtitle, cancellationToken: token);
        Assert.Empty((await attention.SearchAsync(new() { Group = MediaAttentionGroup.Files }, token)).Items);
        await files.SetFileProbeStatusAsync(subtitle.Id, MediaFileProbeStatus.Failed, "failed", token);
        var failure = Assert.Single((await attention.SearchAsync(new() { Group = MediaAttentionGroup.Files }, token)).Items);
        Assert.Equal(subtitle.Id, failure.MediaFileId);
        Assert.Equal(movie.Id, failure.MediaItemId);
        Assert.Equal(MediaAttentionKind.ProbeFailed, failure.Kind);
        var summary = await attention.GetSummaryAsync(new() { Group = MediaAttentionGroup.Files }, token);
        Assert.Equal(1, summary.TotalCount);
        Assert.Equal(1, summary.GroupCounts[MediaAttentionGroup.Files]);
        Assert.Equal(1, summary.GroupCounts[MediaAttentionGroup.All]);
        Assert.Equal(0, summary.GroupCounts[MediaAttentionGroup.Organization]);
    }

    [Fact]
    public async Task Pending_files_are_hidden_and_failed_files_can_be_retried_or_excluded()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("media-attention");
        await using var services = new ServiceCollection()
            .AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db"))
            .BuildServiceProvider();
        await using (var initializationScope = services.CreateAsyncScope())
        {
            await initializationScope.ServiceProvider
                .GetRequiredService<IKoukeiDataGateway>()
                .EnsureReadyAsync(cancellationToken);
        }

        await using var scope = services.CreateAsyncScope();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var attention = scope.ServiceProvider.GetRequiredService<IMediaAttentionBus>();
        var file = await files.RegisterDiscoveredFileAsync(new MediaFileDiscovery
        {
            Path = Path.Combine(directory.Path, "broken.mkv")
        }, cancellationToken);

        Assert.Equal(0, (await attention.GetSummaryAsync(cancellationToken: cancellationToken)).TotalCount);

        await files.SetFileProbeStatusAsync(
            file.Id,
            MediaFileProbeStatus.Failed,
            "Probe failed",
            cancellationToken);
        var failed = await attention.SearchAsync(new MediaAttentionQuery
        {
            Group = MediaAttentionGroup.Files,
            Take = 10
        }, cancellationToken);
        var failedItem = Assert.Single(failed.Items);
        Assert.Equal(MediaAttentionKind.ProbeFailed, failedItem.Kind);
        Assert.Equal(file.Id, failedItem.MediaFileId);

        var changes = scope.ServiceProvider.GetRequiredService<MediaContentChangeNotifier>();
        var before = changes.Revision;
        await Assert.ThrowsAsync<InvalidOperationException>(() => attention.RetryProbeAsync(
            [file.Id, Guid.NewGuid()], cancellationToken));
        Assert.Equal(before, changes.Revision);
        await attention.RetryProbeAsync([file.Id], cancellationToken);
        Assert.Equal(before + 1, changes.Revision);
        Assert.Equal(0, (await attention.GetSummaryAsync(cancellationToken: cancellationToken)).TotalCount);

        await files.SetFileProbeStatusAsync(
            file.Id,
            MediaFileProbeStatus.Failed,
            "Still broken",
            cancellationToken);
        before = changes.Revision;
        await Assert.ThrowsAsync<InvalidOperationException>(() => attention.ExcludeFilesAsync(
            [file.Id, Guid.NewGuid()], cancellationToken));
        Assert.Equal(before, changes.Revision);
        await attention.ExcludeFilesAsync([file.Id], cancellationToken);
        Assert.Equal(before + 1, changes.Revision);
        Assert.Equal(0, (await attention.GetSummaryAsync(cancellationToken: cancellationToken)).TotalCount);
    }

    [Fact]
    public async Task Generic_video_requires_attention_but_standalone_movie_does_not()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("media-attention-category");
        await using var services = new ServiceCollection()
            .AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db"))
            .BuildServiceProvider();
        await using (var initializationScope = services.CreateAsyncScope())
        {
            await initializationScope.ServiceProvider
                .GetRequiredService<IKoukeiDataGateway>()
                .EnsureReadyAsync(cancellationToken);
        }

        await using var scope = services.CreateAsyncScope();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var generic = await files.ImportFileFixtureAsync(MediaImportRequestFactory.Create(
            "Unknown video",
            Path.Combine(directory.Path, "unknown.mkv"),
            MediaLibraryItemKind.Video,
            MediaLibraryCategory.OtherVideo), cancellationToken: cancellationToken);
        await files.ImportFileFixtureAsync(MediaImportRequestFactory.Create(
            "Standalone movie",
            Path.Combine(directory.Path, "movie.mkv"),
            MediaLibraryItemKind.Video,
            MediaLibraryCategory.Movie), cancellationToken: cancellationToken);

        var attention = scope.ServiceProvider.GetRequiredService<IMediaAttentionBus>();
        var page = await attention.SearchAsync(new MediaAttentionQuery
        {
            Group = MediaAttentionGroup.Organization,
            Take = 10
        }, cancellationToken);

        var item = Assert.Single(page.Items);
        Assert.Equal(generic.Id, item.MediaItemId);
        Assert.Equal(MediaAttentionKind.UnconfirmedCategory, item.Kind);
    }
}
