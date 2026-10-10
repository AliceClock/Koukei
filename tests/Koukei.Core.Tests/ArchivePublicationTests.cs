using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Services;

namespace Koukei.Core.Tests;

public sealed class ArchivePublicationTests
{
    [Fact]
    public async Task Publication_retries_a_temporary_Windows_file_lock_without_losing_contents()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var temp = new TempDirectory();
        var destination = temp.GetPath("published"); var staging = destination + ".incomplete-test";
        Directory.CreateDirectory(staging);
        var file = Path.Combine(staging, "snapshot.bin"); await File.WriteAllTextAsync(file, "Preserved");
        using var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var publication = DatabaseArchiveService.PublishDirectoryAsync(staging, destination, CancellationToken.None);
        Assert.False(publication.IsCompleted);
        held.Dispose(); await publication;
        Assert.False(Directory.Exists(staging));
        Assert.Equal("Preserved", await File.ReadAllTextAsync(Path.Combine(destination, "snapshot.bin")));
    }

    [Fact]
    public async Task Publication_cancelled_during_retry_leaves_staging_and_never_replaces_a_destination()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var temp = new TempDirectory();
        var destination = temp.GetPath("published"); var staging = destination + ".incomplete-test";
        Directory.CreateDirectory(staging);
        var file = Path.Combine(staging, "snapshot.bin"); await File.WriteAllTextAsync(file, "Preserved");
        using var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var cancellation = new CancellationTokenSource();
        var publication = DatabaseArchiveService.PublishDirectoryAsync(staging, destination, cancellation.Token);
        Assert.False(publication.IsCompleted); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publication);
        Assert.False(Directory.Exists(destination)); Assert.Equal("Preserved", await File.ReadAllTextAsync(file));
        held.Dispose(); Directory.CreateDirectory(destination);
        await File.WriteAllTextAsync(Path.Combine(destination, "keep.bin"), "Existing");
        await Assert.ThrowsAnyAsync<IOException>(() => DatabaseArchiveService.PublishDirectoryAsync(staging, destination, CancellationToken.None));
        Assert.Equal("Existing", await File.ReadAllTextAsync(Path.Combine(destination, "keep.bin")));
        Assert.True(Directory.Exists(staging));
    }
}
