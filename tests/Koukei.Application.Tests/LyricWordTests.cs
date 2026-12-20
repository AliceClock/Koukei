using Koukei.Audio;

namespace Koukei.Application.Tests;

public sealed class LyricWordTests
{
    private static TimeSpan Ms(int value) => TimeSpan.FromMilliseconds(value);

    [Fact]
    public void EnhancedLyricsUseUtf16RangesAndKeepLanguagesSeparate()
    {
        var document = AudioLyricsLoader.Parse("""
            [00:02] <00:02.1>  朝<00:02.400>🌅 <00:02,9>日 <00:03>
            [00:02]晨光
            Sunrise
            [00:02][romaji]asahi
            [offset:+125]
            """);
        var line = Assert.Single(document.Lines);
        Assert.Equal(Ms(2125), line.Timestamp);
        Assert.Equal("朝🌅 日", line.Original);
        Assert.Equal("晨光" + Environment.NewLine + "Sunrise", line.Translation);
        Assert.Equal(line.Original + Environment.NewLine + line.Translation, line.Text);
        Assert.Equal("asahi", line.Romanization);
        Assert.Equal([new LyricWord(Ms(2225), 0, 1), new LyricWord(Ms(2525), 1, 3),
            new LyricWord(Ms(3025), 4, 1)], line.Words);
        Assert.Equal(Ms(3125), line.WordsEnd);
        Assert.Equal(line.Original, string.Concat(line.Words.Select(word => line.Original.Substring(word.Start, word.Length))));
    }

    [Fact]
    public void RepeatedChorusReusesRelativeWordTimesAndTranslation()
    {
        var document = AudioLyricsLoader.Parse("[00:05][01:05]One <00:05.500>two<00:06>\n一二\n[offset:-250]");
        Assert.Equal(2, document.Lines.Count);
        foreach (var (index, line) in document.Lines.Index())
        {
            var start = 4750 + index * 60000;
            Assert.Equal(Ms(start), line.Timestamp);
            Assert.Equal([new LyricWord(Ms(start), 0, 4), new LyricWord(Ms(start + 500), 4, 3)], line.Words);
            Assert.Equal(Ms(start + 1000), line.WordsEnd);
            Assert.Equal("一二", line.Translation);
        }
    }

    [Fact]
    public void NegativeOffsetCombinesWordsAlreadySungAtTimeZero()
    {
        var line = Assert.Single(AudioLyricsLoader.Parse("[offset:-750]\n[00:00]A<00:00.50>B<00:01>C").Lines);
        Assert.Equal(TimeSpan.Zero, line.Timestamp);
        Assert.Equal([new LyricWord(TimeSpan.Zero, 0, 2), new LyricWord(Ms(250), 2, 1)], line.Words);
        Assert.Null(line.WordsEnd);
    }

    [Theory]
    [InlineData("[00:01]ABC")]
    [InlineData("[00:01]<00:00>ABC")]
    [InlineData("[00:01]A<00:65>BC")]
    [InlineData("[00:01]A<00:02>B<00:01>C")]
    [InlineData("[00:01]A<00:02>B<00:02>C")]
    public void OrdinaryAndOutOfOrderRowsFallBackToLineTiming(string text)
    {
        var line = Assert.Single(AudioLyricsLoader.Parse(text).Lines);
        Assert.Equal(new AudioLyricLine(Ms(1000), "ABC"), line);
        Assert.Empty(line.Words);
        Assert.Null(line.WordsEnd);
        Assert.Empty(line.Romanization);
        Assert.Empty(line.Translation);
    }

    [Fact]
    public void InstrumentalAndUnsynchronizedLinesHaveNoWordTiming()
    {
        var rest = Assert.Single(AudioLyricsLoader.Parse("[00:03]<00:03.00><00:04.5>").Lines);
        Assert.Equal(new AudioLyricLine(Ms(3000), "♪"), rest);
        var plain = Assert.Single(AudioLyricsLoader.Parse("plain <00:01>lyrics").Lines);
        Assert.Equal(new AudioLyricLine(null, "plain lyrics"), plain);
    }

    [Fact]
    public async Task AlbumWordsAndCompanionsFollowCueClock()
    {
        using var folder = new TempDirectory("word-cue");
        var audio = Path.Combine(folder.Path, "disc.ape");
        var cue = new CueTrack(Path.ChangeExtension(audio, ".cue"), 2, "test", null, null, 765, 1500);
        File.WriteAllText(Path.ChangeExtension(audio, ".lrc"),
            "[00:00]first\n[00:10.20]世<00:10.55>界<00:11.3>\n[00:20]third");
        File.WriteAllText(Path.ChangeExtension(audio, ".zh.lrc"), "[00:10.18]世界和平");
        File.WriteAllText(Path.ChangeExtension(audio, ".romaji.lrc"), "[00:10.17]sekai");
        var (document, _) = await TrackLyrics.LoadAsync(audio, cue, null, null, AudioLyricsSource.None,
            null, AudioLyricsEncoding.Auto, TestContext.Current.CancellationToken);
        var line = Assert.Single(document.Lines);
        Assert.Equal("世界", line.Original);
        Assert.Equal("世界和平", line.Translation);
        Assert.Equal("sekai", line.Romanization);
        Assert.Equal(TimeSpan.Zero, line.Timestamp);
        Assert.Equal([new LyricWord(TimeSpan.Zero, 0, 1), new LyricWord(Ms(350), 1, 1)], line.Words);
        Assert.Equal(Ms(1100), line.WordsEnd);
    }

    [Theory]
    [InlineData(".romaji.lrc")]
    [InlineData(".roma.lrc")]
    public async Task NumberedRomanizationMatchesOnlyUnambiguousRows(string extension)
    {
        using var folder = new TempDirectory("word-romaji");
        var audio = Path.Combine(folder.Path, "disc.flac");
        var cue = new CueTrack(Path.ChangeExtension(audio, ".cue"), 2, "test", null, null, 750, null);
        var song = Path.ChangeExtension(audio, ".02.lrc");
        File.WriteAllText(song, "[00:01]川\n[00:01.2]山\n[00:02]雲\n[00:04]\n[00:05]海");
        File.WriteAllText(Path.ChangeExtension(song, extension),
            "[00:01.10]ambiguous\n[00:01.2]yama\n[00:02.25]kumo\n[00:04]rest\n[00:05.251]umi");
        var (document, _) = await TrackLyrics.LoadAsync(audio, cue, null, null, AudioLyricsSource.None,
            null, AudioLyricsEncoding.Auto, TestContext.Current.CancellationToken);
        Assert.Equal(["", "yama", "kumo", "", ""], document.Lines.Select(line => line.Romanization));
        Assert.Equal(["川", "山", "雲", "♪", "海"], document.Lines.Select(line => line.Text));
    }

    [Fact]
    public async Task EmbeddedRomanizationOverridesFilesAndRomajiTakesPrecedenceOverAlias()
    {
        using var folder = new TempDirectory("word-embedded");
        var audio = Path.Combine(folder.Path, "song.flac");
        File.WriteAllText(Path.ChangeExtension(audio, ".romaji.lrc"), "[00:01]hi\n[00:05]tsuki");
        File.WriteAllText(Path.ChangeExtension(audio, ".roma.lrc"), "[00:05]alias");
        var document = await AudioLyricsLoader.LoadAsync(audio, "[00:01]日\n[00:01][romaji]nichi\n[00:05]月",
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(AudioLyricsSource.Embedded, document.Source);
        Assert.Equal(["nichi", "tsuki"], document.Lines.Select(line => line.Romanization));
        Assert.All(document.Lines, line => Assert.Empty(line.Translation));
    }
}
