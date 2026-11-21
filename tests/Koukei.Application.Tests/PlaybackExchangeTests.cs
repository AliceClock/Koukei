using KoukeiSonar.Exchange;

namespace Koukei.Application.Tests;

public sealed class PlaybackExchangeTests
{
    [Fact]
    public async Task VersionedQueueRoundTripsUnicodeAndRejectsUnsupportedVersionsAndDuplicateEntries()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("playback-exchange");
        var exchange = new PlaybackExchange(temp.Path);
        var entry = new QueueItem(Guid.NewGuid(), Path.Combine(temp.Path, "续播.mp4"), MediaKind.Video, "续播",
            null, null, null, TimeSpan.FromSeconds(12).Ticks, null, [], null, null, false, null, null);
        var request = new PlayRequest(PlaybackExchange.Version, Guid.NewGuid(), Guid.NewGuid(), 0, false, [entry]);

        await exchange.WriteRequestAsync(request, token);
        var uri = PlaybackExchange.ActivationUri(request.Id);
        Assert.True(PlaybackExchange.TryReadActivation(uri, out var id));
        Assert.False(PlaybackExchange.TryReadActivation(new Uri(uri + "?path=override"), out _));
        var received = await exchange.ReadRequestAsync(id, token);
        Assert.Equal(entry.Path, Assert.Single(received.Items).Path);
        Assert.Equal(entry.PositionTicks, received.Items[0].PositionTicks);
        Assert.Empty(Directory.GetFiles(exchange.Requests, "*.tmp"));

        await exchange.WriteRequestAsync(request with { Version = request.Version + 1 }, token);
        await Assert.ThrowsAsync<InvalidDataException>(() => exchange.ReadRequestAsync(id, token));
        await exchange.WriteRequestAsync(request with { Items = [entry, entry] }, token);
        await Assert.ThrowsAsync<InvalidDataException>(() => exchange.ReadRequestAsync(id, token));
    }
}
