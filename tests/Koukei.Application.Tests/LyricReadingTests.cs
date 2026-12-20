using Koukei.Audio;

namespace Koukei.Application.Tests;

public sealed class LyricReadingTests
{
    [Fact]
    public void SweepInterpolatesInsideTheShapedWordOnTheCalibratedClock()
    {
        var line = AudioLyricsLoader.Parse("[00:01]<00:01>前<00:02>🌸歌<00:04>后<00:05>").Lines.Single();
        LyricProgress At(double position) => LyricReading.Progress(line, position, 500, 1.25);
        Assert.Equal(default, At(1));
        Assert.Equal(new(0, 1, 0), At(1.75));
        Assert.Equal(new(1, 4, .5), At(4.25));
        Assert.Equal(new(4, 5, 1), At(7));
        Assert.Equal(new(1, 4, .25), At(3.625));
    }

    [Fact]
    public void MissingFinalWordEndNeverStretchesIntoAnUnknownPause()
    {
        var lines = AudioLyricsLoader.Parse("[00:00]Soft <00:01>light\n[00:12]next line").Lines;
        Assert.Equal(new LyricProgress(5, 10, 1), LyricReading.Progress(lines[0], 1, 0, 1));
        Assert.Equal(default, LyricReading.Progress(lines[1], 12, 0, 1));
    }

    [Fact]
    public void WordProgressIsReversibleAndUsesCalibratedUtf16Ranges()
    {
        var line = AudioLyricsLoader.Parse("[00:01]<00:01>前<00:02>🌸<00:03>后<00:04>").Lines.Single();
        int Length(double position) => LyricReading.SungLength(line, position, 500, 1.25);
        Assert.Equal(0, Length(1.749));
        Assert.Equal(1, Length(1.75));
        Assert.Equal(3, Length(3));
        Assert.Equal(4, Length(4.25));
        Assert.Equal(1, Length(2));
        Assert.Equal(0, LyricReading.SungLength(new(TimeSpan.Zero, "plain"), 3, 0, 1));
    }

    [Fact]
    public void CountdownRequiresAnExplicitBreakOrIntro()
    {
        var lines = AudioLyricsLoader.Parse("[00:08]intro\n[00:18]\n[00:28]<00:28>go<00:30>\n[00:36]next").Lines;
        int Count(int index, double position) => LyricReading.Countdown(lines, index, position, 500, 1);
        Assert.Equal(0, Count(-1, 3));
        Assert.Equal(5, Count(-1, 3.5));
        Assert.Equal(1, Count(-1, 8));
        Assert.Equal(0, Count(0, 15));
        Assert.Equal(3, Count(1, 26));
        Assert.Equal(2, Count(2, 34.5));
        Assert.Equal(0, Count(3, 41));
    }

    [Fact]
    public void LoopUsesEarliestKnownEndAndRefusesEmptyOrVeryShortIntervals()
    {
        var lines = AudioLyricsLoader.Parse("[00:01]one\n[00:03]\n[00:04]<00:04>two<00:05>\n[00:08]last").Lines;
        Assert.Equal((2.5, 6.5), LyricReading.Range(lines, 0, 19, 500, 2));
        Assert.Null(LyricReading.Range(lines, 1, 19, 500, 2));
        Assert.Equal((8.5, 10.5), LyricReading.Range(lines, 2, 19, 500, 2));
        Assert.Equal((16.5, 19d), LyricReading.Range(lines, 3, 19, 500, 2));
        Assert.Null(LyricReading.Range(lines, 3, 16.55, 500, 2));
        Assert.Null(LyricReading.Range(lines, 3, 4, 0, 1));
        Assert.Null(LyricReading.Range(AudioLyricsLoader.Parse("untimed").Lines, 0, 30, 0, 1));
    }

    [Fact]
    public void SearchUsesAllLanguagesOncePerLineAndHandlesUntimedLyrics()
    {
        AudioLyricLine[] lines = [new(null, "Hana\n花") { Romanization = "hana" }, new(null, "花火"), new(null, "歌") { Romanization = "uta" }];
        Assert.Equal([0], LyricReading.Find(lines, " HANA "));
        Assert.Equal([0, 1], LyricReading.Find(lines, "花"));
        Assert.Equal([2], LyricReading.Find(lines, "UtA"));
        Assert.Empty(LyricReading.Find(lines, "  "));
    }
}
