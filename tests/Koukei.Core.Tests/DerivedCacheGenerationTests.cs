using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Services;

namespace Koukei.Core.Tests;

public sealed class DerivedCacheGenerationTests
{
    [Theory]
    [InlineData("MediaThumbnails/frame.png")]
    [InlineData("SeekPreviews/session/frame.jpg")]
    public async Task Active_generation_survives_other_service_cleanup_and_only_publishes_complete_content(string relative)
    {
        using var temp = new TempDirectory();
        var producer = new DerivedCacheMaintenanceService(temp.Path);
        var cleaner = new DerivedCacheMaintenanceService(temp.Path);
        var target = Path.GetFullPath(temp.GetPath(relative));
        var started = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generation = producer.GenerateAsync(target, async (output, token) =>
        {
            await File.WriteAllBytesAsync(output, new byte[] { 1 }, token);
            started.SetResult(output);
            await resume.Task;
            await File.WriteAllBytesAsync(output, new byte[] { 1, 2, 3, 4 }, token);
            return output;
        });
        try
        {
            var staged = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotEqual(target, staged);
            Assert.False(File.Exists(target));
            Assert.Equal(0, (await cleaner.ClearAsync()).Deleted);
            Assert.Equal(0, (await cleaner.TrimAsync(0)).Deleted);
            Assert.True(File.Exists(staged));
        }
        finally { resume.TrySetResult(); await generation; }
        Assert.Equal(target, await generation);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(target));
        Assert.Empty(Directory.EnumerateDirectories(Path.GetDirectoryName(target)!, ".pending-*"));
        Assert.Equal(target, await producer.GenerateAsync(target, (_, _) => throw new InvalidOperationException("Cache hit must not generate again")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failure_or_cancellation_does_not_publish_partial_output(bool cancel)
    {
        using var temp = new TempDirectory();
        var service = new DerivedCacheMaintenanceService(temp.Path);
        var target = temp.GetPath("MediaThumbnails/frame.png");
        using var cancellation = new CancellationTokenSource();
        async Task<string?> Generate(string output, CancellationToken token)
        {
            await File.WriteAllBytesAsync(output, new byte[] { 1 }, token);
            if (cancel) { cancellation.Cancel(); return output; }
            throw new InvalidOperationException("Generation failed");
        }
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GenerateAsync(target, Generate, cancellation.Token));
        else await Assert.ThrowsAsync<InvalidOperationException>(() => service.GenerateAsync(target, Generate, cancellation.Token));
        Assert.False(File.Exists(target));
        Assert.Empty(Directory.EnumerateDirectories(Path.GetDirectoryName(target)!, ".pending-*"));
    }

    [Fact]
    public async Task Generator_cannot_publish_an_external_file_and_empty_output_is_not_cached()
    {
        using var temp = new TempDirectory();
        var service = new DerivedCacheMaintenanceService(temp.Path);
        var target = temp.GetPath("MediaThumbnails/frame.png");
        var external = temp.GetPath("original.png"); await File.WriteAllBytesAsync(external, [7]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GenerateAsync(target, (_, _) => Task.FromResult<string?>(external)));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.GenerateAsync(target, async (output, token) =>
        {
            await File.WriteAllBytesAsync(output, [], token); return output;
        }));
        Assert.Equal(new byte[] { 7 }, await File.ReadAllBytesAsync(external));
        Assert.False(File.Exists(target));
        Assert.Empty(Directory.EnumerateDirectories(Path.GetDirectoryName(target)!, ".pending-*"));
    }
}
