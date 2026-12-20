using System.Text.Json;
using Koukei.Application.Models;
using Koukei.Application.Playback;
using Koukei.Audio;
using Koukei.Mpv;
using Koukei.Video;

namespace Koukei.Application.Tests;

public sealed class PlaybackEnhancementTests
{
    [Fact]
    public void CueBoundariesAreSampleExactAndConsecutiveCutsShareOneInput()
    {
        using var dir = new TempDirectory("cue");
        string sheet = Path.Combine(dir.Path, "光景.cue");
        var path = Path.Combine(dir.Path, "01 a.flac");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "tagged-16.flac"), path);
        File.WriteAllText(sheet, """
            PERFORMER "歌手"
            TITLE "唱片"
            FILE "01 a.flac" WAVE
              TRACK 01 AUDIO
                TITLE "开场"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                PERFORMER "嘉宾"
                INDEX 00 00:00:36
                INDEX 01 00:00:37
            FILE "02.wav" WAVE
              TRACK 03 AUDIO
                INDEX 01 00:00:00
            """);
        var tracks = CueSheet.Read(sheet);
        Assert.Equal(3, tracks.Count);
        var a = tracks[0].Track;
        var b = tracks[1].Track;
        Assert.Equal(path, tracks[0].Path);
        Assert.Equal("唱片", b.Album);
        Assert.Equal("开场", a.Title);
        Assert.Equal("歌手", a.Artist);
        Assert.Equal("嘉宾", b.Artist);
        Assert.Null(b.End);
        Assert.Equal((0L, 21756L), a.Range(44100, 44100));
        Assert.Equal((21756L, 22344L), b.Range(44100, 44100));
        var timeline = AudioTimeline.Create(new(path)
        {
            Cue = a, Following = [new PreparedAudio(Guid.NewGuid(), path) { Cue = b }]
        }, TestContext.Current.CancellationToken)!;
        Assert.Equal(2, timeline.Source.Split(path).Length);
        Assert.Equal(7893d / 16000, timeline.Duration);
        Assert.Equal(b, timeline.Next?.Cue);
        timeline.Advance();
        Assert.Equal(1, timeline.End, 8);
        var saved = new PlaybackQueueState();
        saved.Replace([Track(0) with { Cue = b, FilePath = path }], 0);
        var json = JsonSerializer.Serialize(saved.CaptureLocal().Context);
        Assert.Equal(b, JsonSerializer.Deserialize<LocalQueueContext>(json)!.Cues![0]);
        var list = Path.Combine(dir.Path, "album.m3u8");
        LocalPlaylist.Write(list, [sheet, sheet], new Dictionary<int, int> { [0] = 2, [1] = 1 });
        var numbers = new Dictionary<int, int>();
        Assert.Equal([sheet, sheet], LocalPlaylist.Read(list, _ => true, out _, numbers));
        Assert.Equal(2, numbers[0]);
        Assert.Equal(1, numbers[1]);
    }

    [Theory]
    [InlineData("00:00:75")]
    [InlineData("00:60:00")]
    [InlineData("00:00:00")]
    public void MalformedCueDoesNotFallBackToFullAlbum(string boundary)
    {
        using var dir = new TempDirectory("badcue");
        var path = Path.Combine(dir.Path, "bad.cue");
        File.WriteAllText(path, $"FILE album.ape WAVE\nTRACK 01 AUDIO\nINDEX 01 00:00:00\nTRACK 02 AUDIO\nINDEX 01 {boundary}");
        Assert.Throws<InvalidDataException>(() => CueSheet.Read(path));
    }

    [Fact]
    public void ApeAccountsForTheShortFinalFrame()
    {
        using var dir = new TempDirectory("ape");
        var path = Path.Combine(dir.Path, "disc.ape");
        using (var output = new BinaryWriter(File.Create(path)))
        {
            output.Write("MAC "u8);
            output.Write(3990);
            output.Write(52);
            output.Write(24);
            output.BaseStream.Position = 56;
            output.Write(73728);
            output.Write(12000);
            output.Write(3);
            output.Write((short)16);
            output.Write((short)2);
            output.Write(44100);
            output.BaseStream.SetLength(1024);
        }
        Assert.Equal(new MpvSourceBitDepth.AudioFrames("ape", 44100, 2, 16, 159456),
            MpvSourceBitDepth.ReadFrames(path, TestContext.Current.CancellationToken));
    }

    private static PlaybackQueueEntry Track(int n) => new(null, n.ToString(), $"{n}.wav", MediaLibraryItemKind.Audio);

    [Fact]
    public void PreloadAndNavigationShareTheSameShuffleAndHistory()
    {
        var queue = new PlaybackQueueState();
        queue.SetOptions(true, AudioRepeatMode.All);
        queue.Replace(Enumerable.Range(0, 10).Select(Track).ToArray(), 0);
        var first = queue.Current;
        var plan = queue.SequentialAudio(false).ToArray();
        Assert.Equal(9, plan.Distinct().Count());
        Assert.DoesNotContain(first, plan);
        Assert.Equal(plan, queue.SequentialAudio(false));
        foreach (var item in plan) Assert.Equal(item, queue.Navigate(PlaybackNavigationDirection.Next));
        Assert.NotEmpty(queue.SequentialAudio(false));
        queue.SetOptions(true, AudioRepeatMode.Off);
        Assert.Empty(queue.SequentialAudio(false));
        Assert.Null(queue.Navigate(PlaybackNavigationDirection.Next));
        Assert.Equal(plan[^2], queue.Navigate(PlaybackNavigationDirection.Previous));
        Assert.Equal(plan[^1], queue.SequentialAudio(false).First());
        Assert.Equal(plan[^1], queue.Navigate(PlaybackNavigationDirection.Next));
    }

    [Fact]
    public void RepeatWrapsButNeverPreloadsAcrossAResumeOrVideoBoundary()
    {
        var queue = new PlaybackQueueState();
        var a = Track(0);
        var b = Track(1);
        queue.Replace([a, b], 1);
        queue.SetOptions(false, AudioRepeatMode.All);
        Assert.Equal([a, b], queue.SequentialAudio(false));
        queue.SetOptions(false, AudioRepeatMode.One);
        Assert.Equal(b, queue.SequentialAudio(false).First());
        queue.SetOptions(false, AudioRepeatMode.All);
        queue.Replace([a with { PlaybackPosition = TimeSpan.FromSeconds(30) }, b], 1);
        Assert.Empty(queue.SequentialAudio(true));
        queue.Replace([a with { Kind = MediaLibraryItemKind.Video }, b], 1);
        Assert.Empty(queue.SequentialAudio(false));
    }

    [Fact]
    public void VideoPreferencesRetainTrackChoicesAndRejectOutOfBoundsMarkers()
    {
        var prefs = new VideoPreferences(2, SubtitleDelay: .25)
        {
            Bookmarks = [new("点", 2.5, null), new("片段", 5, 9)], Skip = new(1, 3)
        };
        var loaded = JsonSerializer.Deserialize<VideoPreferences>(JsonSerializer.Serialize(prefs))!;
        Assert.Equal(prefs.Bookmarks, loaded.Bookmarks);
        Assert.Equal(2, loaded.AudioIndex);
        Assert.Equal(.25, loaded.SubtitleDelay);
        Assert.True(loaded.Bookmarks![0].InRange(3));
        Assert.False(loaded.Bookmarks[1].InRange(7));
        Assert.True(loaded.Skip!.Crossed(6.9, 7.1, 10, 1));
        Assert.False(loaded.Skip.Crossed(1, 9, 10, 1));
        Assert.False(loaded.Skip.Fits(4));
        Assert.Null(JsonSerializer.Deserialize<VideoPreferences>("{}")!.Bookmarks);
    }

    [Theory]
    [InlineData(".vtt", "00:02.000 --> 00:04.000 align:left", "00:00:03.200 --> 00:00:05.400 align:left")]
    [InlineData(".srt", "00:00:02,000 --> 00:00:04,000", "00:00:03,200 --> 00:00:05,400")]
    [InlineData(".ass", "Dialogue: 0,0:00:02.00,0:00:04.00,Default,,{\\i1}字", "Dialogue: 0,0:00:03.20,0:00:05.40,Default,,{\\i1}字")]
    [InlineData(".ssa", "Dialogue: Marked=0,0:00:02.00,0:00:04.00,X", "Dialogue: Marked=0,0:00:03.20,0:00:05.40,X")]
    public void TwoPointsChangeOnlyCueTimes(string ext, string original, string expected)
    {
        var timing = new SubtitleTiming(0, 1, 10, 12);
        Assert.Equal(expected + "\r\nline 00:00:03.000", timing.Transform(original + "\r\nline 00:00:03.000", ext));
        Assert.False((timing with { FirstCue = 10 }).Valid);
        Assert.False((timing with { FirstVideo = 12 }).Valid);
    }

    [Fact]
    public void CalibrationDoesNotCompoundAndSurvivesEncodingChangesButNotFileChanges()
    {
        using var dir = new TempDirectory("calibration");
        var file = new FileInfo(Path.Combine(dir.Path, "sub.srt"));
        const string original = "1\n00:00:01,000 --> 00:00:03,000\nHello\n";
        File.WriteAllText(file.FullName, original);
        var service = new SubtitleFiles(dir.Path, Path.Combine(dir.Path, "work"));
        var timing = new SubtitleTiming(0, 1, 10, 12);
        service.Save(file, null, timing);
        Assert.Equal(timing, service.TimingFor(file.FullName));
        service.Save(file, 65001);
        var tinted = service.Prepare(file.FullName, "#ABCDEF");
        Assert.Contains("00:00:02,100 --> 00:00:04,300", File.ReadAllText(tinted.Loaded));
        service.Save(file, null, SubtitleTiming.Identity);
        Assert.Equal(65001, service.Preview(file.FullName, null).Selection);
        Assert.Null(service.TimingFor(file.FullName));
        Assert.Equal(original, File.ReadAllText(file.FullName));
        service.Save(file, null, timing);
        File.AppendAllText(file.FullName, "\n");
        Assert.Null(service.TimingFor(file.FullName));
        Assert.Equal(file.FullName, service.Prepare(file.FullName, null).Loaded);
    }
}
