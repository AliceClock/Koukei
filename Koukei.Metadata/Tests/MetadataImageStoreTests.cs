using System.Net;
using System.Security.Cryptography;
using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Tests;

public sealed class MetadataImageStoreTests
{
    [Theory]
    [InlineData("png", "image/png", ".png")]
    [InlineData("jpeg", "image/jpeg", ".jpg")]
    [InlineData("webp", "image/webp", ".webp")]
    [InlineData("avif", "image/avif", ".avif")]
    public async Task StoreAsync_LocalImage_CopiesContentToSha256NamedFile(
        string imageKind,
        string expectedContentType,
        string expectedExtension)
    {
        using var directory = new TemporaryDirectory("image-store-local");
        var sourceBytes = CreateImageBytes(imageKind);
        var sourcePath = Path.Combine(directory.Path, $"source.{imageKind}");
        var cacheDirectory = Path.Combine(directory.Path, "cache");
        await File.WriteAllBytesAsync(sourcePath, sourceBytes);
        var store = CreateStore(cacheDirectory);

        var result = await store.StoreAsync(LocalCandidate(sourcePath, width: 640, height: 360));

        var expectedHash = Convert.ToHexString(SHA256.HashData(sourceBytes)).ToLowerInvariant();
        Assert.Equal(expectedHash, result.ContentHash);
        Assert.Equal(expectedContentType, result.ContentType);
        Assert.Equal(Path.Combine(cacheDirectory, $"{expectedHash}{expectedExtension}"), result.Path);
        Assert.Equal(sourceBytes.LongLength, result.FileSize);
        Assert.Equal(640, result.Width);
        Assert.Equal(360, result.Height);
        Assert.Equal(sourceBytes, await File.ReadAllBytesAsync(result.Path));
        Assert.DoesNotContain(Directory.EnumerateFiles(cacheDirectory), IsTemporaryFile);
    }

    [Fact]
    public async Task StoreAsync_SameContent_ReusesSingleCachedFile()
    {
        using var directory = new TemporaryDirectory("image-store-deduplicate");
        var sourceBytes = CreateImageBytes("png");
        var firstSource = Path.Combine(directory.Path, "first.png");
        var secondSource = Path.Combine(directory.Path, "second-copy.png");
        var cacheDirectory = Path.Combine(directory.Path, "cache");
        await File.WriteAllBytesAsync(firstSource, sourceBytes);
        await File.WriteAllBytesAsync(secondSource, sourceBytes);
        var store = CreateStore(cacheDirectory);

        var first = await store.StoreAsync(LocalCandidate(firstSource));
        var second = await store.StoreAsync(LocalCandidate(secondSource));

        Assert.Equal(first, second);
        Assert.Equal(first.Path, Assert.Single(Directory.EnumerateFiles(cacheDirectory)));
    }

    [Fact]
    public async Task StoreAsync_CorruptExistingAsset_IsRepairedWithoutChangingSource()
    {
        using var directory = new TemporaryDirectory("image-store-repair");
        var source = Path.Combine(directory.Path, "source.png");
        var bytes = CreateImageBytes("png");
        await File.WriteAllBytesAsync(source, bytes);
        var assets = Path.Combine(directory.Path, "assets");
        var store = CreateStore(assets);
        var original = await store.StoreAsync(LocalCandidate(source));
        await File.WriteAllBytesAsync(original.Path, "corrupt"u8.ToArray());

        var repaired = await store.StoreAsync(LocalCandidate(source));

        Assert.Equal(original, repaired);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(repaired.Path));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(source));
        Assert.Single(Directory.EnumerateFiles(assets));
    }

    [Fact]
    public async Task StoreAsync_ConcurrentInstances_PublishOneCompleteAsset()
    {
        using var directory = new TemporaryDirectory("image-store-concurrent");
        var source = Path.Combine(directory.Path, "source.png");
        var bytes = CreateImageBytes("png");
        await File.WriteAllBytesAsync(source, bytes);
        var assets = Path.Combine(directory.Path, "assets");
        var results = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ =>
            CreateStore(assets).StoreAsync(LocalCandidate(source)).AsTask()));

        Assert.All(results, result => Assert.Equal(results[0], result));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(results[0].Path));
        Assert.Equal(results[0].Path, Assert.Single(Directory.EnumerateFiles(assets)));
    }

    [Fact]
    public async Task StoreAsync_ValidAssetOpenForReading_IsReusedWithoutReplacement()
    {
        using var directory = new TemporaryDirectory("image-store-reader");
        var source = Path.Combine(directory.Path, "source.png");
        await File.WriteAllBytesAsync(source, CreateImageBytes("png"));
        var assets = Path.Combine(directory.Path, "assets");
        var store = CreateStore(assets);
        var original = await store.StoreAsync(LocalCandidate(source));
        using var reader = new FileStream(original.Path, FileMode.Open, FileAccess.Read, FileShare.Read);

        var reused = await store.StoreAsync(LocalCandidate(source));

        Assert.Equal(original, reused);
        Assert.Single(Directory.EnumerateFiles(assets));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("limit")]
    [InlineData("signature")]
    public async Task StoreAsync_InvalidLocalImageLeavesNoCacheArtifacts(string invalid)
    {
        using var directory = new TemporaryDirectory("image-store-invalid-" + invalid);
        var sourcePath = Path.Combine(directory.Path, "image.png");
        var cacheDirectory = Path.Combine(directory.Path, "cache");
        var bytes = invalid switch
        {
            "empty" => Array.Empty<byte>(),
            "limit" => CreateImageBytes("png"),
            _ => "this is not a png"u8.ToArray()
        };
        await File.WriteAllBytesAsync(sourcePath, bytes);
        var store = CreateStore(cacheDirectory, maximumBytes: invalid == "limit" ? 4 : 1024);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await store.StoreAsync(LocalCandidate(sourcePath)));
        AssertCacheIsEmpty(cacheDirectory);
    }

    [Theory]
    [InlineData("http://example.test/poster.png")]
    [InlineData("https://127.0.0.1/poster.png")]
    public async Task StoreAsync_UnsafeUriIsRejectedBeforeSendingRequest(string uri)
    {
        using var directory = new TemporaryDirectory("image-store-uri");
        var cacheDirectory = Path.Combine(directory.Path, "cache");
        var handler = new RecordingHandler();
        using var httpClient = new HttpClient(handler);
        var store = new MetadataImageStore(httpClient, cacheDirectory);
        var candidate = new MetadataImageCandidate(MetadataImageType.Primary, new Uri(uri), "test-provider");
        await Assert.ThrowsAsync<InvalidDataException>(async () => await store.StoreAsync(candidate));
        Assert.Equal(0, handler.CallCount);
        AssertCacheIsEmpty(cacheDirectory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoreAsync_PreCancelledRequestPreservesCache(bool existingAsset)
    {
        using var directory = new TemporaryDirectory("image-store-cancelled");
        var source = Path.Combine(directory.Path, "source.png");
        var bytes = CreateImageBytes("png");
        await File.WriteAllBytesAsync(source, bytes);
        var cacheDirectory = Path.Combine(directory.Path, "cache");
        var store = CreateStore(cacheDirectory);
        var existingPath = existingAsset ? (await store.StoreAsync(LocalCandidate(source))).Path : null;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await store.StoreAsync(LocalCandidate(source), cancellation.Token));
        if (existingPath is null) AssertCacheIsEmpty(cacheDirectory);
        else
        {
            Assert.Equal(bytes, await File.ReadAllBytesAsync(existingPath));
            Assert.Equal(existingPath, Assert.Single(Directory.EnumerateFiles(cacheDirectory)));
        }
    }

    private static MetadataImageStore CreateStore(string cacheDirectory, long maximumBytes = 1024) =>
        new(new HttpClient(new RecordingHandler()), cacheDirectory, maximumBytes);

    private static MetadataImageCandidate LocalCandidate(string path, int? width = null, int? height = null) =>
        new(
            MetadataImageType.Primary,
            new Uri(Path.GetFullPath(path)),
            "local",
            Width: width,
            Height: height,
            IsLocal: true);

    private static byte[] CreateImageBytes(string imageKind) => imageKind switch
    {
        "png" => [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4],
        "jpeg" => [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4],
        "webp" => [0x52, 0x49, 0x46, 0x46, 1, 2, 3, 4, 0x57, 0x45, 0x42, 0x50],
        "avif" => [1, 2, 3, 4, 0x66, 0x74, 0x79, 0x70, 0x61, 0x76, 0x69, 0x66],
        _ => throw new ArgumentOutOfRangeException(nameof(imageKind))
    };

    private static bool IsTemporaryFile(string path) =>
        Path.GetFileName(path).EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    private static void AssertCacheIsEmpty(string cacheDirectory)
    {
        Assert.True(Directory.Exists(cacheDirectory));
        Assert.Empty(Directory.EnumerateFileSystemEntries(cacheDirectory));
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(CreateImageBytes("png"))
            });
        }
    }
}
