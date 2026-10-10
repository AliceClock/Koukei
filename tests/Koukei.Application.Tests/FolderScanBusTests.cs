using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class FolderScanBusTests
{
    [Fact]
    public async Task New_only_scan_is_read_only_respects_ignores_and_imports_independent_names()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("folder-scan");
        var root = Path.Combine(temp.Path, "media"); Directory.CreateDirectory(root);
        var known = Path.Combine(root, "known.avi"); var excluded = Path.Combine(root, "excluded.avi");
        var pending = Path.Combine(root, "pending.avi");
        await File.WriteAllTextAsync(known, "known", token); await File.WriteAllTextAsync(excluded, "excluded", token);
        await File.WriteAllTextAsync(pending, "pending", token);
        await File.WriteAllTextAsync(Path.Combine(root, ".ignore"), "ignored.avi\n", token);
        await File.WriteAllTextAsync(Path.Combine(root, "ignored.avi"), "ignored", token);
        await File.WriteAllTextAsync(Path.Combine(root, "sidecar.srt"), "subtitle", token);
        var paths = new List<string>();
        for (var i = 0; i < 63; i++)
        {
            var dir = Path.Combine(root, i.ToString()); Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "same.avi"); await File.WriteAllTextAsync(path, "new", token); paths.Add(path);
        }
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        db.AddRange(new MediaFile { Path = known }, new MediaFile { Path = excluded, Availability = Koukei.Data.Enums.MediaFileAvailability.Excluded }, new MediaFile { Path = pending });
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var scanner = scope.ServiceProvider.GetRequiredService<IFolderScanBus>();
        var notifications = scope.ServiceProvider.GetRequiredService<MediaContentChangeNotifier>(); var revision = notifications.Revision;
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".avi" };
        var found = new List<string>();
        await foreach (var path in scanner.ScanAsync(root, true, extensions, true, cancellationToken: token)) found.Add(path);
        Assert.Equal(paths.Order(), found.Order());
        Assert.Equal(3, await db.MediaFiles.CountAsync(token)); Assert.Empty(await db.MediaItems.ToListAsync(token));
        Assert.Equal(revision, notifications.Revision); Assert.Empty(db.ChangeTracker.Entries());
        var direct = new List<string>();
        await foreach (var path in scanner.ScanAsync(root, false, extensions, true, cancellationToken: token)) direct.Add(path);
        Assert.Empty(direct);
        // Discovery never merges same-named physical files. Existing import confirms each identity.
        var importer = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
        var ids = new HashSet<Guid>();
        foreach (var path in found.Take(2))
        {
            var result = await importer.CommitPreparedAsync(new MediaImportCommitRequest {
                Title = "Same title", DetectedKind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.Movie,
                File = new MediaFileProbeResult { Path = path, Extension = ".avi", FileSize = 3 }
            }, token);
            Assert.Equal(MediaImportCommitStatus.Imported, result.Status); ids.Add(result.MediaItemId!.Value);
        }
        Assert.Equal(2, ids.Count);
        var after = new List<string>();
        await foreach (var path in scanner.ScanAsync(root, true, extensions, true, cancellationToken: token)) after.Add(path);
        Assert.Equal(61, after.Count);
        Assert.Equal(Koukei.Data.Enums.MediaFileAvailability.Excluded, (await db.MediaFiles.AsNoTracking().SingleAsync(f => f.NormalizedPath == Koukei.Data.PathNormalizer.Normalize(excluded), token)).Availability);
    }

    [Fact]
    public async Task Missing_directory_reports_issue_and_cancellation_does_not_write()
    {
        using var temp = new TempDirectory("folder-scan-errors");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync();
        var scan = scope.ServiceProvider.GetRequiredService<IFolderScanBus>();
        var issues = new List<FolderScanIssue>(); var count = 0;
        await foreach (var _ in scan.ScanAsync(Path.Combine(temp.Path, "missing"), true, new HashSet<string> { ".avi" }, true, issues.Add)) count++;
        Assert.Equal(0, count); Assert.NotEmpty(issues);
        using var stop = new CancellationTokenSource(); stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => {
            await foreach (var _ in scan.ScanAsync(temp.Path, true, new HashSet<string> { ".avi" }, true, cancellationToken: stop.Token)) { }
        });
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        Assert.Empty(await db.MediaFiles.ToListAsync()); Assert.Empty(await db.MediaItems.ToListAsync());
    }
}

