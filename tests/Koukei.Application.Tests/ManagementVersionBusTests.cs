using Koukei.Application;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

/// <summary>The 文件 section's version commands: merge another item in as versions, and split a version off.</summary>
public sealed class ManagementVersionBusTests
{
    [Fact]
    public async Task Versions_merge_into_one_item_and_split_back_without_touching_files()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("management-versions");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var firstFile = new MediaFile { Path = Path.Combine(temp.Path, "movie.mkv") };
        var secondFile = new MediaFile { Path = Path.Combine(temp.Path, "movie 4k.mkv") };
        var first = new Movie { Name = "Movie", ProductionYear = 2001, Versions = [MediaVersion.ForFile(firstFile.Id)] };
        var second = new Movie { Name = "Movie (4K)", Versions = [MediaVersion.ForFile(secondFile.Id)] };
        db.AddRange(firstFile, secondFile, first, second);
        await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();

        await bus.MergeVersionsAsync(first.Id, first.Revision, second.Id, second.Revision, token);
        db.ChangeTracker.Clear();
        var merged = await db.MediaItems.AsNoTracking().SingleAsync(item => item.Id == first.Id, token);
        Assert.Equal(2, merged.Versions.Count);
        // The target keeps its default; the merged version is named after the item it came from.
        Assert.Equal(firstFile.Id, merged.Versions.Single(version => version.IsDefault).Parts.Single().FileId);
        Assert.Equal("Movie (4K)", merged.Versions.Single(version => !version.IsDefault).Name);
        Assert.Empty((await db.MediaItems.AsNoTracking().SingleAsync(item => item.Id == second.Id, token)).Versions);

        var moved = merged.Versions.Single(version => !version.IsDefault);
        var splitId = await bus.SplitVersionAsync(first.Id, moved.Id, merged.Revision, token);
        db.ChangeTracker.Clear();
        var split = Assert.IsType<Movie>(await db.MediaItems.AsNoTracking().SingleAsync(item => item.Id == splitId, token));
        // A named version names the new item, so the two can be told apart.
        Assert.Equal("Movie (4K)", split.Name);
        Assert.Equal(2001, split.ProductionYear);
        Assert.Equal("Movie (4K)", split.Disambiguation);
        Assert.Equal(secondFile.Id, Assert.Single(split.Versions).Parts.Single().FileId);
        Assert.True(split.Versions.Single().IsDefault);
        var remaining = await db.MediaItems.AsNoTracking().SingleAsync(item => item.Id == first.Id, token);
        Assert.Equal(firstFile.Id, Assert.Single(remaining.Versions).Parts.Single().FileId);
        Assert.Equal(2, await db.MediaFiles.CountAsync(token));

        // The only version cannot be split off, and a stale revision is rejected.
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.SplitVersionAsync(splitId, split.Versions.Single().Id, split.Revision, token));
        await Assert.ThrowsAnyAsync<Exception>(() => bus.MergeVersionsAsync(first.Id, first.Revision - 1, splitId, split.Revision, token));
    }
}
