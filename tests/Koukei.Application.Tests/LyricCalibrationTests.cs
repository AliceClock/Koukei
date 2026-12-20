using Koukei.Audio;

namespace Koukei.Application.Tests;

public sealed class LyricCalibrationTests
{
    [Fact]
    public void TwoAnchorsCorrectBothDriftAndOffsetAcrossTheTrack()
    {
        var lines = AudioLyricsLoader.Parse("[00:12.345]First\n[01:12.567]Middle\n[02:12.345]Last").Lines;
        Assert.True(AudioLyricsTimeline.TryCalibrate(lines[0].Timestamp!.Value, 11.5919,
            lines[2].Timestamp!.Value, 133.9919, out var offset, out var rate));
        Assert.Equal(-1000, offset);
        Assert.Equal(1.02, rate, 12);
        double[] expected = [11.5919, 73.01834, 133.9919];
        for (var i = 0; i < lines.Count; i++)
        {
            var position = AudioLyricsTimeline.SeekPosition(lines[i].Timestamp!.Value, offset, rate);
            Assert.Equal(expected[i], position, 8);
            Assert.Equal(i - 1, AudioLyricsTimeline.ActiveLine(lines, Math.BitDecrement(position), offset, rate));
            Assert.Equal(i, AudioLyricsTimeline.ActiveLine(lines, position, offset, rate));
        }
    }

    [Fact]
    public void OriginalOffsetAndNegativeTimesKeepTheirOrderBeforePlaybackStarts()
    {
        var lines = AudioLyricsLoader.Parse("[offset:100]\n[00:00.10]A\n[00:00.30]B\n[00:01.00]C").Lines;
        Assert.Equal(0, AudioLyricsTimeline.SeekPosition(lines[0].Timestamp!.Value, -500));
        Assert.Equal(0, AudioLyricsTimeline.ActiveLine(lines, -0.2, -500));
        Assert.Equal(1, AudioLyricsTimeline.ActiveLine(lines, 0, -500));
        Assert.Equal(2, AudioLyricsTimeline.ActiveLine(lines, 0.61, -500));
        Assert.Equal(0.6, AudioLyricsTimeline.SeekPosition(lines[2].Timestamp!.Value, -500), 8);
        Assert.Equal(-1, AudioLyricsTimeline.ActiveLine(AudioLyricsLoader.Parse("Plain").Lines, 1, 0, 1.02));
    }

    [Theory]
    [InlineData(60, 0, 65, 2.5, -30000, 0.5)]
    [InlineData(0, 30, 5, 40, 30000, 2)]
    [InlineData(1, 1.0017, 61, 61.0017, 2, 1)]
    public void AllowsLimitsAndRoundsDelayToMilliseconds(double first, double start, double last, double end,
        int expectedDelay, double expectedRate)
    {
        Assert.True(AudioLyricsTimeline.TryCalibrate(TimeSpan.FromSeconds(first), start,
            TimeSpan.FromSeconds(last), end, out var delay, out var rate));
        Assert.Equal(expectedDelay, delay);
        Assert.Equal(expectedRate, rate, 12);
    }

    [Theory]
    [InlineData(-1, 0, 8, 9)]
    [InlineData(0, -1, 8, 7)]
    [InlineData(10, 0, 5, 5)]
    [InlineData(0, 6, 6, 0)]
    [InlineData(5, 0, 5, 5)]
    [InlineData(0, 1, 10, 1)]
    [InlineData(0, 0, 4.999, 4.999)]
    [InlineData(0, 0, 10, 4.99)]
    [InlineData(0, 0, 10, 20.01)]
    [InlineData(0, 30.001, 10, 40.001)]
    [InlineData(31, 0, 41, 10)]
    [InlineData(0, double.NaN, 10, 10)]
    [InlineData(0, 0, 10, double.PositiveInfinity)]
    public void RejectsInvalidOrUnstableCorrections(double first, double start, double last, double end)
    {
        Assert.False(AudioLyricsTimeline.TryCalibrate(TimeSpan.FromSeconds(first), start,
            TimeSpan.FromSeconds(last), end, out var delay, out var rate));
        Assert.Equal(0, delay);
        Assert.Equal(1, rate);
    }
}
