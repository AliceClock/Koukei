using Koukei.Video;

namespace Koukei.Application.Tests;

public sealed class VideoColorTests
{
    [Theory]
    [InlineData("", "10", "auto")]
    [InlineData("auto", "10", "auto")]
    [InlineData("no", "no", "no")]
    [InlineData("8", "8", "8")]
    public void AutomaticDitherTracksHdrSurfaceWithoutChangingOverrides(string value, string hdr, string sdr)
    {
        var options = new VideoRenderOptions { Dither = value };
        Assert.Equal(hdr, options.Properties(new(), true)["dither-depth"]);
        Assert.Equal(sdr, options.Properties(new(), false)["dither-depth"]);
    }

    [Theory]
    [InlineData("bt.1886", "yuv420p10le", VideoTransfer.Sdr, 10)]
    [InlineData("pq", "p010", VideoTransfer.Pq, 10)]
    [InlineData("hlg", "p010le", VideoTransfer.Hlg, 10)]
    [InlineData("gamma2.2", "nv12", VideoTransfer.Sdr, 8)]
    [InlineData(null, "d3d11", VideoTransfer.Unknown, 0)]
    public void OnlyTransferDeterminesHdr(string? transfer, string format, VideoTransfer expected, int depth)
    {
        var signal = VideoSignal.From(transfer, format, "bt.2020");
        var output = signal.Decide(new(true, 599.9), new());
        var hdr = expected is VideoTransfer.Pq or VideoTransfer.Hlg;
        Assert.Equal(expected, output.Source);
        Assert.Equal(depth, output.SourceDepth);
        Assert.Equal(hdr, output.Hdr10);
        Assert.Equal(hdr ? 600 : 0, output.PeakNits);
        Assert.False(signal.Decide(new(false, 1000), new()).Hdr10);
    }

    [Fact]
    public void DisplayProfilesOverrideOnlyTheSelectedPhysicalOutput()
    {
        var signal = VideoSignal.From("pq", "p010", "bt.2020");
        var screen = new VideoDisplayCapabilities(true, 700, 160) { MonitorKey = "A" };
        var options = new VideoColorOptions().WithProfile("A", new(PeakNits: 850, SubtitleWhiteNits: 120))
            .WithProfile("B", new(true, "hable"));
        var status = signal.Decide(screen, options);
        Assert.True(status.ManualPeak);
        Assert.Equal(850, status.PeakNits);
        Assert.Equal(120, status.SubtitleWhiteNits);
        var shared = options.UseProfile("A", false);
        Assert.Equal(700, signal.Decide(screen, shared).PeakNits);
        Assert.Equal(850, signal.Decide(screen, shared.UseProfile("A", true)).PeakNits);
        Assert.Equal(HdrFallback.ForcedSdr, signal.Decide(screen with { MonitorKey = "B" }, options).Fallback);
        Assert.Equal(700, signal.Decide(screen, options.WithProfile("A", null)).PeakNits);
        Assert.Equal(700, signal.Decide(screen with { MonitorKey = "" }, options).PeakNits);
        Assert.Equal(HdrFallback.DisplayUnavailable, signal.Decide(new() { QueryFailed = true }, options).Fallback);
        Assert.Equal(0, new VideoColorOptions(PeakNits: 10001).Normalize().PeakNits);
    }

    [Fact]
    public void ForceSdrAndUnavailableMonitorMetadata()
    {
        var signal = VideoSignal.From("pq", "p010", "bt.2020");
        Assert.Equal(1000, signal.Decide(new(true, double.NaN), new()).PeakNits);
        Assert.Equal(400, signal.Decide(new(true, 700), new(PeakNits: 400)).PeakNits);
        Assert.Equal(HdrFallback.ForcedSdr, signal.Decide(new(true), new(true)).Fallback);
        Assert.Equal(HdrFallback.SystemSdr, signal.Decide(new(false), new()).Fallback);
        Assert.Equal(new VideoColorOptions(), new VideoColorOptions(false, "invalid", -1).Normalize());
    }
}

public sealed partial class StandardD3D11RenderingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HdrPlaylistStartupPreservesRequestedTransportAndProfile(bool paused)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        await using var player = new MpvVideoPlaybackService();
        await player.SetDisplayAsync(new(true, 700) { MonitorKey = "panel" }, token);
        await player.SetColorOptionsAsync(new VideoColorOptions().WithProfile("panel", new(PeakNits: 850)), token);
        await player.PrepareLoadAsync(paused, token);
        await player.PlayPlaylistWithD3D11CompositionAsync([Fixture("hdr-recovery.mkv")], 0, 640, 360, token);
        await WaitAsync(async () => player.PresentedFrames > 0 &&
            (await player.GetPlaybackStateAsync(token)) is { IsSeekable: true } state &&
            (paused ? state.IsPaused : state.Position > .3 && !state.IsPaused), token);
        if (player.ColorStatus.Hdr10) Assert.Equal(850, player.ColorStatus.PeakNits);
        var drops = await player.ReadVideoDropsAsync(player.SessionId, token);
        Assert.NotNull(drops.Decoder);
        Assert.NotNull(drops.Output);
        var stale = await player.ReadVideoDropsAsync(Guid.NewGuid(), token);
        Assert.Null(stale.Decoder);
        Assert.Null(stale.Output);
        await player.SetPausedAsync(true, token);
        var position = (await player.GetPlaybackStateAsync(token)).Position;
        await Task.Delay(250, token);
        var still = await player.GetPlaybackStateAsync(token);
        Assert.True(still.IsPaused);
        Assert.InRange(Math.Abs(still.Position - position), 0, .05);
    }

    [Theory]
    [InlineData(700)]
    [InlineData(4000)]
    public async Task HdrCalibrationRetainsShadowsHighlightsAndColor(int peak)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await using var player = new MpvVideoPlaybackService(HardwareDecodingMode.Software);
        await player.PrepareLoadAsync(true, token);
        await player.SetDisplayAsync(new(true, peak, 160), token);
        var outputs = new System.Collections.Concurrent.ConcurrentQueue<OutputLease>();
        player.SwapChainChanged += (_, e) => outputs.Enqueue(new(e.AcquireReference(), e.SessionId, e.OutputGeneration));
        try
        {
            await player.PlayWithD3D11CompositionAsync(Fixture("HdrCalibration.mkv"), 640, 320, token);
            await WaitAsync(async () => player.ColorStatus.Source == VideoTransfer.Pq &&
                (await player.GetPlaybackStateAsync(token)).IsSeekable && !outputs.IsEmpty, token);
            var status = player.ColorStatus;
            var log = TestContext.Current.TestOutputHelper!;
            log.WriteLine(status.Metadata.ToString());
            if (!status.Hdr10) { Assert.Equal(HdrFallback.Unsupported, status.Fallback); return; }
            var chain = outputs.Last().Reference.DangerousGetHandle();
            // Settings displays the paused first frame without a seek.
            await WaitAsync(() => Task.FromResult(SwapchainProbe.PresentCount(chain) > 0), token);
            await player.CloseAsync(token);
            var rgb = SwapchainProbe.ReadChart(chain, calibration: true);
            var gray = Enumerable.Range(0, 30).Select(i => rgb[3 * i + 1]).ToArray();
            log.WriteLine($"PQ {peak} neutral: {string.Join(", ", gray)}");
            log.WriteLine($"PQ {peak} colors: {string.Join(", ", rgb.Skip(90))}");
            Assert.Equal(new HdrMetadata(4000, 4000, 600), status.Metadata);
            Assert.True(gray.Zip(gray.Skip(1), (a, b) => a < b).All(x => x));
            Assert.InRange(gray[0], 0, 15);
            Assert.InRange(gray[17], 514, 526); // 100 nits before the shoulder
            Assert.InRange(gray[19], 588, 600); // 203 nits
            Assert.InRange(gray[^1], peak == 700 ? 723 : 917, peak == 700 ? 736 : 931);
            for (int i = 0; i < 30; i++)
                for (int c = 0; c < 3; c++) Assert.InRange(Math.Abs(rgb[3 * i + c] - gray[i]), 0, 3);
            for (int c = 0; c < 3; c++)
                Assert.True(rgb[90 + c * 3 + c] > 400 && rgb[90 + c * 3 + (c + 1) % 3] < 100);
            for (int i = 36; i < 40; i++)
                Assert.True(rgb[3 * i] > rgb[3 * i + 1] && rgb[3 * i + 1] > rgb[3 * i + 2]);
        }
        finally
        {
            await player.CloseAsync(CancellationToken.None);
            foreach (var lease in outputs) lease.Reference.Dispose();
        }
    }

    [Fact]
    public async Task OnlyMatchingTemporaryPauseMayResumeTheVideo()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        await using var player = new MpvVideoPlaybackService();
        await player.PlayWithD3D11CompositionAsync(Fixture("hdr-recovery.mkv"), 640, 360, token);
        await WaitAsync(async () => (await player.GetPlaybackStateAsync(token)) is
            { Status: VideoPlaybackStatus.Playing, Position: > .3 }, token);
        var session = player.SessionId;
        var drag = new object();
        await player.PauseTemporarilyAsync(session, drag);
        await WaitAsync(async () => (await player.GetPlaybackStateAsync(token)).IsPaused, token);
        await player.AdjustZoomAsync(session, 1);
        await player.AdjustZoomAsync(session, -1);
        await player.ResumeTemporaryPauseAsync(Guid.NewGuid(), drag);
        await player.ResumeTemporaryPauseAsync(session, new object());
        await Task.Delay(200, token);
        var paused = await player.GetPlaybackStateAsync(token);
        Assert.True(paused.IsPaused);
        await player.ResumeTemporaryPauseAsync(session, drag);
        await WaitAsync(async () => (await player.GetPlaybackStateAsync(token)).Position > paused.Position + .2, token);

        var minimize = new object();
        await player.PauseTemporarilyAsync(session, minimize);
        await WaitAsync(async () => (await player.GetPlaybackStateAsync(token)).IsPaused, token);
        await player.SetPausedAsync(true, token);
        await player.ResumeTemporaryPauseAsync(session, minimize);
        await Task.Delay(200, token);
        Assert.True((await player.GetPlaybackStateAsync(token)).IsPaused);
    }

    [Fact]
    public async Task DisplayLossHoldsTheNativeClockUntilRedrawAndHonorsManualPause()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        var token = timeout.Token;
        await using var player = new MpvVideoPlaybackService();
        await player.PlayWithD3D11CompositionAsync(Fixture("hdr-recovery.mkv"), 640, 360, token);
        await WaitAsync(async () => (await player.GetPlaybackStateAsync(token)) is
            { Status: VideoPlaybackStatus.Playing, Position: > .3 }, token);
        var session = player.SessionId;
        Assert.Null(await player.PauseForDisplayLossAsync(Guid.NewGuid()));
        var hold = await player.PauseForDisplayLossAsync(session);
        Assert.NotNull(hold);
        Assert.Null(await player.PauseForDisplayLossAsync(session));
        await Task.Delay(150, token);
        var still = await player.GetPlaybackStateAsync(token);
        Assert.False(still.IsPaused);
        await player.SetDisplayAsync(new(true, 700), token);
        var count = player.PresentedFrames;
        Assert.True(await hold.RedrawAsync());
        await WaitAsync(() => Task.FromResult(player.PresentedFrames > count), token);
        await Task.Delay(400, token);
        Assert.Equal(still.Position, (await player.GetPlaybackStateAsync(token)).Position);
        await hold.ResumeAsync();
        await hold.DisposeAsync();
        await WaitAsync(async () => (await player.GetPlaybackStateAsync(token)).Position > still.Position + .2, token);

        var second = await player.PauseForDisplayLossAsync(session);
        Assert.NotNull(second);
        await player.SetPausedAsync(true, token);
        await second.ResumeAsync();
        await second.DisposeAsync();
        Assert.Null(await player.PauseForDisplayLossAsync(session));
        await Task.Delay(150, token);
        var paused = await player.GetPlaybackStateAsync(token);
        Assert.True(paused.IsPaused);
        await Task.Delay(300, token);
        Assert.Equal(paused.Position, (await player.GetPlaybackStateAsync(token)).Position);
        await player.SetPausedAsync(false, token);
        await WaitAsync(async () => (await player.GetPlaybackStateAsync(token)).Position > paused.Position + .2, token);

        for (var i = 0; i < 8; i++)
        {
            var interrupted = await player.PauseForDisplayLossAsync(session);
            Assert.NotNull(interrupted);
            await interrupted.DisposeAsync();
            await interrupted.ResumeAsync();
            Assert.True((await player.GetPlaybackStateAsync(token)).IsPaused);
            await player.SetPausedAsync(false, token);
            Assert.False((await player.GetPlaybackStateAsync(token)).IsPaused);
        }
        var resumed = await player.GetPlaybackStateAsync(token);
        await WaitAsync(async () => (await player.GetPlaybackStateAsync(token)).Position > resumed.Position + .2, token);
        var closing = await player.PauseForDisplayLossAsync(session);
        Assert.NotNull(closing);
        await player.CloseAsync(token);
        Assert.False(closing.IsCurrent);
        await closing.DisposeAsync();
    }

    [Theory]
    [InlineData("hdr-pq.mkv")]
    [InlineData("hdr-hlg.mkv")]
    public async Task HdrChartPreviewUsesSdr(string name)
    {
        var token = TestContext.Current.CancellationToken;
        await using var preview = new VideoPreviewSession(Fixture(name), 320);
        var frame = await preview.CaptureAsync(.5, true, token);
        Assert.NotNull(frame);
        var row = Enumerable.Range(0, 5).Select(i => (int)frame.Pixels.Span[
            (frame.Width * (frame.Height / 2) + (2 * i + 1) * frame.Width / 10) * 4 + 1]).ToArray();
        TestContext.Current.TestOutputHelper!.WriteLine($"Preview {string.Join(", ", row)}");
        Assert.InRange(row[^1], 225, 255);
        Assert.True(row.Zip(row.Skip(1), (a, b) => a < b).All(x => x));
        using var temp = new TempDirectory("hdr-poster");
        using var generator = new Mpv.MpvThumbnailGenerator();
        var poster = await generator.CreateAsync(Fixture(name), Path.Combine(temp.Path, "poster.png"), TimeSpan.FromSeconds(.5), 320, token);
        Assert.NotNull(poster);
        Assert.True(File.Exists(poster));
    }

    [Theory]
    [InlineData("hdr-pq.mkv", VideoTransfer.Pq, false)]
    [InlineData("hdr-pq.mkv", VideoTransfer.Pq, true)]
    [InlineData("hdr-hlg.mkv", VideoTransfer.Hlg, true)]
    [InlineData("hdr-hlg.mkv", VideoTransfer.Hlg, false)]
    public async Task HdrChartIsRenderedIntoTheNegotiatedOutput(string name, VideoTransfer transfer, bool displayHdr)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await using var player = new MpvVideoPlaybackService(HardwareDecodingMode.Software);
        await player.PrepareLoadAsync(true, token);
        // Inject only display capabilities. The shader, DXGI chain and pixel readback are real.
        await player.SetDisplayAsync(new(displayHdr, 1000, 160), token);
        var outputs = new System.Collections.Concurrent.ConcurrentQueue<OutputLease>();
        player.SwapChainChanged += (_, e) => outputs.Enqueue(new(e.AcquireReference(), e.SessionId, e.OutputGeneration));
        try
        {
            await player.PlayWithD3D11CompositionAsync(Fixture(name), 160, 96, token);
            await player.GetTracksAsync(token).WaitAsync(token);
            await WaitAsync(async () => player.ColorStatus.Source != VideoTransfer.Unknown &&
                (await player.GetPlaybackStateAsync(token)).IsSeekable, token);
            var status = player.ColorStatus;
            TestContext.Current.TestOutputHelper!.WriteLine(status.ToString());
            Assert.Equal(transfer, status.Source);
            Assert.Equal(10, status.SourceDepth);
            Assert.Equal("bt.2020", status.Primaries);
            if (displayHdr && !status.Hdr10) Assert.Equal(HdrFallback.Unsupported, status.Fallback);
            else Assert.Equal(displayHdr ? HdrFallback.None : HdrFallback.SystemSdr, status.Fallback);
            var format = status.Hdr10 ? 24u : 87u;
            await WaitAsync(() => Task.FromResult(outputs.Any(l => l.Generation == player.OutputGeneration &&
                SwapchainProbe.Format(l.Reference.DangerousGetHandle()) == format)), token);
            var chain = outputs.Last().Reference.DangerousGetHandle();
            await player.SeekAbsoluteAsync(.5, token);
            await WaitAsync(async () => (await player.GetPlaybackStateAsync(token)).Position >= .45 &&
                SwapchainProbe.PresentCount(chain) > 0, token);

            var image = await player.CapturePictureAsync(player.SessionId, false, token);
            var row = Enumerable.Range(0, 5).Select(i => (int)image.Pixels[(image.Width * 48 + i * 32 + 16) * 4 + 1]).ToArray();
            TestContext.Current.TestOutputHelper.WriteLine($"SDR capture {string.Join(", ", row)}");
            Assert.Equal(status, player.ColorStatus);
            var count = SwapchainProbe.PresentCount(chain);
            await player.SetD3D11CompositionSizeAsync(320, 192, token);
            await WaitAsync(() => Task.FromResult(SwapchainProbe.Size(chain) == (320u, 192u) &&
                SwapchainProbe.PresentCount(chain) > count), token);
            await player.CloseAsync(token);
            Assert.Equal(VideoTransfer.Unknown, player.ColorStatus.Source);
            Assert.Equal(format, SwapchainProbe.Format(chain));
            var samples = SwapchainProbe.ReadChart(chain);
            TestContext.Current.TestOutputHelper.WriteLine($"DXGI {format} green {string.Join(", ", samples)}");
            // Test black in physical units. One code step near PQ black is
            // much smaller than one step at 100 nits or in 8-bit SDR.
            if (status.Hdr10)
            {
                var code = Math.Pow(samples[0] / 1023d, 32d / 2523);
                var black = 10000 * Math.Pow(Math.Max(0, code - 3424d / 4096) / (2413d / 128 - 2392d / 128 * code), 16384d / 2610);
                TestContext.Current.TestOutputHelper.WriteLine($"PQ black {black:F5} cd/m²");
                Assert.InRange(black, 0, .005);
            }
            else Assert.InRange(samples[0], 0, 2);
            Assert.True(samples.Zip(samples.Skip(1), (a, b) => a < b).All(x => x), string.Join(", ", samples));
            if (status.Hdr10)
            {
                // Full-range RGB10. HLG gray is inverse OETF followed by the 1000-nit
                // reference display's 1.2 system gamma, then encoded as PQ.
                int[] expected = transfer == VideoTransfer.Pq ? [0, 520, 594, 668, 769] : [0, 303, 452, 593, 769];
                for (var i = 1; i < samples.Length; ++i)
                    Assert.InRange(Math.Abs(samples[i] - expected[i]), 0, 6);
            }
            if (!status.Hdr10)
                for (var i = 0; i < samples.Length; ++i)
                    Assert.InRange(Math.Abs(samples[i] - row[i]), 0, 6);
            Assert.InRange(row[^1], 225, 255);
        }
        finally
        {
            await player.CloseAsync(CancellationToken.None);
            foreach (var lease in outputs) lease.Reference.Dispose();
        }
    }

    [Fact]
    public async Task HdrChartPlaylistChangesTargetsWithinOneSession()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await using var player = new MpvVideoPlaybackService();
        await player.SetDisplayAsync(new(true, 700, 212), token);
        await player.PrepareLoadAsync(true, token);
        await player.PlayPlaylistWithD3D11CompositionAsync(
            [Fixture("hdr-pq.mkv"), Fixture("black-intro.mp4"), Fixture("hdr-hlg.mkv")], 0, 160, 96, token);
        var session = player.SessionId;
        await player.GetTracksAsync(token).WaitAsync(token);
        await WaitAsync(() => Task.FromResult(player.ColorStatus.Source == VideoTransfer.Pq), token);
        var hdr = player.ColorStatus.Hdr10;
        foreach (var (index, transfer) in new[] { (1, VideoTransfer.Sdr), (2, VideoTransfer.Hlg), (0, VideoTransfer.Pq) })
        {
            await player.PlayPlaylistItemAsync(index, token);
            await WaitAsync(() => Task.FromResult(player.ColorStatus.Source == transfer), token);
            Assert.Equal(hdr && transfer != VideoTransfer.Sdr, player.ColorStatus.Hdr10);
            Assert.Equal(session, player.SessionId);
        }
    }

    [Theory]
    [InlineData(0, 160, 569)]
    [InlineData(0, 212, 594)]
    [InlineData(80, 212, 497)]
    public async Task HdrChartSubtitleWhiteUsesSdrReference(int setting, int systemWhite, int pqCode)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var temp = new TempDirectory("hdr-subtitles");
        var path = Path.Combine(temp.Path, "test.srt");
        await File.WriteAllTextAsync(path, "1\n00:00:00,000 --> 00:00:01,999\nHDR TEST\n", token);
        await using var player = new MpvVideoPlaybackService(HardwareDecodingMode.Software);
        await player.SetDisplayAsync(new(true, 700, systemWhite), token);
        await player.SetColorOptionsAsync(new(SubtitleWhiteNits: setting), token);
        await player.PrepareLoadAsync(true, token);
        var outputs = new System.Collections.Concurrent.ConcurrentQueue<OutputLease>();
        player.SwapChainChanged += (_, e) => outputs.Enqueue(new(e.AcquireReference(), e.SessionId, e.OutputGeneration));
        try
        {
            await player.PlayWithD3D11CompositionAsync(Fixture("hdr-pq.mkv"), 640, 384, token);
            await player.GetTracksAsync(token).WaitAsync(token);
            await WaitAsync(() => Task.FromResult(player.ColorStatus.Source == VideoTransfer.Pq), token);
            if (!player.ColorStatus.Hdr10)
            {
                Assert.Equal(HdrFallback.Unsupported, player.ColorStatus.Fallback);
                return;
            }
            await player.AddSubtitleTrackAsync(path, true, token);
            await player.SeekAbsoluteAsync(.5, token);
            await WaitAsync(async () => (await player.GetPlaybackStateAsync(token)).Position >= .45, token);
            var chain = outputs.Last().Reference.DangerousGetHandle();
            var count = SwapchainProbe.PresentCount(chain);
            await player.SetD3D11CompositionSizeAsync(800, 480, token);
            await WaitAsync(() => Task.FromResult(SwapchainProbe.Size(chain) == (800u, 480u) &&
                SwapchainProbe.PresentCount(chain) > count), token);
            await player.CloseAsync(token);
            var white = SwapchainProbe.ReadChart(chain, subtitle: true)[0];
            TestContext.Current.TestOutputHelper!.WriteLine($"Subtitle PQ white {white}, expected {pqCode}");
            Assert.InRange(white, pqCode - 6, pqCode + 6);
        }
        finally
        {
            await player.CloseAsync(CancellationToken.None);
            foreach (var lease in outputs) lease.Reference.Dispose();
        }
    }

    [Fact]
    public async Task PausedVideoRebindsWithoutReloadingWhenDisplayChanges()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await using var player = new MpvVideoPlaybackService();
        await player.PrepareLoadAsync(true, token);
        await player.PlayWithD3D11CompositionAsync(Fixture("hdr-pq.mkv"), 160, 96, token);
        await player.GetTracksAsync(token).WaitAsync(token);
        await WaitAsync(async () => player.ColorStatus.Source == VideoTransfer.Pq &&
            (await player.GetPlaybackStateAsync(token)).IsSeekable, token);
        Assert.Equal(HdrFallback.SystemSdr, player.ColorStatus.Fallback);
        await player.SeekAbsoluteAsync(.75, token);
        await WaitAsync(async () => (await player.GetPlaybackStateAsync(token)).Position >= .70, token);
        var session = player.SessionId;
        var generation = player.OutputGeneration;
        await player.SetDisplayAsync(new(true, 600), token);
        var supported = player.ColorStatus.Hdr10;
        if (supported)
        {
            Assert.True(generation < player.OutputGeneration);
            Assert.Equal(600, player.ColorStatus.PeakNits);
            Assert.False(await player.RejectHdrSurfaceAsync(session, generation));
            Assert.True(await player.RejectHdrSurfaceAsync(session, player.OutputGeneration));
        }
        Assert.Equal(HdrFallback.Unsupported, player.ColorStatus.Fallback);
        // Moving on one display must not retry a rejected surface. A different
        // display with identical characteristics must get its own negotiation.
        var rejected = player.OutputGeneration;
        await player.SetDisplayAsync(new(true, 600), token);
        Assert.Equal(rejected, player.OutputGeneration);
        Assert.Equal(HdrFallback.Unsupported, player.ColorStatus.Fallback);
        await player.SetDisplayAsync(new(true, 600) { DisplayGeneration = 2 }, token);
        Assert.Equal(supported, player.ColorStatus.Hdr10);
        if (supported) Assert.True(player.OutputGeneration > rejected);
        foreach (var curve in new[] { "mobius", "reinhard", "hable", "clip", "auto" })
        {
            await player.SetColorOptionsAsync(new(true, curve), token);
            Assert.Equal(HdrFallback.ForcedSdr, player.ColorStatus.Fallback);
        }
        await player.SetColorOptionsAsync(new(PeakNits: 400), token);
        Assert.Equal(supported, player.ColorStatus.Hdr10);
        if (supported) Assert.Equal(400, player.ColorStatus.PeakNits);
        await player.SetDisplayAsync(new(false), token);
        Assert.Equal(HdrFallback.SystemSdr, player.ColorStatus.Fallback);
        var state = await player.GetPlaybackStateAsync(token);
        Assert.True(state.IsPaused);
        Assert.InRange(state.Position, .70, .80);
        Assert.Equal(session, player.SessionId);
    }
}
