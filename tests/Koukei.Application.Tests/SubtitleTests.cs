using System.Text;
using Koukei.Video;
using Koukei.UI.Services;

namespace Koukei.Application.Tests;

[Collection("Audio devices")]
public sealed class SubtitleTests
{
    private const string Cue = "1\r\n00:00:00,000 --> 00:00:05,000\r\n";
    [Theory]
    [InlineData(65001, "中文 English 字幕")]
    [InlineData(1200, "English 日本語")]
    [InlineData(1201, "你好世界")]
    [InlineData(54936, "简体中文测试，明天再见。")]
    [InlineData(950, "繁體中文字幕測試，謝謝！")]
    [InlineData(932, "こんにちは世界。これは日本語です。")]
    [InlineData(1252, "Déjà vu, où est le café ?")]
    public void DetectsSidecarEncoding(int code, string words)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(code);
        var text = Cue + words;
        var bytes = encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
        var result = SubtitleText.Decode(bytes, 0);
        Assert.Equal(text, result.Text);
        Assert.Equal(words, SubtitleText.Sample(result.Text, "test.srt"));
        Assert.Equal(code, result.Code);
        Assert.Equal(text, SubtitleText.Decode(bytes, code).Text);
    }

    [Fact]
    public void PreservesLineBreaksTimingAndFormatting()
    {
        var text = SubtitleText.TintSrt(Cue + "<font color=\"red\"><i>Hello</i></font>\n世界\n\n2\n00:00:05,000 --> 00:00:08,000\nBye", "#FFFF00");
        Assert.Contains("00:00:05,000 --> 00:00:08,000", text);
        Assert.Contains("<font color=\"#FFFF00\"><i>Hello</i></font>", text);
        Assert.DoesNotContain("red", text);
        var formatted = SubtitleText.TintSrt(Cue + "<font size='12' color='red'>Hello</font>{\\c&HFFFF00&\\i1}", "#00FFFF");
        Assert.Contains("<font size='12'>Hello</font>{\\i1}", formatted);
        Assert.Equal("Hello", SubtitleText.Sample("[Events]\nDialogue: 0,0:00:00.00,0:00:00.80,Default,,0,0,0,,{\\pos(12,23)}Hello", "a.ass"));
        Assert.False(SubtitleText.Supports("a.sup"));
        Assert.Throws<DecoderFallbackException>(() => SubtitleText.Decode([0xff], 65001));
    }

    [Fact]
    public async Task StyleSurvivesRestartAndLegacyOptions()
    {
        using var temp = new TempDirectory("subtitle-options");
        File.WriteAllText(Path.Combine(temp.Path, "player-preferences.json"), "{\"SubtitleSize\":42,\"SubtitlePosition\":95}");
        var style = new SubtitleAppearance("Arial", "#FFEE99", "#112233", "#FFFF00", true);
        using (var store = new PlayerOptionStore(temp.Path))
        {
            var display = store.Current.DisplayOptions();
            Assert.Equal(new SubtitleAppearance(), display.Appearance);
            await store.UpdateAsync(o => o.WithSubtitles(display with { Appearance = style }));
        }
        using var again = new PlayerOptionStore(temp.Path);
        Assert.Equal(style, again.Current.SubtitleAppearance);
        Assert.Equal(42, again.Current.SubtitleSize);
        Assert.Equal(95, again.Current.SubtitlePosition);
    }

    [Fact]
    public void EncodingPreferenceIsBoundToOriginalRevision()
    {
        using var temp = new TempDirectory("codepages");
        var path = Path.Combine(temp.Path, "Episode.srt");
        File.WriteAllText(path, Cue + "Hello");
        var service = new SubtitleFiles(temp.Path, Path.Combine(temp.Path, "Work"));
        service.Save(new FileInfo(path), 1252);
        Assert.Equal(1252, service.Preview(path, null).Selection);
        var json = Assert.Single(Directory.GetFiles(temp.Path, "*.json"));
        Assert.DoesNotContain("Episode", File.ReadAllText(json));
        File.WriteAllText(path, Cue + "新一集");
        Assert.Equal(0, service.Preview(path, null).Selection);
        var stale = service.Prepare(path, "#FFE080");
        Assert.Equal(path, service.Resolve(stale.Loaded).Original);
        service.Clear();
        Assert.False(File.Exists(stale.Loaded));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task NativeAssKeepsAuthorColorsAndPositionOnBothSlots()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var temp = new TempDirectory("ass-policy");
        await using var video = new MpvVideoPlaybackService(HardwareDecodingMode.Software, temp.Path, temp.Path);
        var file = Path.Combine(temp.Path, "style.ass");
        File.WriteAllText(file, """
            [Script Info]
            ScriptType: v4.00+
            PlayResX: 384
            PlayResY: 256

            [V4+ Styles]
            Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
            Style: Default,Arial,44,&H000000FF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,1,0,8,10,10,6,1

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            Dialogue: 0,0:00:00.00,0:00:04.00,Default,,0,0,0,,{\pos(192,16)\fad(20,20)}TEST
            """ + "\n");
        var original = File.ReadAllBytes(file);
        await video.PrepareLoadAsync(true, token);
        await video.PlayWithD3D11CompositionAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures","black-intro.mp4"), 640, 360, token);
        var session = video.SessionId;
        await video.AddSubtitleTrackAsync(file, token);
        await video.SeekAbsoluteAsync(.5, token);
        while (Math.Abs((await video.GetPlaybackStateAsync(token)).Position - .5) > .12) await Task.Delay(25, token);
        await Task.Delay(150, token);
        var normal = await video.CapturePictureAsync(session, true, token);
        Assert.True(Red(normal) > 5);
        await video.SetSubtitleStyleAsync(session, new() { Appearance = new(UniformAss: true) }, token);
        var stripped = await video.CapturePictureAsync(session, true, token);
        Assert.Equal(0, Red(stripped));
        var clean = await video.CapturePictureAsync(session, false, token);
        Assert.False(stripped.Pixels.SequenceEqual(clean.Pixels));
        await video.SetSubtitleStyleAsync(session, new(), token);
        var track = (await video.GetTracksAsync(token)).Single(t => t.ExternalPath == file);
        var srt = Path.Combine(temp.Path, "base.srt");
        File.WriteAllText(srt, Cue + "Hello");
        await video.AddSubtitleTrackAsync(srt, token);
        var main = (await video.GetTracksAsync(token)).Single(t => t.ExternalPath == srt);
        await video.SetSubtitlesAsync(session, new(main.Id, track.Id, 0, 0, 5), token);
        Assert.True(Red(await video.CapturePictureAsync(session, true, token)) > 5);
        await video.SetSubtitleStyleAsync(session, new() { Appearance = new(UniformAss: true) }, token);
        Assert.Equal(0, Red(await video.CapturePictureAsync(session, true, token)));
        Assert.Equal(original, File.ReadAllBytes(file));

        static int Red(CapturedPicture picture)
        {
            int count = 0;
            var p = picture.Pixels;
            for (var i = 0; i < p.Length / 2; i += 4)
                if (p[i] < 85 && p[i + 1] < 85 && p[i + 2] > 165) count++;
            return count;
        }
    }

    [Fact]
    public async Task WhiteSceneBackgroundAndPreferenceFailureRollBack()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var temp = new TempDirectory("subtitle-rollback");
        var blocked = Path.Combine(temp.Path, "blocked");
        File.WriteAllText(blocked, "");
        await using var video = new MpvVideoPlaybackService(HardwareDecodingMode.Software, blocked, temp.Path);
        var file = Path.Combine(temp.Path, "show.srt");
        File.WriteAllText(file, Cue + "AAAA AAAA");
        await video.PrepareLoadAsync(true, token);
        await video.PlayWithD3D11CompositionAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures","white-intro.mp4"), 640, 360, token);
        var session = video.SessionId;
        await video.AddSubtitleTrackAsync(file, token);
        await video.SeekAbsoluteAsync(.5, token);
        while (Math.Abs((await video.GetPlaybackStateAsync(token)).Position - .5) > .12) await Task.Delay(25, token);
        await Task.Delay(150, token);
        var original = await video.CapturePictureAsync(session, true, token);
        await video.SetSubtitleStyleAsync(session, new(Background: 100), token);
        var dark = await video.CapturePictureAsync(session, true, token);
        Assert.True(dark.Pixels.Count(c => c < 50) > original.Pixels.Count(c => c < 50) + 20);
        await video.SetSubtitleStyleAsync(session, new(), token);
        Assert.Equal(original.Pixels, (await video.CapturePictureAsync(session, true, token)).Pixels);
        var before = await video.GetTracksAsync(token);
        await Assert.ThrowsAnyAsync<IOException>(() => video.SetEncodingAsync(session, file, 65001, token));
        Assert.Equal(before, await video.GetTracksAsync(token));
        Assert.Empty(Directory.GetFiles(Path.Combine(temp.Path, "SubtitleWork")));
        Assert.Equal(original.Pixels, (await video.CapturePictureAsync(session, true, token)).Pixels);
    }

    [Fact]
    public async Task NativeSubtitleColorEncodingAndRoles()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        var token = timeout.Token;
        using var temp = new TempDirectory("subtitle-render");
        await using var video = new MpvVideoPlaybackService(HardwareDecodingMode.Software, temp.Path, temp.Path);
        var file = Path.Combine(temp.Path, "主.srt");
        var other = Path.Combine(temp.Path, "副.srt");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var original = Encoding.GetEncoding(54936).GetBytes(Cue + "BBBB 简体中文测试");
        File.WriteAllBytes(other, original);
        File.WriteAllText(file, Cue + "AAAA");
        await video.PrepareLoadAsync(true, token);
        await video.PlayWithD3D11CompositionAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures","black-intro.mp4"), 640, 360, token);
        var session = video.SessionId;
        await video.AddSubtitleTrackAsync(file, token);
        await video.AddSubtitleTrackAsync(other, false, token);
        var tracks = await video.GetTracksAsync(token);
        var main = tracks.Single(t => t.ExternalPath == file);
        var second = tracks.Single(t => t.ExternalPath == other);
        await video.SetSubtitlesAsync(session, new(main.Id, second.Id, .1, .2, 4), token);
        await video.SeekAbsoluteAsync(.5, token);
        while (Math.Abs((await video.GetPlaybackStateAsync(token)).Position - .5) > .12) await Task.Delay(25, token);
        await Task.Delay(180, token);
        Assert.Contains("简体中文测试", (await video.GetSubtitleLinesAsync(session, true, token)).Single().Text);
        var normal = await video.CapturePictureAsync(session, true, token);
        var style = new VideoDisplayOptions(Background: 80) { Appearance = new(SecondaryColor: "#FFFF00") };
        await video.SetSubtitleStyleAsync(session, style, token);
        await Task.Delay(170, token);
        var tinted = await video.CapturePictureAsync(session, true, token);
        Assert.True(Yellow(tinted, true) > 0, $"No yellow pixels in {tinted.Width} x {tinted.Height}");
        Assert.True(Yellow(tinted, false) == 0, $"Unexpected yellow {Yellow(tinted, false)}, normal: {Yellow(normal, false)}, top: {Yellow(tinted, true)}, normal top: {Yellow(normal, true)}.");
        var preview = await video.PreviewEncodingAsync(session, other, null, token);
        Assert.Equal(54936, preview.Detected);
        await video.SetEncodingAsync(session, other, 54936, token);
        Assert.Equal(54936, (await video.PreviewEncodingAsync(session, other, null, token)).Selection);
        await Assert.ThrowsAsync<DecoderFallbackException>(() => video.SetEncodingAsync(session, other, 65001, token));
        Assert.Equal(54936, (await video.PreviewEncodingAsync(session, other, null, token)).Selection);
        var pair = await video.GetTracksAsync(token);
        Assert.Equal(2, pair.Count(t => t.Type == VideoTrackType.Subtitle));
        Assert.Equal(main.Id, pair.Single(t => t.Type == VideoTrackType.Subtitle && t.IsSelected && !t.IsSecondary).Id);
        var sub = pair.Single(t => t.IsSecondary);
        Assert.Equal(other, sub.ExternalPath);
        Assert.Equal(.2, sub.SubtitleDelay, 3);
        Assert.Equal(4, sub.SubtitlePosition);
        await video.SetSubtitlesAsync(session, new(sub.Id, main.Id, .2, .1, 4), token);
        Assert.Equal(file, (await video.GetTracksAsync(token)).Single(t => t.IsSecondary).ExternalPath);
        await video.SetEncodingAsync(session, other, 0, token);
        Assert.Equal(0, (await video.PreviewEncodingAsync(session, other, null, token)).Selection);
        await video.SetSubtitleStyleAsync(session, new(), token);
        await Task.Delay(160, token);
        Assert.Equal(0, Yellow(await video.CapturePictureAsync(session, true, token), true));
        var state = await video.GetPlaybackStateAsync(token);
        Assert.True(state.IsPaused);
        Assert.InRange(state.Position, .38, .62);
        Assert.Equal(0, Yellow(normal, true));
        Assert.Equal(original, File.ReadAllBytes(other));
        await video.CloseAsync(token);
        Assert.Empty(Directory.GetFiles(Path.Combine(temp.Path, "SubtitleWork")));

        static int Yellow(CapturedPicture picture, bool top)
        {
            int count = 0;
            var p = picture.Pixels;
            for (var i = top ? 0 : p.Length / 2; i < (top ? p.Length / 2 : p.Length); i += 4)
                if (p[i] < 100 && p[i + 1] > 160 && p[i + 2] > 160) count++;
            return count;
        }
    }
}
