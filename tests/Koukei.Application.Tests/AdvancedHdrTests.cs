using Koukei.Video;
using Koukei.Mpv;

namespace Koukei.Application.Tests;

public sealed class HdrOptionTests
{
    [Fact]
    public void ToneParametersDoNotLeakToPresetsOrUnrelatedDisplays()
    {
        var edits = new VideoColorOptions(ToneMapping: "reinhard") { CurvePercent = 45, PeakDetection = "yes" };
        var global = new VideoColorOptions(ToneMapping: "highlights").WithProfile("monitor", edits);
        Assert.NotEqual(global.Mapping.CacheKey, global.ForDisplay("monitor").Mapping.CacheKey);
        Assert.Equal(global.Mapping, global.UseProfile("monitor", false).ForDisplay("monitor").Mapping);
        Assert.Equal("default", (edits with { ToneMapping = "clip" }).Normalize().Mapping.Parameter);
        Assert.Equal("default", (edits with { CurvePercent = 100 }).Normalize().Mapping.Parameter);
        Assert.Equal(SdrMapping.Auto, (edits with { ToneMapping = "bad", PeakDetection = "bad" }).Normalize().Mapping);
    }
}

public sealed partial class StandardD3D11RenderingTests
{
    [Theory]
    [InlineData("hdr-plus.mp4", null, true)]
    [InlineData("hdr-dv-config.mp4", 8, false)]
    [InlineData("hdr-pq.mkv", null, false)]
    public async Task HdrMetadataFromSelectedTrack(string file, int? profile, bool plus)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        await using var player = new MpvVideoPlaybackService();
        await player.SetDisplayAsync(new(true, 700), token);
        await player.PlayWithD3D11CompositionAsync(Fixture(file), 320, 192, token);
        await WaitAsync(async () => (await player.GetPlaybackStateAsync(token)).Position > .15, token);
        var status = player.ColorStatus;
        TestContext.Current.TestOutputHelper!.WriteLine($"{file} DV={status.Metadata.DolbyVisionProfile} HDR10+={status.Metadata.Hdr10Plus} {status}");
        Assert.Equal(profile, status.Metadata.DolbyVisionProfile);
        Assert.Equal(plus, status.Metadata.Hdr10Plus);
        Assert.Equal(VideoTransfer.Pq, status.Source);
        await player.SetDisplayAsync(new(false), token);
        Assert.Equal(status.Metadata, player.ColorStatus.Metadata);
        Assert.Equal(HdrFallback.SystemSdr, player.ColorStatus.Fallback);
    }

    [Theory]
    [InlineData("dual", true)]
    [InlineData("dual", false)]
    [InlineData("ass", true)]
    [InlineData("ssa", true)]
    [InlineData("sup", true)]
    public async Task HdrDarkSubtitles(string kind, bool hdr)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(16));
        var token = timeout.Token;
        using var folder = new TempDirectory("dark-subtitles");
        await using var player = new MpvVideoPlaybackService(HardwareDecodingMode.Software, folder.Path, folder.Path);
        await player.SetDisplayAsync(new(true, 700, 160), token);
        await player.SetColorOptionsAsync(new(SubtitleWhiteNits: 80), token);
        await player.PrepareLoadAsync(true, token);
        var outputs = new System.Collections.Concurrent.ConcurrentQueue<OutputLease>();
        player.SwapChainChanged += (_, e) => outputs.Enqueue(new(e.AcquireReference(), e.SessionId, e.OutputGeneration));
        try
        {
            await player.PlayWithD3D11CompositionAsync(Fixture("hdr-dark.mkv"), 640, 384, token);
            await player.GetTracksAsync(token);
            await WaitAsync(() => Task.FromResult(player.ColorStatus.Source == VideoTransfer.Pq), token);
            if (!player.ColorStatus.Hdr10) { Assert.Equal(HdrFallback.Unsupported, player.ColorStatus.Fallback); return; }
            if (kind == "dual")
            {
                var tracks = new List<long>();
                foreach (string name in new[] { "FIRST", "SECOND" })
                {
                    var path = Path.Combine(folder.Path, name + ".srt");
                    await File.WriteAllTextAsync(path, "1\n00:00:00,000 --> 00:00:02,999\n" + name + " TEXT\n", token);
                    await player.AddSubtitleTrackAsync(path, false, token);
                    tracks.Add((await player.GetTracksAsync(token)).Single(t => t.ExternalPath == path).Id);
                }
                await player.SetSubtitlesAsync(player.SessionId, new(tracks[0], tracks[1], 0, 0, 4), token);
            }
            else if (kind == "ass")
            {
                var path = Path.Combine(folder.Path, "authored.ass");
                await File.WriteAllTextAsync(path, """
                    [Script Info]
                    ScriptType: v4.00+
                    PlayResX: 640
                    PlayResY: 384
                    [V4+ Styles]
                    Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
                    Style: Default,Arial,42,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,2,20,20,20,1
                    [Events]
                    Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
                    Dialogue: 0,0:00:00.00,0:00:02.99,Default,,0,0,0,,{\move(250,340,350,340)\1c&H0000FF&}RED
                    """, token);
                await player.AddSubtitleTrackAsync(path, true, token);
            }
            else if (kind == "ssa")
            {
                var path = Path.Combine(folder.Path, "authored.ssa");
                await File.WriteAllTextAsync(path, """
                    [Script Info]
                    ScriptType: v4.00
                    PlayResX: 640
                    PlayResY: 384
                    [V4 Styles]
                    Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, TertiaryColour, BackColour, Bold, Italic, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, AlphaLevel, Encoding
                    Style: Default,Arial,42,65280,16777215,0,0,0,0,1,0,0,2,20,20,20,0,1
                    [Events]
                    Format: Marked, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
                    Dialogue: Marked=0,0:00:00.00,0:00:02.99,Default,,0,0,0,,GREEN
                    """, token);
                await player.AddSubtitleTrackAsync(path, true, token);
            }
            else await player.AddSubtitleTrackAsync(Fixture("hdr-bitmap.sup"), true, token);
            await player.SeekAbsoluteAsync(.5, token);
            await WaitAsync(async () => (await player.GetPlaybackStateAsync(token)).Position >= .45, token);
            await player.SetDisplayAsync(new(false), token);
            if (hdr) await player.SetDisplayAsync(new(true, 700, 160), token);
            await Task.Delay(200, token);
            var chain = outputs.Last().Reference.DangerousGetHandle();
            var before = player.PresentedFrames;
            await player.SetD3D11CompositionSizeAsync(800, 480, token);
            await WaitAsync(() => Task.FromResult(player.PresentedFrames > before), token);
            await player.CloseAsync(token);
            var values = SwapchainProbe.ReadChart(chain, subtitleBands: true);
            TestContext.Current.TestOutputHelper!.WriteLine($"{kind} HDR={hdr} top/bottom RGB {string.Join(",", values)}");
            if (kind == "dual")
                Assert.All(values, v => Assert.InRange(v, hdr ? 491 : 249, hdr ? 503 : 255));
            if (kind == "ass") Assert.True(values[3] > values[4] + 100 && values[3] > values[5] + 100);
            if (kind == "ssa") Assert.True(values[4] > values[3] + 100 && values[4] > values[5] + 100);
            if (kind == "sup") Assert.InRange(values[4], 580, 606);
        }
        finally
        {
            await player.CloseAsync(token);
            foreach (var lease in outputs) lease.Reference.Dispose();
        }
    }

    [Theory]
    [InlineData("HdrCalibration.mkv", true)]
    [InlineData("hdr-hlg.mkv", false)]
    public async Task HdrOriginalPreservesTransferAndPausedFrame(string name, bool hdr)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        using var temp = new TempDirectory("hdr-export");
        var folder = Environment.GetEnvironmentVariable("KOUKEI_HDR_EVIDENCE") ?? temp.Path;
        await using var player = new MpvVideoPlaybackService();
        await player.PrepareLoadAsync(true, token);
        await player.SetDisplayAsync(new(hdr, 700), token);
        await player.PlayWithD3D11CompositionAsync(Fixture(name), 640, 320, token);
        await WaitAsync(async () => player.ColorStatus.CanExportHdr && (await player.GetPlaybackStateAsync(token)).IsSeekable &&
            player.PresentedFrames > 0, token);
        var session = player.SessionId;
        var position = (await player.GetPlaybackStateAsync(token)).Position;
        var output = player.OutputGeneration;
        var file = await player.SaveHdrPictureAsync(session, Path.Combine(folder, $"{name}.hdr.png"), token);
        Assert.True(File.Exists(file));
        Assert.Equal(output, player.OutputGeneration);
        var original = player.ColorStatus;
        await player.CompareAsync(session, true);
        Assert.True(player.ColorStatus.Comparing);
        if (original.Hdr10) Assert.False(player.ColorStatus.Hdr10);
        await player.CompareAsync(session, false);
        Assert.Equal(original, player.ColorStatus);
        var paused = await player.GetPlaybackStateAsync(token);
        Assert.True(paused.IsPaused);
        Assert.Equal(position, paused.Position);
        await player.SavePictureAsync(session, false, Path.Combine(folder, $"{name}.sdr.png"), token);
        await player.CompareAsync(session, true);
        await player.SetPausedAsync(false, token);
        Assert.False(player.ColorStatus.Comparing);
    }

    [Theory]
    [InlineData("auto", "no")]
    [InlineData("balanced", "no")]
    [InlineData("highlights", "no")]
    [InlineData("bright", "no")]
    [InlineData("mobius", "yes")]
    public async Task HdrMappedImages(string mode, string detection)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        using var temp = new TempDirectory("hdr-mapping");
        var folder = Environment.GetEnvironmentVariable("KOUKEI_HDR_EVIDENCE") ?? temp.Path;
        var file = Fixture("HdrCalibration.mkv");
        await using var player = new MpvVideoPlaybackService(HardwareDecodingMode.Software);
        var options = new VideoColorOptions(true, mode) { CurvePercent = 25, PeakDetection = detection }.Normalize();
        await player.PrepareLoadAsync(true, token);
        await player.SetColorOptionsAsync(options, token);
        SwapChainReference? chain = null;
        player.SwapChainChanged += (_, e) => { chain?.Dispose(); chain = e.AcquireReference(); };
        await player.PlayWithD3D11CompositionAsync(file, 640, 320, token);
        await WaitAsync(async () => player.ColorStatus.Source == VideoTransfer.Pq &&
            (await player.GetPlaybackStateAsync(token)).IsSeekable && player.PresentedFrames > 0, token);
        var capture = await player.CapturePictureAsync(player.SessionId, false, token);
        using var lease = Assert.IsType<SwapChainReference>(chain);
        await player.SavePictureAsync(player.SessionId, false, Path.Combine(folder, mode + ".png"), token);
        await using var preview = new VideoPreviewSession(file, 320, true, null, options.Mapping);
        var frame = await preview.CaptureAsync(0, true, token);
        Assert.NotNull(frame);
        using var generator = new MpvThumbnailGenerator();
        Assert.NotNull(await generator.CreateAsync(file, Path.Combine(folder, mode + "-poster.png"), null, 320, options.Mapping, token));
        static int[] Samples(byte[] pixels, int width, int height) => Enumerable.Range(0, 40)
            .SelectMany(i => Enumerable.Range(0, 3).Select(channel =>
                (int)pixels[(height * (2 * (i / 10) + 1) / 8 * width + width * (2 * (i % 10) + 1) / 20) * 4 + 2 - channel])).ToArray();
        var reference = Samples(capture.Pixels, capture.Width, capture.Height);
        var thumbnail = Samples(frame.Pixels.ToArray(), frame.Width, frame.Height);
        await player.CloseAsync(token);
        var displayed = SwapchainProbe.ReadChart(lease.DangerousGetHandle(), calibration: true);
        using var decoder = new MpvSeekPreviewThumbnailGenerator(640);
        async Task<int[]> Load(string suffix)
        {
            var image = await decoder.CaptureAsync(Path.Combine(folder, mode + suffix), 0, true, token);
            Assert.NotNull(image);
            return Samples(image.Pixels.ToArray(), image.Width, image.Height);
        }
        var saved = await Load(".png");
        var poster = await Load("-poster.png");
        int Delta(int[] values) => reference.Zip(values, (a, b) => Math.Abs(a - b)).Max();
        TestContext.Current.TestOutputHelper!.WriteLine($"{mode} 100/203/1000 nit G={reference[52]}/{reference[58]}/{reference[79]} " +
            $"max RGB delta vs clipboard buffer: display={Delta(displayed)} preview={Delta(thumbnail)} PNG={Delta(saved)} poster={Delta(poster)}");
        foreach (var values in new[] { displayed, thumbnail, saved, poster }) Assert.InRange(Delta(values), 0, 5);
    }
}
