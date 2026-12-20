using Koukei.Application.Models;
using Koukei.Application.Playback;
using Koukei.Mpv;
using Koukei.UI.Services;
using KoukeiSonar.Exchange;

namespace Koukei.Application.Tests;

public sealed class NetworkMediaTests
{
    [Theory]
    [InlineData("file:///C:/test.mp4")]
    [InlineData(@"\\nas\music\test.mp3")]
    [InlineData("https://user:secret@media.invalid/movie")]
    [InlineData("https://media.invalid/movie\nX-Other: bad")]
    [InlineData("rtsp://media.invalid/live")]
    [InlineData("https:///")]
    public void RejectInvalidSources(string address) =>
        Assert.Throws<FormatException>(() => new NetworkMedia(address));

    [Theory]
    [InlineData("Host: other")]
    [InlineData("Range: bytes=21-")]
    [InlineData("X-Test: first\nx-test: second")]
    [InlineData("No colon")]
    [InlineData("User-Agent: custom")]
    public void RejectAmbiguousHeaders(string fields) =>
        Assert.Throws<FormatException>(() => new NetworkMedia("https://media.invalid/", fields: fields));

    [Fact]
    public void SignedLinksAreOpaqueAndHeadersRemainFileLocal()
    {
        var address = "https://media.invalid/track.MP3?auth=secret";
        var source = new NetworkMedia(address, "test,cache=no", fields: "X-Test: red,blue");
        var command = source.LoadCommand();
        Assert.True(source.AudioHint);
        Assert.Equal("track", source.Title);
        Assert.DoesNotContain("secret", source.Key);
        Assert.Equal(source.Key, new NetworkMedia(address).Key);
        Assert.NotEqual(source.Key, new NetworkMedia(address + "2").Key);
        Assert.Equal(address, command[1]);
        Assert.Contains("user-agent=%13%test,cache=no", command[4]);
        Assert.Contains("red\\,blue", command[4]);
        Assert.DoesNotContain("user-agent=", new NetworkMedia(address).LoadCommand()[4]);
    }

    [Fact]
    public void HlsSlidingWindowIsLiveEvenWhenMpvReportsDuration()
    {
        var hls = new NetworkMedia("https://media.invalid/live.m3u8?token=hidden");
        var properties = new Dictionary<string, string>
        {
            ["seekable"] = "no", ["media-title"] = "live.m3u8?token=hidden",
            ["paused-for-cache"] = "yes", ["cache-buffering-state"] = "45", ["demuxer-cache-duration"] = "1.25"
        };
        var status = hls.Read(k => properties.GetValueOrDefault(k), 6);
        Assert.True(status.Live && status.Buffering);
        Assert.Equal(1.25, status.Seconds);
        Assert.Equal(45, status.Percent);
        Assert.Equal("live", status.Title);
        properties["seekable"] = "yes";
        Assert.False(hls.Read(k => properties.GetValueOrDefault(k), 120).Live);
    }

    [Theory]
    [InlineData(401, "", "Access")]
    [InlineData(403, "?sig=hidden", "Expired")]
    [InlineData(403, "?token=private", "Access")]
    [InlineData(410, "", "Expired")]
    [InlineData(404, "", "Missing")]
    [InlineData(504, "", "Timeout")]
    [InlineData(415, "", "Format")]
    [InlineData(503, "", "Retry")]
    public void HttpDiagnosticsOnlyExposeReason(int status, string query, string reason) =>
        Assert.Equal(reason, NetworkMedia.Classify(status, new Uri("https://media.invalid/v" + query)).ToString());

    [Fact]
    public void ExternalTitleAndHighRateBufferFollowCurrentMedia()
    {
        var stream = new NetworkMedia("https://media.invalid/movie.mp4", title: "Caller");
        string? Read(string key) => key switch { "file-size" => "300000000", "media-title" => "Native", _ => null };
        var high = stream.Read(Read, 60);
        var normal = stream.Read(Read, 300);
        Assert.Equal("Caller", high.Title);
        Assert.True(high.HighRate && !normal.HighRate && high.NeedsBufferUpdate(normal, 0));
        Assert.True(high.IsInterrupted(20, 60));
        Assert.False(high.IsInterrupted(59.8, 60));
        Assert.True((normal with { Live = true }).IsInterrupted(0, 0));
    }

    private static DashPlaylist Dash(string body, string fields = "")
    {
        var origin = new Uri("https://media.invalid/film/vod.mpd?sig=secret");
        return DashPlaylist.Parse(System.Text.Encoding.UTF8.GetBytes(
            $"<MPD mediaPresentationDuration='PT6S'><Period>{body}</Period></MPD>"),
            origin, new NetworkMedia(origin.AbsoluteUri, fields: fields));
    }

    [Fact]
    public void DashIndexSelectsBestTrackAndExpandsTemplateWithTimeline()
    {
        var index = Dash("""
            <AdaptationSet mimeType="video/mp4">
              <BaseURL>video/</BaseURL>
              <SegmentTemplate timescale="1000" startNumber="7" initialization="init-$RepresentationID$.mp4"
                   media="$Time$-$Number%05d$-$Bandwidth$.m4s">
                <SegmentTimeline><S d="2000" r="-1"/></SegmentTimeline>
              </SegmentTemplate>
              <Representation id="low" bandwidth="1000"/>
              <Representation id="best" bandwidth="2000"/>
            </AdaptationSet>
            <AdaptationSet contentType="audio">
              <Representation id="audio"><SegmentTemplate initialization="a.mp4" media="a-$Number$.m4s" duration="2"/></Representation>
            </AdaptationSet>
            """);
        var command = index.Command("cache=yes");
        Assert.False(index.AudioOnly);
        Assert.Contains("video/init-best.mp4", command[1]);
        Assert.Contains("video/4000-00009-2000.m4s", command[1]);
        Assert.DoesNotContain("sig=secret", command[1]);
        Assert.Contains("a-3.m4s", command[4]);
    }

    [Fact]
    public void DashAudioListRetainsOrder()
    {
        var index = Dash("""
            <AdaptationSet mimeType="audio/mp4"><Representation>
              <SegmentList duration="3"><Initialization sourceURL="init.mp4"/>
                <SegmentURL media="a.m4s"/><SegmentURL media="b.m4s"/>
              </SegmentList>
            </Representation></AdaptationSet>
            """);
        Assert.True(index.AudioOnly);
        var text = index.Command("cache=yes")[1];
        Assert.True(text.IndexOf("a.m4s", StringComparison.Ordinal) < text.IndexOf("b.m4s", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<ContentProtection/>")]
    [InlineData("<BaseURL>file:///C:/media/</BaseURL>")]
    [InlineData("<BaseURL>https://other.invalid/</BaseURL>")]
    [InlineData("<BaseURL>http://media.invalid/</BaseURL>")]
    public void DashRejectsUntrustedTargetsAndProtectedContent(string extra)
    {
        var body = $"<AdaptationSet contentType='audio'>{extra}<Representation><SegmentTemplate initialization='a.mp4' media='a-$Number$.m4s' duration='2'/></Representation></AdaptationSet>";
        Assert.Throws<StreamException>(() => Dash(body, "Authorization: test"));
    }

    [Fact]
    public async Task ExchangeConsumesOnlyCredentialsPreservingProgressKeys()
    {
        using var directory = new TempDirectory("network-request");
        var exchange = new PlaybackExchange(directory.Path);
        var part = new LibraryPart(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var entry = new QueueItem(Guid.NewGuid(), "https://media.invalid/movie?sig=secret", MediaKind.Video, "Title",
            null, null, null, 123, null, [], null, null, false, null, part)
        { Network = new NetworkInput { Headers = "Authorization: private", Subtitle = "https://media.invalid/test.vtt" } };
        var request = new PlayRequest(1, Guid.NewGuid(), Guid.NewGuid(), 0, false, [entry]);
        var token = TestContext.Current.CancellationToken;
        await exchange.WriteRequestAsync(request, token);
        Assert.Equal(entry.Path, (await exchange.ConsumeRequestAsync(request.Id, token)).Items.Single().Path);
        var stored = (await exchange.ReadRequestAsync(request.Id, token)).Items.Single();
        Assert.Equal(part, stored.Part);
        Assert.Equal(entry.EntryId, stored.EntryId);
        Assert.Null(stored.Network);
        Assert.DoesNotContain("secret", stored.Path);
        await exchange.WriteRequestAsync(request with { Items = [entry with { Network = null }] }, token);
        await Assert.ThrowsAsync<InvalidDataException>(() => exchange.ReadRequestAsync(request.Id, token));
        await exchange.WriteRequestAsync(request with { Items = [entry with { Path = "file:///C:/test" }] }, token);
        await Assert.ThrowsAsync<InvalidDataException>(() => exchange.ReadRequestAsync(request.Id, token));
    }

    [Fact]
    public async Task ClearHistoryErasesOnlyHashedResumeAndBlocksLateUpdates()
    {
        using var temp = new TempDirectory("network");
        using var store = new PlayerOptionStore(temp.Path);
        var history = new PlayerHistory(new PlaybackExchange(temp.Path), store, temp.Path);
        var source = new NetworkMedia("https://media.invalid/private.mp4?key=secret", fields: "Authorization: Bearer password");
        var entry = new PlaybackQueueEntry(null, source.Title, source.Key, MediaLibraryItemKind.Video) { Network = source };
        await history.StartedAsync(entry, null);
        await history.PositionChangedAsync(entry, TimeSpan.FromSeconds(48), false);
        Assert.Empty(history.ReadRecent());
        Assert.Equal(1, history.NetworkPositionCount);
        var data = File.ReadAllText(Path.Combine(temp.Path, "network-resume.json"));
        Assert.DoesNotContain("secret", data);
        Assert.DoesNotContain("password", data);
        Assert.DoesNotContain("private", data);
        var reopened = new PlayerHistory(new PlaybackExchange(temp.Path), store, temp.Path);
        Assert.Equal(TimeSpan.FromSeconds(48), reopened.NetworkPosition(source));
        await history.ClearRecentAsync();
        await history.PositionChangedAsync(entry, TimeSpan.FromSeconds(49), false);
        Assert.Null(history.NetworkPosition(source));
        Assert.Equal(0, history.NetworkPositionCount);
    }
}
