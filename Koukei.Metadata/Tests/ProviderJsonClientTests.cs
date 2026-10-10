using System.Net;
using System.Text;
using Koukei.Metadata.Infrastructure;

namespace Koukei.Metadata.Tests;

public sealed class ProviderJsonClientTests
{
    [Fact]
    public async Task FreshCachedResponse_AvoidsSecondNetworkRequest()
    {
        var handler = new QueueHandler(Json(HttpStatusCode.OK, "{\"value\":1}"));
        var client = new ProviderJsonClient(new HttpClient(handler), new MemoryMetadataHttpCache());

        var first = await client.GetAsync("test", new Uri("https://example.test/data"), "data", TimeSpan.FromMinutes(1));
        first.Document.Dispose();
        var second = await client.GetAsync("test", new Uri("https://example.test/data"), "data", TimeSpan.FromMinutes(1));
        using (second.Document)
        {
            Assert.True(second.IsFromCache);
            Assert.False(second.IsStale);
            Assert.Equal(1, second.Document.RootElement.GetProperty("value").GetInt32());
        }

        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task ExpiredCachedResponse_UsesConditionalRequestAndAcceptsNotModified()
    {
        var initial = Json(HttpStatusCode.OK, "{\"value\":1}");
        initial.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"v1\"");
        initial.Content.Headers.LastModified = DateTimeOffset.UtcNow.AddHours(-1);
        var handler = new QueueHandler(initial, new HttpResponseMessage(HttpStatusCode.NotModified));
        var client = new ProviderJsonClient(new HttpClient(handler), new MemoryMetadataHttpCache());

        var first = await client.GetAsync("test", new Uri("https://example.test/data"), "data", TimeSpan.Zero);
        first.Document.Dispose();
        var second = await client.GetAsync("test", new Uri("https://example.test/data"), "data", TimeSpan.FromMinutes(1));
        using (second.Document)
        {
            Assert.True(second.IsFromCache);
            Assert.False(second.IsStale);
            Assert.Equal(1, second.Document.RootElement.GetProperty("value").GetInt32());
        }

        Assert.Equal(2, handler.CallCount);
        Assert.Equal("\"v1\"", handler.Requests[1].IfNoneMatch);
        Assert.NotNull(handler.Requests[1].IfModifiedSince);
    }

    [Fact]
    public async Task CachedResponse_IsUsedAsStaleFallbackOnServerFailure()
    {
        var handler = new QueueHandler(
            Json(HttpStatusCode.OK, "{\"value\":1}"),
            Json(HttpStatusCode.InternalServerError, "{}"));
        var client = new ProviderJsonClient(new HttpClient(handler), new MemoryMetadataHttpCache());

        var first = await client.GetAsync("test", new Uri("https://example.test/data"), "data", TimeSpan.Zero);
        first.Document.Dispose();
        var second = await client.GetAsync("test", new Uri("https://example.test/data"), "data", TimeSpan.Zero);
        using (second.Document)
        {
            Assert.True(second.IsFromCache);
            Assert.True(second.IsStale);
            Assert.Equal(1, second.Document.RootElement.GetProperty("value").GetInt32());
        }
    }

    [Fact]
    public async Task CancelledRequest_DoesNotReachHandler()
    {
        var handler = new QueueHandler(Json(HttpStatusCode.OK, "{}"));
        var client = new ProviderJsonClient(new HttpClient(handler));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await client.GetAsync("test", new Uri("https://example.test/data"), "data", TimeSpan.FromMinutes(1),
                cancellationToken: cancellation.Token));
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task NonHttpsRequest_IsRejected()
    {
        var client = new ProviderJsonClient(new HttpClient(new QueueHandler(Json(HttpStatusCode.OK, "{}"))));

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await client.GetAsync("test", new Uri("http://example.test/data"), "data", TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task NonTransientFailure_IsReportedWithProviderStatusAndRetryDelay()
    {
        var response = Json(HttpStatusCode.TooManyRequests, "{}");
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
        var client = new ProviderJsonClient(new HttpClient(new QueueHandler(response)));

        var exception = await Assert.ThrowsAsync<Koukei.Metadata.Providers.MetadataProviderException>(async () =>
            await client.GetAsync("test", new Uri("https://example.test/data"), "data", TimeSpan.FromMinutes(1)));

        Assert.Equal("test", exception.ProviderKey);
        Assert.Equal((int)HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(30), exception.RetryAfter);
    }

    [Fact]
    public async Task SuccessfulNonJsonResponse_IsRejectedAndNotCached()
    {
        var handler = new QueueHandler(
            Plain(HttpStatusCode.OK, "<html>not json</html>", "text/html"),
            Json(HttpStatusCode.OK, "{\"value\":2}"));
        var client = new ProviderJsonClient(new HttpClient(handler), new MemoryMetadataHttpCache());

        await Assert.ThrowsAsync<Koukei.Metadata.Providers.MetadataProviderException>(async () =>
            await client.GetAsync("test", new Uri("https://example.test/data"), "data", TimeSpan.FromMinutes(1)));
        var retry = await client.GetAsync("test", new Uri("https://example.test/data"), "data", TimeSpan.FromMinutes(1));
        using (retry.Document)
        {
            Assert.False(retry.IsFromCache);
            Assert.Equal(2, retry.Document.RootElement.GetProperty("value").GetInt32());
        }

        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task OversizedResponse_IsRejected()
    {
        var client = new ProviderJsonClient(
            new HttpClient(new QueueHandler(Json(HttpStatusCode.OK, "{\"value\":12345}"))),
            maximumResponseBytes: 8);

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await client.GetAsync("test", new Uri("https://example.test/data"), "data", TimeSpan.FromMinutes(1)));
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string content) => new(status)
    {
        Content = new StringContent(content, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage Plain(HttpStatusCode status, string content, string mediaType) => new(status)
    {
        Content = new StringContent(content, Encoding.UTF8, mediaType)
    };

    private sealed class QueueHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _responses = new(responses);

        public int CallCount { get; private set; }

        public List<RequestSnapshot> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            Requests.Add(new RequestSnapshot(
                request.Headers.IfNoneMatch.SingleOrDefault()?.ToString(),
                request.Headers.IfModifiedSince));
            return Task.FromResult(_responses.Dequeue());
        }
    }

    private sealed record RequestSnapshot(string? IfNoneMatch, DateTimeOffset? IfModifiedSince);
}
