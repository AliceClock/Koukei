using System.Diagnostics;
using Koukei.Application.Playback;
using Koukei.Video;

namespace Koukei.Application.Tests;

public sealed class AdvancedPreferenceTests
{
    [Theory]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh-Hant-HK", "zh-Hant")]
    [InlineData("CHT", "zh-Hant")]
    [InlineData("chi", "zh")]
    [InlineData("jpn", "ja")]
    public void LanguageTags(string tag, string expected) => Assert.Equal(expected, TrackLanguage.Normalize(tag));

    [Fact]
    public void PositionedSubtitlesRespectAuthorLayoutAndEscapeControlSequences()
    {
        Assert.False(MpvVideoPlaybackService.MovableCaption("ASS", false));
        Assert.True(MpvVideoPlaybackService.MovableCaption("ssa", true));
        Assert.False(MpvVideoPlaybackService.MovableCaption("hdmv_pgs_subtitle", true));
        Assert.True(MpvVideoPlaybackService.MovableCaption("subrip", false));
        var text = MpvVideoPlaybackService.CaptionText("{\\pos(0,0)}\r\nLine 2", "#123456", new());
        // A linguistic comparison ignores the zero-width escape after the literal slash.
        Assert.DoesNotContain(@"{\pos(", text, StringComparison.Ordinal);
        Assert.Contains("\\{\\\u200Bpos(0,0)\\}", text, StringComparison.Ordinal);
        Assert.Contains(@"\NLine 2", text);
        Assert.Contains(@"\1c&H563412&", text);
        Assert.DoesNotContain('\n', text);
    }

    [Fact]
    public void PositionsRoundTripAcrossTheSubtitleSizeRange()
    {
        foreach (var size in new[] { 24, 55, 62, 96 })
        {
            double previous = -1;
            for (var percent = 0; percent <= 100; percent++)
            {
                var anchor = MpvVideoPlaybackService.SubtitleAnchor(percent, size);
                Assert.InRange(anchor, 0, 100);
                Assert.True(anchor > previous);
                Assert.Equal(percent, MpvVideoPlaybackService.SubtitlePercent((float)anchor, size));
                previous = anchor;
            }
        }
    }

    [Fact]
    public void LegacyAndInvalidPositionsPreserveOtherPerVideoChoices()
    {
        var legacy = System.Text.Json.JsonSerializer.Deserialize<VideoPreferences>(
            """{"AudioIndex":3,"SecondaryPosition":16,"SubtitleDelay":0.5}""")!;
        Assert.Null(legacy.PrimaryPosition);
        Assert.Equal(16, legacy.SecondaryPosition);
        Assert.Equal(50, legacy.PrimaryHorizontal);
        Assert.Equal(50, legacy.SecondaryHorizontal);
        var edited = legacy with
        {
            PrimaryPosition = 0, SecondaryPosition = 100, PrimaryHorizontal = 12, SecondaryHorizontal = 90
        };
        Assert.Equal(edited, System.Text.Json.JsonSerializer.Deserialize<VideoPreferences>(
            System.Text.Json.JsonSerializer.Serialize(edited)));
        var invalid = edited with { PrimaryPosition = 101, SecondaryPosition = -1 };
        Assert.Null(invalid.PrimaryPosition);
        Assert.Equal(50, (edited with { PrimaryHorizontal = -1 }).PrimaryHorizontal);
        Assert.Equal(50, (edited with { SecondaryHorizontal = 101 }).SecondaryHorizontal);
        Assert.Equal(0, invalid.SecondaryPosition);
        Assert.Equal(3, invalid.AudioIndex);
        Assert.Equal(.5, invalid.SubtitleDelay);
    }

    [Fact]
    public void RankTracksByTypeLanguageSourceAndFlags()
    {
        var rules = new TrackSelectionOptions { SecondSubtitle = "zh-Hant", ThirdSubtitle = "en",
            SecondAudio = "en", PreferBilingual = true, Source = SubtitleSource.External };
        var options = new PlayerOptions { AudioLanguage = "ja", SubtitleMode = 1, SubtitleLanguage = "zh-Hans", TrackSelection = rules };
        VideoTrackInfo? Select(params VideoTrackInfo[] items) =>
            TrackLanguage.Select(items, items[0].Type, options, "film.mkv");
        var commentary = new VideoTrackInfo(1, VideoTrackType.Audio, "Director commentary", "jpn", null, true);
        var english = new VideoTrackInfo(2, VideoTrackType.Audio, "Dub", "eng", null, false);
        var original = english with { Id = 3, Title = "Original" };
        Assert.Equal(original, Select(commentary, english, original));
        var forced = new VideoTrackInfo(4, VideoTrackType.Subtitle, "简中", "zh", null, true) { IsForced = true };
        var embedded = forced with { Id = 5, IsForced = false, IsSelected = false };
        var traditional = embedded with { Id = 6, Title = "繁體中文" };
        var external = embedded with { Id = 7, ExternalPath = "film.zh-Hans.ass" };
        var bilingual = embedded with { Id = 8, ExternalPath = "film.chs.eng.srt" };
        Assert.Equal(bilingual, Select(forced, traditional, embedded, external, bilingual));
        Assert.Equal(traditional, Select(forced, traditional));
        Assert.Equal(forced, Select(forced));
        options = options with { TrackSelection = rules with { Source = SubtitleSource.Embedded, ForcedFallback = false } };
        Assert.Equal(embedded, Select(external, embedded, bilingual));
        Assert.Null(Select(forced));
        options = options with { AudioLanguage = "", SubtitleMode = 0 };
        var selected = english with { IsSelected = true };
        Assert.Equal(original, Select(selected, original));
        Assert.Equal(embedded, Select(embedded));
        options = new();
        Assert.Null(Select(embedded));
    }

    [Fact]
    public void TitledEpisodesShareHintsWithoutGuessingBetweenIdenticalTracks()
    {
        var first = LocalMediaFiles.SeriesKey("Videos/Show.S01E01.First.mkv");
        Assert.NotNull(first);
        Assert.Equal(first, LocalMediaFiles.SeriesKey("Videos/Show.S01E02.Second.mkv"));
        Assert.NotEqual(first, LocalMediaFiles.SeriesKey("Videos/Show.S02E02.Second.mkv"));
        var track = new VideoTrackInfo(1, VideoTrackType.Audio, null, "eng", null, false);
        var selected = track with { Id = 2, IsSelected = true };
        var hint = TrackLanguage.Identity(track, "first.mkv");
        Assert.Equal(selected, TrackLanguage.Select([track, selected], VideoTrackType.Audio, new(), "next.mkv", hint));
        Assert.Null(TrackLanguage.Select([track, selected], VideoTrackType.Audio, new(), "next.mkv", hint, matchOnly: true));
    }

    [Fact]
    public void FolderSearchMatchesOnlyTheCurrentEpisodeAndIsOptional()
    {
        using var temp = new TempDirectory("sidecar-folders");
        var media = Path.Combine(temp.Path, "Show.01.mkv");
        foreach (var name in new[] { "Subs", "Subtitles" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(temp.Path, name));
            File.WriteAllText(Path.Combine(folder.FullName, "Show.01.zh.srt"), "one");
            File.WriteAllText(Path.Combine(folder.FullName, "Show.010.zh.srt"), "ten");
        }
        Assert.Empty(VideoSubtitleSidecar.FindMatches(media, false));
        var matches = VideoSubtitleSidecar.FindMatches(media, true);
        Assert.Equal(2, matches.Count);
        Assert.All(matches, m => Assert.EndsWith("Show.01.zh.srt", m));
    }

    [Fact]
    public void DetectOnlySymmetricBlackBars()
    {
        var pixels = new byte[160 * 100 * 4];
        var frame = new CapturedPicture(160, 100, pixels);
        Assert.Empty(MpvVideoPlaybackService.DetectBars(frame));
        Array.Fill(pixels, (byte)120, 160 * 10 * 4, 160 * 80 * 4);
        Assert.Equal("160x80+0+10", MpvVideoPlaybackService.DetectBars(frame));
        Array.Fill(pixels, (byte)120, 0, 160 * 10 * 4);
        Assert.Empty(MpvVideoPlaybackService.DetectBars(frame));
    }

    [Fact]
    public async Task AdvancedOptionsRoundTripAndNeverApplyAnIccProfileToHdr10()
    {
        using var temp = new TempDirectory("advanced-options");
        var options = new PlayerOptions { Rendering = new() { Preset = RenderPreset.HighQuality, Deband = "no",
            DisplayIcc = true, Sync = VideoSyncMode.Interpolate, Downscale = "bogus" },
            TrackSelection = new() { Source = SubtitleSource.Embedded, SecondSubtitle = "zh-Hans", ThirdAudio = "bogus" } };
        using (var store = new Koukei.UI.Services.PlayerOptionStore(temp.Path)) await store.UpdateAsync(_ => options);
        using var restored = new Koukei.UI.Services.PlayerOptionStore(temp.Path);
        Assert.Equal(options, restored.Current);
        var display = new VideoDisplayCapabilities(true) { RefreshRate = 120, ProfilePath = "monitor.icm" };
        var properties = restored.Current.Rendering.Properties(display, false);
        Assert.Equal("no", properties["deband"]);
        Assert.Equal("mitchell", properties["dscale"]);
        Assert.Equal("monitor.icm", properties["icc-profile"]);
        Assert.Equal("120", properties["display-fps-override"]);
        Assert.Equal("yes", properties["interpolation"]);
        Assert.Empty(restored.Current.Rendering.Properties(display, true)["icc-profile"]);
        Assert.Empty(restored.Current.TrackSelection.ThirdAudio);
    }
}

public sealed partial class StandardD3D11RenderingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QualityAndMirrorChangeTheD3D11Picture(bool hdr)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        var token = timeout.Token;
        await using var video = new MpvVideoPlaybackService();
        await video.SetDisplayAsync(new(hdr, 1000) { RefreshRate = 60 }, token);
        var outputs = new System.Collections.Concurrent.ConcurrentQueue<OutputLease>();
        video.SwapChainChanged += (_, e) => outputs.Enqueue(new(e.AcquireReference(), e.SessionId, e.OutputGeneration));
        try
        {
            await video.PlayWithD3D11CompositionAsync(Fixture("hdr-recovery.mkv"), 1920, 1080, token);
            await WaitAsync(async () => (await video.GetPlaybackStateAsync(token)).Position > .25, token);
            var session = video.SessionId;
            var output = video.OutputGeneration;
            foreach (var preset in Enum.GetValues<RenderPreset>())
            {
                await video.SetRenderingAsync(new() { Preset = preset }, token);
                await Task.Delay(250, token);
                var start = video.PresentedFrames;
                var clock = Stopwatch.StartNew();
                await Task.Delay(1000, token);
                var fps = (video.PresentedFrames - start) / clock.Elapsed.TotalSeconds;
                TestContext.Current.TestOutputHelper!.WriteLine($"HDR10={video.ColorStatus.Hdr10} {preset} presents/s={fps:F1}");
                Assert.True(fps > 0);
            }
            await video.SetRenderingAsync(new() { Sync = VideoSyncMode.Interpolate, Chroma = "bicubic_fast",
                Upscale = "spline36", Dither = "8", Downscale = "lanczos", Deinterlace = "auto" }, token);
            await Task.Delay(350, token);
            await video.SetRenderingAsync(new(), token);
            await video.SetTransformAsync(session, new(90, MirrorY: true, Zoom: .2, PanX: -.1, PanY: .1, Crop: "4:3"));
            var source = await video.CaptureCropSourceAsync(session, token);
            Assert.Equal((1920, 1080), (source.Width, source.Height));
            Assert.True(video.Transform is { Rotation: 90, MirrorY: true, PanY: .1, Crop: "4:3" });
            await video.SetTransformAsync(session, new());
            await video.SetTransformAsync(session, new(MirrorX: true));
            await video.SetTransformAsync(Guid.NewGuid(), new());
            Assert.True(video.Transform.MirrorX);
            var count = video.PresentedFrames;
            await WaitAsync(() => Task.FromResult(video.PresentedFrames >= count + 8), token);
            Assert.Equal(session, video.SessionId);
            Assert.Equal(output, video.OutputGeneration);
            var chain = outputs.Last().Reference.DangerousGetHandle();
            await video.CloseAsync(token);
            var row = SwapchainProbe.ReadChart(chain);
            Assert.True(row.Zip(row.Skip(1), (a, b) => a > b).All(x => x), string.Join(", ", row));
        }
        finally
        {
            await video.CloseAsync(CancellationToken.None);
            foreach (var lease in outputs) lease.Reference.Dispose();
        }
    }
}
