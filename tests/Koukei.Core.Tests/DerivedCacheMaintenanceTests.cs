using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Services;

namespace Koukei.Core.Tests;

public sealed class DerivedCacheMaintenanceTests
{
    [Fact]
    public async Task Publication_is_atomic_clears_negative_markers_and_preserves_occupied_entries()
    {
        using var directory = new TempDirectory();
        var service = new DerivedCacheMaintenanceService(directory.Path);
        var target = directory.GetPath("MediaThumbnails/cover.png");
        var marker = Path.ChangeExtension(target, ".none");
        await service.PublishAsync(marker, ReadOnlyMemory<byte>.Empty);
        await service.PublishAsync(target, new byte[] { 1, 2, 3 });
        Assert.False(File.Exists(marker));
        using (var occupied = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = await Record.ExceptionAsync(() => service.PublishAsync(target, new byte[] { 4, 5 }));
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(target));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(target)!, "*.tmp"));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.PublishAsync(target, new byte[] { 9 }, cancelled.Token));
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(target));
    }

    [Fact]
    public async Task Publication_rejects_assets_and_coordinates_with_clear_and_trim()
    {
        using var directory = new TempDirectory();
        var service = new DerivedCacheMaintenanceService(directory.Path);
        await Assert.ThrowsAsync<ArgumentException>(() => service.PublishAsync(directory.GetPath("Assets/cover.png"), new byte[] { 1 }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.PublishAsync(directory.GetPath("MediaThumbnails/../escape.png"), new byte[] { 1 }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.PublishAsync(directory.GetPath("MediaThumbnails/empty.png"), ReadOnlyMemory<byte>.Empty));
        var target = directory.GetPath("MediaThumbnails/cover.png");
        var content = Enumerable.Repeat((byte)42, 256 * 1024).ToArray();
        var work = Enumerable.Range(0, 12).Select(async index =>
        {
            if (index % 3 == 0) await service.ClearAsync();
            else if (index % 3 == 1) await service.TrimAsync(0);
            else await service.PublishAsync(target, content);
        });
        await Task.WhenAll(work);
        await service.PublishAsync(target, content);
        Assert.Equal(content, await File.ReadAllBytesAsync(target));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(target)!, "*.tmp"));
        Assert.False(Directory.Exists(directory.GetPath("Assets")));
    }

    [Fact]
    public async Task Trim_evicts_least_recently_used_across_namespaces_and_never_assets()
    {
        using var directory = new TempDirectory();
        var oldest = await Write("MediaThumbnails/old.png", 8, -3);
        var recent = await Write("SeekPreviews/current.jpg", 8, -1);
        var touched = await Write("MediaThumbnails/touched.png", 8, -2);
        var asset = await Write("Assets/formal.png", 100, -4);
        var service = new DerivedCacheMaintenanceService(directory.Path);
        await service.RecordAccessAsync(touched);

        var result = await service.TrimAsync(16);

        Assert.Equal(16, result.RemainingBytes);
        Assert.Equal(1, result.Deleted);
        Assert.Equal(0, result.InUse);
        Assert.False(File.Exists(oldest));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(touched));
        Assert.True(File.Exists(asset));

        async Task<string> Write(string relative, int size, int days)
        {
            var path = directory.GetPath(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, new byte[size]);
            File.SetLastAccessTimeUtc(path, DateTime.UtcNow.AddDays(days));
            return path;
        }
    }

    [Fact]
    public async Task Trim_expires_negative_entries_under_budget_and_ignores_outside_access()
    {
        using var directory = new TempDirectory();
        var folder = directory.GetPath("MediaThumbnails");
        Directory.CreateDirectory(folder);
        var expired = Path.Combine(folder, "expired.none");
        var fresh = Path.Combine(folder, "fresh.none");
        await File.WriteAllTextAsync(expired, "");
        await File.WriteAllTextAsync(fresh, "");
        File.SetLastWriteTimeUtc(expired, DateTime.UtcNow.AddDays(-2));
        var outside = directory.GetPath("formal.png");
        await File.WriteAllTextAsync(outside, "image");
        File.SetLastAccessTimeUtc(outside, DateTime.UtcNow.AddDays(-3));
        var timestamp = File.GetLastAccessTimeUtc(outside);
        var service = new DerivedCacheMaintenanceService(directory.Path);
        await service.RecordAccessAsync(Path.Combine(folder, "..", "formal.png"));

        var result = await service.TrimAsync();

        Assert.Equal(1, result.Deleted);
        Assert.False(File.Exists(expired));
        Assert.True(File.Exists(fresh));
        Assert.Equal(timestamp, File.GetLastAccessTimeUtc(outside));
    }

    [Fact]
    public async Task Trim_and_clear_report_locked_files_and_honor_cancellation()
    {
        using var directory = new TempDirectory();
        var folder = directory.GetPath("MediaThumbnails");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "active.png");
        await File.WriteAllBytesAsync(path, new byte[8]);
        var service = new DerivedCacheMaintenanceService(directory.Path);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.TrimAsync(0, cancelled.Token));
        Assert.True(File.Exists(path));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ClearAsync(cancelled.Token));
        Assert.True(File.Exists(path));
        if (OperatingSystem.IsWindows())
        {
            using var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var result = await service.TrimAsync(0);
            Assert.Equal(8, result.RemainingBytes);
            Assert.Equal(1, result.InUse);
            Assert.Equal(0, result.Deleted);
        }
        if (OperatingSystem.IsWindows())
        {
            using var active = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            var result = await service.ClearAsync();
            Assert.Equal(1, result.InUse);
            Assert.Equal(0, result.Deleted);
        }
        Assert.Equal(1, (await service.ClearAsync()).Deleted);
    }

    [Fact]
    public async Task Clear_only_removes_rebuildable_namespaces_and_preserves_assets_downloads_and_database()
    {
        using var directory = new TempDirectory();
        var cache = directory.GetPath("cache");
        string[] preserved = ["Assets/cover.jpg", "Metadata/downloaded.jpg", "Diagnostics/report.json", "koukei.db", "unrelated.txt"];
        string[] derived = ["MediaThumbnails/cover.png", "MediaThumbnails/missing.none", "SeekPreviews/session/10.jpg"];
        foreach (var relative in preserved.Concat(derived))
        {
            var path = Path.Combine(cache, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, "content");
        }
        var result = await new DerivedCacheMaintenanceService(cache).ClearAsync();
        Assert.True(result.Existed);
        Assert.Equal(3, result.Deleted);
        Assert.Equal(0, result.InUse);
        Assert.All(preserved, relative => Assert.Equal("content", File.ReadAllText(Path.Combine(cache, relative))));
        Assert.All(derived, relative => Assert.False(File.Exists(Path.Combine(cache, relative))));
        Assert.True(Directory.Exists(cache));
    }

}
